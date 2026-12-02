using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Tests;

public sealed class CoupleTimelineTests : CoupleTestBase
{
    [Fact]
    public async Task Either_partner_adds_edits_and_deletes_entries_and_the_shape_is_documented()
    {
        var world = await CoupleSpace();
        var date = Day(Today.AddDays(-20));
        var created = await AddEntry(world.First, world.SpaceId, "Our first trip", date, "Trip", new { title = "Our first trip", body = "Ostend", date, kind = "Trip", mediaItemIds = Array.Empty<Guid>() });

        Assert.Equal("Our first trip", created.GetProperty("title").GetString());
        Assert.Equal("Ostend", created.GetProperty("body").GetString());
        Assert.Equal(date, created.GetProperty("date").GetString());
        Assert.Equal("Trip", created.GetProperty("kind").GetString());
        Assert.Equal(world.SpaceId, created.GetProperty("spaceId").GetGuid());
        Assert.Equal(world.First.Id, created.GetProperty("createdBy").GetProperty("userId").GetGuid());
        Assert.True(created.GetProperty("canManage").GetBoolean());
        Assert.Empty(created.GetProperty("mediaItemIds").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, created.GetProperty("updatedAt").ValueKind);

        var id = IdOf(created);
        var updated = await world.Second.Client.PutAsJsonAsync(CoupleUrl(world.SpaceId, $"/timeline/{id}"), new { title = "Weekend away", date, kind = "Moment" });
        var body = await JsonOf(updated);
        Assert.Equal("Weekend away", body.GetProperty("title").GetString());
        Assert.Equal("Moment", body.GetProperty("kind").GetString());
        Assert.NotEqual(JsonValueKind.Null, body.GetProperty("updatedAt").ValueKind);
        Assert.Equal(world.First.Id, body.GetProperty("createdBy").GetProperty("userId").GetGuid());

        Assert.Equal(HttpStatusCode.NoContent, (await world.Second.Client.DeleteAsync(CoupleUrl(world.SpaceId, $"/timeline/{id}"))).StatusCode);
        await AssertProblem(await world.First.Client.GetAsync(CoupleUrl(world.SpaceId, $"/timeline/{id}")), HttpStatusCode.NotFound, "not_found");
        Assert.NotNull(await WithDb(db => db.CoupleTimelineEntries.AsNoTracking().SingleAsync(entry => entry.Id == id && entry.DeletedAt != null)));
        Assert.True(await AuditContains("couple.timeline.created", world.SpaceId));
        Assert.True(await AuditContains("couple.timeline.updated", world.SpaceId));
        Assert.True(await AuditContains("couple.timeline.deleted", world.SpaceId));
    }

    [Fact]
    public async Task The_list_is_keyset_paged_newest_date_first()
    {
        var world = await CoupleSpace();
        for (var offset = 1; offset <= 5; offset++)
        {
            await AddEntry(world.First, world.SpaceId, $"Entry {offset}", Day(Today.AddDays(-offset)));
        }

        var first = await GetOk(world.Second, CoupleUrl(world.SpaceId, "/timeline?limit=2"));
        var second = await GetOk(world.Second, CoupleUrl(world.SpaceId, $"/timeline?limit=2&cursor={Uri.EscapeDataString(first.GetProperty("nextCursor").GetString()!)}"));
        var third = await GetOk(world.Second, CoupleUrl(world.SpaceId, $"/timeline?limit=2&cursor={Uri.EscapeDataString(second.GetProperty("nextCursor").GetString()!)}"));

        var titles = new[] { first, second, third }.SelectMany(page => page.GetProperty("items").EnumerateArray()).Select(item => item.GetProperty("title").GetString()).ToList();
        Assert.Equal(["Entry 1", "Entry 2", "Entry 3", "Entry 4", "Entry 5"], titles);
        Assert.Equal(JsonValueKind.Null, third.GetProperty("nextCursor").ValueKind);
    }

    [Fact]
    public async Task Entries_that_share_a_date_page_without_gaps_or_repeats()
    {
        var world = await CoupleSpace();
        var date = Day(Today.AddDays(-3));
        for (var index = 0; index < 5; index++)
        {
            await AddEntry(world.First, world.SpaceId, $"Same day {index}", date);
        }

        var seen = new List<Guid>();
        string? cursor = null;
        do
        {
            var page = await GetOk(world.First, CoupleUrl(world.SpaceId, "/timeline?limit=2" + (cursor is null ? "" : "&cursor=" + Uri.EscapeDataString(cursor))));
            seen.AddRange(page.GetProperty("items").EnumerateArray().Select(IdOf));
            cursor = page.GetProperty("nextCursor").GetString();
        }
        while (cursor is not null);

        Assert.Equal(5, seen.Count);
        Assert.Equal(5, seen.Distinct().Count());
    }

