using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Tests;

public sealed class PollsManageTests : PollsTestBase
{
    private static string PollUrl(Guid spaceId, Guid pollId, string path = "") => Url(spaceId, $"/polls/{pollId}{path}");

    [Fact]
    public async Task Edit_and_delete_belong_to_the_creator_and_to_admins_and_owners_only()
    {
        var world = await GroupSpace();
        var poll = await CreatePoll(world.Member, world.SpaceId, PollBody(kind: "Multiple", anonymous: true));
        var url = PollUrl(world.SpaceId, IdOf(poll));
        var edit = new { question = "New question?", description = "More", closesAt = DateTimeOffset.UtcNow.AddDays(4), allowAddOptions = true };

        await AssertProblem(await Send(world.Other.Client, HttpMethod.Put, url, edit), HttpStatusCode.Forbidden, "forbidden");
        await AssertProblem(await world.Other.Client.DeleteAsync(url), HttpStatusCode.Forbidden, "forbidden");
        await AssertProblem(await world.Other.Client.PostAsync(url + "/close", null), HttpStatusCode.Forbidden, "forbidden");
        await AssertProblem(await world.Other.Client.PostAsync(url + "/reopen", null), HttpStatusCode.Forbidden, "forbidden");

        var byCreator = await Send(world.Member.Client, HttpMethod.Put, url, edit);
        Assert.Equal(HttpStatusCode.OK, byCreator.StatusCode);
        var edited = await Body(byCreator);
        Assert.Equal("New question?", edited.GetProperty("question").GetString());
        Assert.Equal("More", edited.GetProperty("description").GetString());
        Assert.True(edited.GetProperty("allowAddOptions").GetBoolean());
        Assert.NotEqual(JsonValueKind.Null, edited.GetProperty("closesAt").ValueKind);
        Assert.Equal("Multiple", edited.GetProperty("kind").GetString());
        Assert.True(edited.GetProperty("anonymous").GetBoolean());
        Assert.Equal(3, edited.GetProperty("options").GetArrayLength());

        var byAdmin = await Body(await Send(world.Admin.Client, HttpMethod.Put, url, new { question = "Admin edit?" }));
        Assert.Equal("Admin edit?", byAdmin.GetProperty("question").GetString());
        Assert.Equal(JsonValueKind.Null, byAdmin.GetProperty("description").ValueKind);
        Assert.Equal(JsonValueKind.Null, byAdmin.GetProperty("closesAt").ValueKind);
        Assert.True(byAdmin.GetProperty("allowAddOptions").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await Send(world.Owner.Client, HttpMethod.Put, url, new { question = "Owner edit?" })).StatusCode);
        Assert.True(await AuditContains("poll.updated", world.SpaceId));

        await AssertProblem(await Send(world.Member.Client, HttpMethod.Put, url, new { question = "" }), HttpStatusCode.BadRequest, "validation_failed", "question");
        await AssertProblem(await Send(world.Member.Client, HttpMethod.Put, url, new { question = "Ok?", closesAt = DateTimeOffset.UtcNow.AddMinutes(-5) }), HttpStatusCode.BadRequest, "validation_failed", "closesAt");
        await AssertProblem(await Send(world.Member.Client, HttpMethod.Put, PollUrl(world.SpaceId, Guid.NewGuid()), edit), HttpStatusCode.NotFound, "not_found");

        Assert.Equal(HttpStatusCode.NoContent, (await world.Admin.Client.DeleteAsync(url)).StatusCode);
        await AssertNotFoundProblem(await world.Member.Client.GetAsync(url), "deleted poll");
        await AssertNotFoundProblem(await world.Member.Client.DeleteAsync(url), "deleted twice");
        await AssertNotFoundProblem(await Vote(world.Other, world.SpaceId, IdOf(poll), OptionId(poll, 0)), "vote on deleted");
        Assert.Empty(await Items(await world.Member.Client.GetAsync(Url(world.SpaceId, "/polls?status=all"))));
        Assert.True(await AuditContains("poll.deleted", world.SpaceId));
        Assert.NotNull(await WithDb(db => db.Polls.AsNoTracking().Where(row => row.Id == IdOf(poll)).Select(row => row.DeletedAt).SingleAsync()));