    [Fact]
    public async Task Including_milestones_merges_reached_milestones_with_entries_by_date()
    {
        var world = await CoupleSpace();
        var start = Today.AddDays(-250);
        await SetInfo(world.First, world.SpaceId, Day(start));
        await AddEntry(world.First, world.SpaceId, "Recent", Day(Today.AddDays(-5)));
        await AddEntry(world.First, world.SpaceId, "Old", Day(start.AddDays(10)));

        var page = await GetOk(world.Second, CoupleUrl(world.SpaceId, "/timeline?include=milestones"));
        var items = page.GetProperty("items").EnumerateArray().ToList();

        Assert.Equal(["entry", "milestone", "milestone", "entry"], items.Select(item => item.GetProperty("type").GetString()));
        Assert.Equal("Recent", items[0].GetProperty("title").GetString());
        Assert.Equal("200 days", items[1].GetProperty("label").GetString());
        Assert.Equal("days-200", items[1].GetProperty("key").GetString());
        Assert.Equal("100 days", items[2].GetProperty("label").GetString());
        Assert.Equal(100, items[2].GetProperty("daysFromStart").GetInt32());
        Assert.Equal("Old", items[3].GetProperty("title").GetString());
    }

    [Fact]
    public async Task Milestones_are_not_repeated_across_pages()
    {
        var world = await CoupleSpace();
        var start = Today.AddDays(-250);
        await SetInfo(world.First, world.SpaceId, Day(start));
        for (var offset = 0; offset < 4; offset++)
        {
            await AddEntry(world.First, world.SpaceId, $"Entry {offset}", Day(start.AddDays(40 + offset * 60)));
        }

        var keys = new List<string>();
        var entries = 0;
        string? cursor = null;
        do
        {
            var page = await GetOk(world.First, CoupleUrl(world.SpaceId, "/timeline?include=milestones&limit=1" + (cursor is null ? "" : "&cursor=" + Uri.EscapeDataString(cursor))));
            foreach (var item in page.GetProperty("items").EnumerateArray())
            {
                if (item.GetProperty("type").GetString() == "milestone")
                {
                    keys.Add(item.GetProperty("key").GetString()!);
                }
                else
                {
                    entries++;
                }
            }

            cursor = page.GetProperty("nextCursor").GetString();
        }
        while (cursor is not null);

        Assert.Equal(4, entries);
        Assert.Equal(["days-200", "days-100"], keys);
    }

    [Fact]
    public async Task Unknown_include_values_and_bad_cursors_are_rejected()
    {
        var world = await CoupleSpace();

        await AssertProblem(await world.First.Client.GetAsync(CoupleUrl(world.SpaceId, "/timeline?include=notes")), HttpStatusCode.BadRequest, "validation_failed", "include");
        await AssertProblem(await world.First.Client.GetAsync(CoupleUrl(world.SpaceId, "/timeline?cursor=garbage")), HttpStatusCode.BadRequest, "validation_failed", "cursor");
        var odd = Convert.ToBase64String(Encoding.UTF8.GetBytes("99999999999.zzz")).Replace('+', '-').Replace('/', '_').TrimEnd('=');
        await AssertProblem(await world.First.Client.GetAsync(CoupleUrl(world.SpaceId, "/timeline?cursor=" + odd)), HttpStatusCode.BadRequest, "validation_failed", "cursor");
    }

    [Fact]
    public async Task Photos_must_be_existing_memories_of_this_space_and_at_most_ten()
    {
        var world = await CoupleSpace();
        var key = await UploadKey(world.First, world.SpaceId, "memory");
        var media = await CreatedBody(world.First, Url(world.SpaceId, "/memories/media"), MediaPayload(key));
        var mediaId = IdOf(media);

        var ok = await AddEntry(world.First, world.SpaceId, extra: new { title = "Photos", date = Day(Today), kind = "Photo", mediaItemIds = new[] { mediaId, mediaId } });
        Assert.Equal([mediaId], ok.GetProperty("mediaItemIds").EnumerateArray().Select(item => item.GetGuid()));

        var thumb = Assert.Single(ok.GetProperty("media").EnumerateArray());
        Assert.Equal(mediaId, thumb.GetProperty("id").GetGuid());
        Assert.StartsWith("http", thumb.GetProperty("thumbnailUrl").GetString());
        var unknown = await world.First.Client.PostAsJsonAsync(CoupleUrl(world.SpaceId, "/timeline"), new { title = "x", date = Day(Today), kind = "Photo", mediaItemIds = new[] { Guid.NewGuid() } });
        await AssertProblem(unknown, HttpStatusCode.BadRequest, "validation_failed", "mediaItemIds");

        var other = await CoupleSpace("Other");
        var foreignKey = await UploadKey(other.First, other.SpaceId, "memory");
        var foreign = IdOf(await CreatedBody(other.First, Url(other.SpaceId, "/memories/media"), MediaPayload(foreignKey)));
        var crossSpace = await world.First.Client.PostAsJsonAsync(CoupleUrl(world.SpaceId, "/timeline"), new { title = "x", date = Day(Today), kind = "Photo", mediaItemIds = new[] { foreign } });
        await AssertProblem(crossSpace, HttpStatusCode.BadRequest, "validation_failed", "mediaItemIds");

        var many = await world.First.Client.PostAsJsonAsync(CoupleUrl(world.SpaceId, "/timeline"), new { title = "x", date = Day(Today), kind = "Photo", mediaItemIds = Enumerable.Range(0, 11).Select(_ => Guid.NewGuid()).ToArray() });
        await AssertProblem(many, HttpStatusCode.BadRequest, "validation_failed", "mediaItemIds");
    }

    [Theory]
    [InlineData("", "2020-05-17", "Trip", "title")]
    [InlineData("   ", "2020-05-17", "Trip", "title")]
    [InlineData("T", "2020-13-17", "Trip", "date")]
    [InlineData("T", "1800-01-01", "Trip", "date")]
    [InlineData("T", "2999-01-01", "Trip", "date")]
    [InlineData("T", "2020-05-17", "Party", "kind")]
    [InlineData("T", "2020-05-17", "1", "kind")]
    public async Task Invalid_entries_name_the_offending_field(string title, string date, string kind, string field)
    {
        var world = await CoupleSpace();

        var response = await world.First.Client.PostAsJsonAsync(CoupleUrl(world.SpaceId, "/timeline"), new { title, date, kind });

        await AssertProblem(response, HttpStatusCode.BadRequest, "validation_failed", field);
    }

    [Fact]
    public async Task Length_limits_are_enforced()
    {
        var world = await CoupleSpace();
        var date = Day(Today);

        Assert.Equal(HttpStatusCode.Created, (await world.First.Client.PostAsJsonAsync(CoupleUrl(world.SpaceId, "/timeline"), new { title = new string('t', 100), body = new string('b', 2000), date, kind = "Moment" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await world.First.Client.PostAsJsonAsync(CoupleUrl(world.SpaceId, "/timeline"), new { title = new string('t', 101), date, kind = "Moment" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await world.First.Client.PostAsJsonAsync(CoupleUrl(world.SpaceId, "/timeline"), new { title = "t", body = new string('b', 2001), date, kind = "Moment" })).StatusCode);
    }

    [Fact]
    public async Task Adding_an_entry_notifies_the_partner_and_hides_the_title_of_note_entries()
    {
        var world = await CoupleSpace();

        var trip = await AddEntry(world.First, world.SpaceId, "Secret trip title", kind: "Trip");
        var note = await AddEntry(world.First, world.SpaceId, "Private thoughts title", kind: "Note");

        var rows = await CoupleNotifications("couple.timeline_added");
        Assert.Equal(2, rows.Count);
        Assert.All(rows, row => Assert.Equal(world.Second.Id, row.UserId));
        var tripPayload = PayloadOf(rows[0]);
        Assert.Equal("Secret trip title", tripPayload.GetProperty("title").GetString());
        Assert.Equal(IdOf(trip), tripPayload.GetProperty("entryId").GetGuid());
        var notePayload = PayloadOf(rows[1]);
        Assert.False(notePayload.TryGetProperty("title", out _));
        Assert.DoesNotContain("Private thoughts title", rows[1].PayloadJson);
        Assert.Equal(IdOf(note), notePayload.GetProperty("entryId").GetGuid());
    }

    [Fact]
    public async Task Audit_entries_for_the_timeline_never_contain_titles_or_texts()
    {
        var world = await CoupleSpace();
        await AddEntry(world.First, world.SpaceId, extra: new { title = "Audit canary title", body = "Audit canary body", date = Day(Today), kind = "Moment" });

        var raw = await WithDb(db => db.AuditEntries.AsNoTracking().Where(entry => entry.SpaceId == world.SpaceId).Select(entry => entry.DetailsJson).ToListAsync());
        var details = raw.Select(text => text ?? "").ToList();

        Assert.DoesNotContain(details, text => text.Contains("canary", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task The_timeline_is_only_for_the_couple_that_owns_it()
    {
        var world = await CoupleSpace();
        var outsider = await NewUser();
        var entry = await AddEntry(world.First, world.SpaceId);

        await AssertProblem(await outsider.Client.GetAsync(CoupleUrl(world.SpaceId, "/timeline")), HttpStatusCode.NotFound, "not_found");
        await AssertProblem(await outsider.Client.GetAsync(CoupleUrl(world.SpaceId, $"/timeline/{IdOf(entry)}")), HttpStatusCode.NotFound, "not_found");
        await AssertProblem(await outsider.Client.PostAsJsonAsync(CoupleUrl(world.SpaceId, "/timeline"), new { title = "x", date = Day(Today), kind = "Moment" }), HttpStatusCode.NotFound, "not_found");
        var other = await CoupleSpace("Elsewhere");
        await AssertProblem(await other.First.Client.GetAsync(CoupleUrl(other.SpaceId, $"/timeline/{IdOf(entry)}")), HttpStatusCode.NotFound, "not_found");
    }
}