        var own = await CreatePoll(world.Other, world.SpaceId);
        Assert.Equal(HttpStatusCode.NoContent, (await world.Other.Client.DeleteAsync(PollUrl(world.SpaceId, IdOf(own)))).StatusCode);
    }

    [Fact]
    public async Task An_unchanged_past_closing_time_can_be_kept_when_editing_but_a_new_past_time_cannot()
    {
        var world = await GroupSpace();
        var poll = await CreatePoll(world.Owner, world.SpaceId, PollBody(closesAt: DateTimeOffset.UtcNow.AddHours(1)));
        var closesAt = poll.GetProperty("closesAt").GetDateTimeOffset();
        Factory.Clock.Offset = TimeSpan.FromHours(2);

        var kept = await Send(world.Owner.Client, HttpMethod.Put, PollUrl(world.SpaceId, IdOf(poll)), new { question = "Still here?", closesAt });
        Assert.Equal(HttpStatusCode.OK, kept.StatusCode);
        Assert.True((await Body(kept)).GetProperty("isClosed").GetBoolean());
        await AssertProblem(
            await Send(world.Owner.Client, HttpMethod.Put, PollUrl(world.SpaceId, IdOf(poll)), new { question = "Still here?", closesAt = closesAt.AddMinutes(5) }),
            HttpStatusCode.BadRequest, "validation_failed", "closesAt");
        var cleared = await Body(await Send(world.Owner.Client, HttpMethod.Put, PollUrl(world.SpaceId, IdOf(poll)), new { question = "Still here?" }));
        Assert.False(cleared.GetProperty("isClosed").GetBoolean());
        Assert.Equal(JsonValueKind.Null, cleared.GetProperty("closesAt").ValueKind);
    }

    [Fact]
    public async Task Options_can_be_added_by_members_only_when_allowed_otherwise_by_managers()
    {
        var world = await GroupSpace();
        var closed = await CreatePoll(world.Member, world.SpaceId);
        var open = await CreatePoll(world.Member, world.SpaceId, PollBody("Open?", Texts("A", "B"), allowAddOptions: true));

        await AssertProblem(await world.Other.Client.PostAsJsonAsync(PollUrl(world.SpaceId, IdOf(closed), "/options"), new { text = "Ramen" }), HttpStatusCode.Forbidden, "forbidden");
        var byCreator = await world.Member.Client.PostAsJsonAsync(PollUrl(world.SpaceId, IdOf(closed), "/options"), new { text = "Ramen" });
        Assert.Equal(HttpStatusCode.Created, byCreator.StatusCode);
        Assert.Equal(4, (await Body(byCreator)).GetProperty("options").GetArrayLength());
        var byAdmin = await world.Admin.Client.PostAsJsonAsync(PollUrl(world.SpaceId, IdOf(closed), "/options"), new { text = "Tacos" });
        Assert.Equal(HttpStatusCode.Created, byAdmin.StatusCode);

        var byMember = await world.Other.Client.PostAsJsonAsync(PollUrl(world.SpaceId, IdOf(open), "/options"), new { text = "  C  " });
        Assert.Equal(HttpStatusCode.Created, byMember.StatusCode);
        var added = await Body(byMember);
        Assert.Equal(new[] { "A", "B", "C" }, added.GetProperty("options").EnumerateArray().Select(option => option.GetProperty("text").GetString()).ToArray());
        Assert.Equal(0, Count(added, 2));
        await VoteOk(world.Owner, world.SpaceId, IdOf(open), OptionId(added, 2));

        await AssertProblem(await world.Other.Client.PostAsJsonAsync(PollUrl(world.SpaceId, IdOf(open), "/options"), new { text = " c " }), HttpStatusCode.BadRequest, "validation_failed", "text");
        await AssertProblem(await world.Other.Client.PostAsJsonAsync(PollUrl(world.SpaceId, IdOf(open), "/options"), new { text = "" }), HttpStatusCode.BadRequest, "validation_failed", "text");
        await AssertProblem(await world.Other.Client.PostAsJsonAsync(PollUrl(world.SpaceId, IdOf(open), "/options"), new { text = new string('x', 101) }), HttpStatusCode.BadRequest, "validation_failed", "text");
        await AssertProblem(await world.Other.Client.PostAsJsonAsync(PollUrl(world.SpaceId, IdOf(open), "/options"), new { date = "2030-01-01" }), HttpStatusCode.BadRequest, "validation_failed", "text");
        Assert.Equal(HttpStatusCode.NotFound, (await world.Other.Client.PostAsJsonAsync(PollUrl(world.SpaceId, Guid.NewGuid(), "/options"), new { text = "x" })).StatusCode);

        var allowed = await Body(await Send(world.Member.Client, HttpMethod.Put, PollUrl(world.SpaceId, IdOf(closed)), new { question = "Where?", allowAddOptions = true }));
        Assert.True(allowed.GetProperty("allowAddOptions").GetBoolean());
        Assert.Equal(HttpStatusCode.Created, (await world.Other.Client.PostAsJsonAsync(PollUrl(world.SpaceId, IdOf(closed), "/options"), new { text = "Curry" })).StatusCode);
    }

    [Fact]
    public async Task Adding_options_stops_at_twelve_and_on_closed_polls_and_date_polls_take_dates()
    {
        var world = await GroupSpace();
        var full = await CreatePoll(world.Owner, world.SpaceId, PollBody("Full?", Texts(Enumerable.Range(1, 12).Select(index => $"O{index}").ToArray()), allowAddOptions: true));
        await AssertProblem(await world.Member.Client.PostAsJsonAsync(PollUrl(world.SpaceId, IdOf(full), "/options"), new { text = "One too many" }), HttpStatusCode.Conflict, "too_many_options");

        var poll = await CreatePoll(world.Owner, world.SpaceId, PollBody("Day?", Dates(DaysFromToday(5), DaysFromToday(6)), optionType: "Date", allowAddOptions: true));
        var url = PollUrl(world.SpaceId, IdOf(poll), "/options");
        var added = await world.Member.Client.PostAsJsonAsync(url, new { date = DaysFromToday(7) });
        Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        Assert.Equal(DaysFromToday(7), (await Body(added)).GetProperty("options")[2].GetProperty("date").GetString());
        await AssertProblem(await world.Member.Client.PostAsJsonAsync(url, new { date = DaysFromToday(7) }), HttpStatusCode.BadRequest, "validation_failed", "date");
        await AssertProblem(await world.Member.Client.PostAsJsonAsync(url, new { date = DaysFromToday(-9) }), HttpStatusCode.BadRequest, "validation_failed", "date");
        await AssertProblem(await world.Member.Client.PostAsJsonAsync(url, new { date = "nope" }), HttpStatusCode.BadRequest, "validation_failed", "date");
        await AssertProblem(await world.Member.Client.PostAsJsonAsync(url, new { text = "tomorrow" }), HttpStatusCode.BadRequest, "validation_failed", "date");

        Assert.Equal(HttpStatusCode.OK, (await world.Owner.Client.PostAsync(PollUrl(world.SpaceId, IdOf(poll), "/close"), null)).StatusCode);
        await AssertProblem(await world.Member.Client.PostAsJsonAsync(url, new { date = DaysFromToday(8) }), HttpStatusCode.Conflict, "poll_closed");
        await AssertProblem(await world.Owner.Client.DeleteAsync(PollUrl(world.SpaceId, IdOf(poll), $"/options/{OptionId(poll, 0)}")), HttpStatusCode.Conflict, "poll_closed");
    }

    [Fact]
    public async Task Parallel_option_adds_never_exceed_twelve_or_duplicate_an_option()
    {
        var world = await GroupSpace();
        var poll = await CreatePoll(world.Owner, world.SpaceId, PollBody("Race?", Texts("A", "B", "C", "D", "E", "F", "G", "H"), allowAddOptions: true));
        var tasks = Enumerable.Range(0, 10)
            .Select(index => world.Member.Client.PostAsJsonAsync(PollUrl(world.SpaceId, IdOf(poll), "/options"), new { text = index < 6 ? $"New {index}" : "Same" }))
            .ToList();
        var responses = await Task.WhenAll(tasks);
        Assert.All(responses, response => Assert.Contains(response.StatusCode, new[] { HttpStatusCode.Created, HttpStatusCode.Conflict, HttpStatusCode.BadRequest }));

        var texts = await WithDb(db => db.PollOptions.AsNoTracking().Where(option => option.PollId == IdOf(poll)).Select(option => option.Text!).ToListAsync());
        Assert.Equal(12, texts.Count);
        Assert.Equal(texts.Count, texts.Select(text => text.ToUpperInvariant()).Distinct().Count());
    }

    [Fact]
    public async Task Options_without_votes_can_be_removed_by_managers_while_two_remain()
    {
        var world = await GroupSpace();
        var poll = await CreatePoll(world.Member, world.SpaceId, PollBody("Remove?", Texts("A", "B", "C")));
        var pollId = IdOf(poll);
        await VoteOk(world.Other, world.SpaceId, pollId, OptionId(poll, 0));

        await AssertProblem(await world.Other.Client.DeleteAsync(PollUrl(world.SpaceId, pollId, $"/options/{OptionId(poll, 2)}")), HttpStatusCode.Forbidden, "forbidden");
        await AssertProblem(await world.Member.Client.DeleteAsync(PollUrl(world.SpaceId, pollId, $"/options/{OptionId(poll, 0)}")), HttpStatusCode.Conflict, "option_has_votes");
        await AssertProblem(await world.Member.Client.DeleteAsync(PollUrl(world.SpaceId, pollId, $"/options/{Guid.NewGuid()}")), HttpStatusCode.NotFound, "not_found");

        var removed = await world.Member.Client.DeleteAsync(PollUrl(world.SpaceId, pollId, $"/options/{OptionId(poll, 2)}"));
        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        var view = await Body(removed);
        Assert.Equal(new[] { "A", "B" }, view.GetProperty("options").EnumerateArray().Select(option => option.GetProperty("text").GetString()).ToArray());
        await AssertProblem(await world.Member.Client.DeleteAsync(PollUrl(world.SpaceId, pollId, $"/options/{OptionId(poll, 1)}")), HttpStatusCode.Conflict, "min_options");

        await world.Other.Client.DeleteAsync(PollUrl(world.SpaceId, pollId, "/vote"));
        await AssertProblem(await world.Admin.Client.DeleteAsync(PollUrl(world.SpaceId, pollId, $"/options/{OptionId(poll, 1)}")), HttpStatusCode.Conflict, "min_options");
        var added = await world.Admin.Client.PostAsJsonAsync(PollUrl(world.SpaceId, pollId, "/options"), new { text = "D" });
        Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await world.Admin.Client.DeleteAsync(PollUrl(world.SpaceId, pollId, $"/options/{OptionId(poll, 0)}"))).StatusCode);
        var after = await GetPoll(world.Member, world.SpaceId, pollId);
        Assert.Equal(new[] { "B", "D" }, after.GetProperty("options").EnumerateArray().Select(option => option.GetProperty("text").GetString()).ToArray());

        var again = await world.Admin.Client.PostAsJsonAsync(PollUrl(world.SpaceId, pollId, "/options"), new { text = "E" });
        Assert.Equal(HttpStatusCode.Created, again.StatusCode);
        Assert.Equal(new[] { "B", "D", "E" }, (await Body(again)).GetProperty("options").EnumerateArray().Select(option => option.GetProperty("text").GetString()).ToArray());
    }

    [Fact]
    public async Task Close_is_idempotent_and_reopen_clears_the_manual_close_and_an_expired_closing_time()
    {
        var world = await GroupSpace();
        var poll = await CreatePoll(world.Member, world.SpaceId, PollBody(closesAt: DateTimeOffset.UtcNow.AddHours(5)));
        var url = PollUrl(world.SpaceId, IdOf(poll));

        var closed = await Body(await world.Admin.Client.PostAsync(url + "/close", null));
        Assert.True(closed.GetProperty("isClosed").GetBoolean());
        var closedAt = closed.GetProperty("closedAt").GetDateTimeOffset();
        var again = await Body(await world.Member.Client.PostAsync(url + "/close", null));
        Assert.Equal(closedAt.ToUnixTimeMilliseconds(), again.GetProperty("closedAt").GetDateTimeOffset().ToUnixTimeMilliseconds());

        var reopened = await Body(await world.Member.Client.PostAsync(url + "/reopen", null));
        Assert.False(reopened.GetProperty("isClosed").GetBoolean());
        Assert.Equal(JsonValueKind.Null, reopened.GetProperty("closedAt").ValueKind);
        Assert.NotEqual(JsonValueKind.Null, reopened.GetProperty("closesAt").ValueKind);
        Assert.False((await Body(await world.Member.Client.PostAsync(url + "/reopen", null))).GetProperty("isClosed").GetBoolean());

        await world.Member.Client.PostAsync(url + "/close", null);
        Factory.Clock.Offset = TimeSpan.FromHours(6);
        Assert.True((await GetPoll(world.Other, world.SpaceId, IdOf(poll))).GetProperty("isClosed").GetBoolean());
        var cleared = await Body(await world.Owner.Client.PostAsync(url + "/reopen", null));
        Assert.False(cleared.GetProperty("isClosed").GetBoolean());
        Assert.Equal(JsonValueKind.Null, cleared.GetProperty("closedAt").ValueKind);
        Assert.Equal(JsonValueKind.Null, cleared.GetProperty("closesAt").ValueKind);

        Assert.True(await AuditContains("poll.closed", world.SpaceId));
        Assert.True(await AuditContains("poll.reopened", world.SpaceId));
        var closeEntries = await WithDb(db => db.AuditEntries.CountAsync(entry => entry.SpaceId == world.SpaceId && entry.Action == "poll.closed"));
        Assert.Equal(2, closeEntries);
        await AssertNotFoundProblem(await world.Member.Client.PostAsync(PollUrl(world.SpaceId, Guid.NewGuid(), "/close"), null), "unknown poll");
    }

    [Fact]
    public async Task The_list_filters_by_status_is_newest_first_and_pages_without_gaps_or_repeats()
    {
        var world = await GroupSpace();
        var ids = new List<Guid>();
        for (var index = 0; index < 7; index++)
        {
            ids.Add(IdOf(await CreatePoll(world.Member, world.SpaceId, PollBody($"Poll {index}?"))));
        }

        await world.Member.Client.PostAsync(PollUrl(world.SpaceId, ids[1], "/close"), null);
        await world.Member.Client.PostAsync(PollUrl(world.SpaceId, ids[4], "/close"), null);
        var expiring = IdOf(await CreatePoll(world.Member, world.SpaceId, PollBody("Expiring?", closesAt: DateTimeOffset.UtcNow.AddHours(1))));

        var defaults = await Items(await world.Other.Client.GetAsync(Url(world.SpaceId, "/polls")));
        Assert.Equal(6, defaults.Count);
        Assert.DoesNotContain(defaults, item => IdOf(item) == ids[1] || IdOf(item) == ids[4]);
        Assert.Equal(defaults.Select(IdOf).ToArray(), new[] { expiring, ids[6], ids[5], ids[3], ids[2], ids[0] });
        Assert.Equal(defaults.Select(IdOf).ToArray(), (await Items(await world.Other.Client.GetAsync(Url(world.SpaceId, "/polls?status=OPEN")))).Select(IdOf).ToArray());

        var closed = await Items(await world.Other.Client.GetAsync(Url(world.SpaceId, "/polls?status=closed")));
        Assert.Equal(new[] { ids[4], ids[1] }, closed.Select(IdOf).ToArray());

        Factory.Clock.Offset = TimeSpan.FromHours(2);
        Assert.Equal(new[] { expiring, ids[4], ids[1] }, (await Items(await world.Other.Client.GetAsync(Url(world.SpaceId, "/polls?status=closed")))).Select(IdOf).ToArray());
        Assert.Equal(5, (await Items(await world.Other.Client.GetAsync(Url(world.SpaceId, "/polls?status=open")))).Count);
        Factory.Clock.Offset = TimeSpan.Zero;

        var everything = new List<Guid>();
        string? cursor = null;
        var pages = 0;
        do
        {
            var suffix = cursor is null ? "" : "&cursor=" + Uri.EscapeDataString(cursor);
            var page = await Body(await world.Other.Client.GetAsync(Url(world.SpaceId, "/polls?status=all&limit=3" + suffix)));
            var items = page.GetProperty("items").EnumerateArray().ToList();
            Assert.True(items.Count <= 3);
            everything.AddRange(items.Select(IdOf));
            cursor = page.GetProperty("nextCursor").ValueKind == JsonValueKind.Null ? null : page.GetProperty("nextCursor").GetString();
            pages++;
        }
        while (cursor is not null && pages < 10);

        Assert.Equal(3, pages);
        Assert.Equal(8, everything.Count);
        Assert.Equal(everything.Count, everything.Distinct().Count());
        Assert.Equal(new[] { expiring, ids[6], ids[5], ids[4], ids[3], ids[2], ids[1], ids[0] }, everything);

        Assert.Equal(8, (await Items(await world.Other.Client.GetAsync(Url(world.SpaceId, "/polls?status=all&limit=500")))).Count);
        Assert.Single(await Items(await world.Other.Client.GetAsync(Url(world.SpaceId, "/polls?status=all&limit=0"))));
        await AssertProblem(await world.Other.Client.GetAsync(Url(world.SpaceId, "/polls?status=archived")), HttpStatusCode.BadRequest, "validation_failed", "status");
        await AssertProblem(await world.Other.Client.GetAsync(Url(world.SpaceId, "/polls?cursor=garbage")), HttpStatusCode.BadRequest, "validation_failed", "cursor");

        var otherSpace = await CreateSpace(world.Owner, name: "Elsewhere");
        Assert.Empty(await Items(await world.Owner.Client.GetAsync(Url(otherSpace, "/polls?status=all"))));
    }

    [Fact]
    public async Task Polls_with_the_same_creation_instant_still_page_deterministically()
    {
        var world = await GroupSpace();
        var instant = DateTimeOffset.UtcNow.AddMinutes(-10);
        await WithDb(async db =>
        {
            for (var index = 0; index < 5; index++)
            {
                var poll = new Framily.Api.Modules.Polls.Poll { Id = Guid.NewGuid(), SpaceId = world.SpaceId, CreatedById = world.Member.Id, Question = $"Tie {index}", CreatedAt = instant };
                poll.Options.Add(new Framily.Api.Modules.Polls.PollOption { Id = Guid.NewGuid(), PollId = poll.Id, Position = 0, Text = "a", CreatedAt = instant });
                poll.Options.Add(new Framily.Api.Modules.Polls.PollOption { Id = Guid.NewGuid(), PollId = poll.Id, Position = 1, Text = "b", CreatedAt = instant });
                db.Polls.Add(poll);
            }

            await db.SaveChangesAsync();
            return 0;
        });

        var seen = new List<Guid>();
        string? cursor = null;
        do
        {
            var suffix = cursor is null ? "" : "&cursor=" + Uri.EscapeDataString(cursor);
            var page = await Body(await world.Other.Client.GetAsync(Url(world.SpaceId, "/polls?limit=2" + suffix)));
            seen.AddRange(page.GetProperty("items").EnumerateArray().Select(IdOf));
            cursor = page.GetProperty("nextCursor").ValueKind == JsonValueKind.Null ? null : page.GetProperty("nextCursor").GetString();
        }
        while (cursor is not null);

        Assert.Equal(5, seen.Count);
        Assert.Equal(5, seen.Distinct().Count());
        Assert.Equal(seen.OrderByDescending(id => id.ToString("N"), StringComparer.Ordinal).ToList(), seen);
    }

    [Fact]
    public async Task Malformed_poll_bodies_and_ids_never_produce_a_server_error()
    {
        var world = await GroupSpace();
        var poll = await CreatePoll(world.Owner, world.SpaceId);
        foreach (var json in new[] { "", "null", "[]", "{", "\"x\"", "{\"options\":5}", "{\"options\":[null,null]}", "{\"question\":\"q\",\"kind\":\"Single\",\"optionType\":\"Text\",\"options\":[null,{\"text\":\"a\"}],\"closesAt\":\"nope\"}", "{\"optionIds\":[null]}" })
        {
            foreach (var path in new[] { "/polls", $"/polls/{IdOf(poll)}/options", $"/polls/{IdOf(poll)}/vote", $"/polls/{IdOf(poll)}" })
            {
                var method = path.EndsWith("/vote", StringComparison.Ordinal) || path == $"/polls/{IdOf(poll)}" ? HttpMethod.Put : HttpMethod.Post;
                using var response = await SendRaw(world.Owner.Client, method, Url(world.SpaceId, path), json);
                Assert.True((int)response.StatusCode is >= 400 and < 500, $"{method} {path} with '{json}' answered {(int)response.StatusCode}");
                Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            }
        }

        foreach (var path in new[] { "/polls/not-a-guid", $"/polls/{IdOf(poll)}/options/not-a-guid" })
        {
            using var response = await world.Owner.Client.DeleteAsync(Url(world.SpaceId, path));
            Assert.True((int)response.StatusCode is >= 400 and < 500);
        }

        var unchanged = await GetPoll(world.Owner, world.SpaceId, IdOf(poll));
        Assert.Equal(3, unchanged.GetProperty("options").GetArrayLength());
    }
}
