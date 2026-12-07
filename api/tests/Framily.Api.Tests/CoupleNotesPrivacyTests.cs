using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Tests;

public sealed class CoupleNotesPrivacyTests : CoupleTestBase
{
    private const string SecretBody = "CANARY-BODY-7d1f0c";
    private const string SecretTitle = "CANARY-TITLE-3b9a42";

    private static string NoteUrl(Guid spaceId, Guid noteId) => CoupleUrl(spaceId, $"/notes/{noteId}");

    private static async Task<string> TextOf(HttpResponseMessage response) => await response.Content.ReadAsStringAsync();

    private static string Normalise(string text) => System.Text.RegularExpressions.Regex.Replace(text, "\"(traceId|instance)\":\"[^\"]*\"", "");

    private async Task<(CoupleWorld World, Guid NoteId)> WorldWithPrivateNote()
    {
        var world = await CoupleSpace();
        var note = await AddNote(world.First, world.SpaceId, SecretBody, SecretTitle);
        return (world, IdOf(note));
    }

    [Fact]
    public async Task Notes_default_to_mine_and_the_author_reads_them_back()
    {
        var world = await CoupleSpace();
        var created = await CreatedBody(world.First, CoupleUrl(world.SpaceId, "/notes"), new { title = SecretTitle, body = SecretBody });

        Assert.Equal("Mine", created.GetProperty("visibility").GetString());
        Assert.Equal(SecretTitle, created.GetProperty("title").GetString());
        Assert.Equal(SecretBody, created.GetProperty("body").GetString());
        Assert.True(created.GetProperty("isMine").GetBoolean());
        Assert.Equal(JsonValueKind.Null, created.GetProperty("updatedAt").ValueKind);
        var fetched = await GetOk(world.First, NoteUrl(world.SpaceId, IdOf(created)));
        Assert.Equal(SecretBody, fetched.GetProperty("body").GetString());
        var listed = await GetOk(world.First, CoupleUrl(world.SpaceId, "/notes"));
        Assert.Equal(IdOf(created), IdOf(Assert.Single(listed.GetProperty("items").EnumerateArray())));
    }

    [Fact]
    public async Task The_partner_gets_404_for_read_update_and_delete_and_the_answer_is_identical_to_a_note_that_does_not_exist()
    {
        var (world, noteId) = await WorldWithPrivateNote();
        var missing = Guid.NewGuid();

        foreach (var (method, payload) in new (HttpMethod, object?)[]
        {
            (HttpMethod.Get, null),
            (HttpMethod.Put, new { title = "hijack", body = "hijack", visibility = "Shared" }),
            (HttpMethod.Delete, null),
        })
        {
            using var real = await Send(world.Second.Client, method, NoteUrl(world.SpaceId, noteId), payload);
            using var unknown = await Send(world.Second.Client, method, NoteUrl(world.SpaceId, missing), payload);
            await AssertProblem(real, HttpStatusCode.NotFound, "not_found");
            Assert.Equal(real.StatusCode, unknown.StatusCode);
            Assert.Equal(Normalise(await TextOf(unknown)), Normalise(await TextOf(real)));
        }

        var still = await GetOk(world.First, NoteUrl(world.SpaceId, noteId));
        Assert.Equal(SecretBody, still.GetProperty("body").GetString());
        Assert.Equal("Mine", still.GetProperty("visibility").GetString());
        Assert.Equal(1, await WithDb(db => db.CoupleNotes.CountAsync(note => note.Id == noteId)));
    }

    [Fact]
    public async Task The_partners_list_never_contains_the_note_not_even_as_a_count_or_a_title()
    {
        var (world, _) = await WorldWithPrivateNote();
        await AddNote(world.First, world.SpaceId, "another " + SecretBody, "another " + SecretTitle);

        foreach (var url in new[] { "/notes", "/notes?visibility=Mine", "/notes?visibility=Shared", "/notes?limit=50" })
        {
            var text = await TextOf(await world.Second.Client.GetAsync(CoupleUrl(world.SpaceId, url)));
            Assert.DoesNotContain("CANARY", text);
            var list = JsonDocument.Parse(text).RootElement;
            Assert.Empty(list.GetProperty("items").EnumerateArray());
            Assert.Equal(JsonValueKind.Null, list.GetProperty("nextCursor").ValueKind);
        }

        Assert.Equal(2, (await GetOk(world.First, CoupleUrl(world.SpaceId, "/notes"))).GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task The_overview_never_counts_or_reveals_mine_notes()
    {
        var (world, _) = await WorldWithPrivateNote();
        await AddNote(world.Second, world.SpaceId, "their own " + SecretBody, "their own " + SecretTitle);

        var forSecond = await TextOf(await world.Second.Client.GetAsync(CoupleUrl(world.SpaceId, "/overview")));
        var forFirst = await TextOf(await world.First.Client.GetAsync(CoupleUrl(world.SpaceId, "/overview")));

        Assert.DoesNotContain("CANARY", forSecond);
        Assert.DoesNotContain("CANARY", forFirst);
        Assert.Equal(0, JsonDocument.Parse(forSecond).RootElement.GetProperty("sharedNotesCount").GetInt32());
        Assert.Equal(0, JsonDocument.Parse(forFirst).RootElement.GetProperty("sharedNotesCount").GetInt32());

        await AddNote(world.First, world.SpaceId, "shared " + SecretBody, "shared " + SecretTitle, "Shared");
        Assert.Equal(1, (await GetOk(world.Second, CoupleUrl(world.SpaceId, "/overview"))).GetProperty("sharedNotesCount").GetInt32());
        Assert.Equal(1, (await GetOk(world.First, CoupleUrl(world.SpaceId, "/overview"))).GetProperty("sharedNotesCount").GetInt32());
    }

    [Fact]
    public async Task The_space_owner_and_admins_have_no_special_access_to_notes()
    {
        var first = await NewUser();
        var second = await NewUser();
        var spaceId = await CreateSpace(first, "Couple", "Us");
        await JoinSpace(first, spaceId, second, "Admin");
        var theirs = await AddNote(second, spaceId, SecretBody, SecretTitle);

        Assert.Equal("Owner", await RoleOf(first, spaceId, first.Id));
        Assert.Equal("Admin", await RoleOf(first, spaceId, second.Id));
        await AssertProblem(await first.Client.GetAsync(NoteUrl(spaceId, IdOf(theirs))), HttpStatusCode.NotFound, "not_found");
        await AssertProblem(await first.Client.DeleteAsync(NoteUrl(spaceId, IdOf(theirs))), HttpStatusCode.NotFound, "not_found");
        Assert.Empty((await GetOk(first, CoupleUrl(spaceId, "/notes"))).GetProperty("items").EnumerateArray());

        var mine = await AddNote(first, spaceId, SecretBody, SecretTitle);
        await AssertProblem(await second.Client.GetAsync(NoteUrl(spaceId, IdOf(mine))), HttpStatusCode.NotFound, "not_found");
    }

    [Fact]
    public async Task No_read_endpoint_the_partner_can_reach_ever_returns_the_note_text()
    {
        var (world, noteId) = await WorldWithPrivateNote();
        await SetInfo(world.First, world.SpaceId, Day(Today.AddDays(-120)), "Us");
        await AddEntry(world.First, world.SpaceId, "Plain entry", kind: "Moment");
        await AddIdea(world.First, world.SpaceId);
        var urls = new List<string>
        {
            CoupleUrl(world.SpaceId), CoupleUrl(world.SpaceId, "/overview"), CoupleUrl(world.SpaceId, "/timeline"),
            CoupleUrl(world.SpaceId, "/timeline?include=milestones"), CoupleUrl(world.SpaceId, "/date-nights"), CoupleUrl(world.SpaceId, "/date-nights/random"),
            CoupleUrl(world.SpaceId, "/notes"), Url(world.SpaceId, ""), Url(world.SpaceId, "/members"), Url(world.SpaceId, "/modules"),
            Url(world.SpaceId, "/calendar"), Url(world.SpaceId, "/important-dates"), Url(world.SpaceId, "/feed/posts"), Url(world.SpaceId, "/memories/media"),
            Url(world.SpaceId, "/lists"), Url(world.SpaceId, "/quotes"), "/api/spaces", "/api/notifications", "/api/feed/updates", "/api/me/calendar",
            "/api/accounts/me", "/api/accounts/me/export", "/api/me/notification-preferences",
        };

        foreach (var url in urls)
        {
            var response = await world.Second.Client.GetAsync(url);
            var text = await TextOf(response);
            Assert.True((int)response.StatusCode < 500, $"{url} answered {(int)response.StatusCode}");
            Assert.DoesNotContain("CANARY", text);
            Assert.DoesNotContain(noteId.ToString(), text);
        }
    }

    [Fact]
    public async Task The_partners_export_and_notifications_contain_no_trace_of_mine_notes()
    {
        var (world, noteId) = await WorldWithPrivateNote();
        await AddNote(world.First, world.SpaceId, "x " + SecretBody, "x " + SecretTitle, "Shared");
        await AddNote(world.Second, world.SpaceId, "partner " + SecretBody, "partner " + SecretTitle);

        var export = await TextOf(await world.Second.Client.GetAsync("/api/accounts/me/export"));

        Assert.DoesNotContain(noteId.ToString(), export);
        Assert.DoesNotContain("\"" + SecretTitle + "\"", export);
        Assert.DoesNotContain("\"x " + SecretTitle + "\"", export);
        Assert.DoesNotContain("\"" + SecretBody + "\"", export);
        Assert.Contains("partner " + SecretBody, export);
        var rows = await WithDb(db => db.Notifications.AsNoTracking().Where(row => row.UserId == world.Second.Id).Select(row => row.PayloadJson + row.Type).ToListAsync());
        Assert.DoesNotContain(rows, text => text.Contains("CANARY"));

        var firstExport = await TextOf(await world.First.Client.GetAsync("/api/accounts/me/export"));
        Assert.Contains(SecretBody, firstExport);
        Assert.DoesNotContain("partner " + SecretBody, firstExport);
    }

    [Fact]
    public async Task Notes_never_leak_into_the_audit_log_and_private_notes_leave_no_audit_trail()
    {
        var (world, _) = await WorldWithPrivateNote();
        var second = await AddNote(world.First, world.SpaceId, "to share " + SecretBody, "to share " + SecretTitle);
        var response = await world.First.Client.PutAsJsonAsync(NoteUrl(world.SpaceId, IdOf(second)), new { title = "to share " + SecretTitle, body = "edited " + SecretBody, visibility = "Shared" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await AddNote(world.First, world.SpaceId, "born shared " + SecretBody, "born shared " + SecretTitle, "Shared");

        var entries = await WithDb(db => db.AuditEntries.AsNoTracking().Where(entry => entry.SpaceId == world.SpaceId).ToListAsync());

        Assert.DoesNotContain(entries, entry => (entry.DetailsJson ?? "").Contains("CANARY") || (entry.TargetId ?? "").Contains("CANARY") || entry.Action.Contains("CANARY"));
        Assert.Equal(2, entries.Count(entry => entry.Action == "couple.note.shared"));
        Assert.DoesNotContain(entries, entry => entry.Action.StartsWith("couple.note", StringComparison.Ordinal) && entry.Action != "couple.note.shared");
        Assert.All(entries.Where(entry => entry.Action == "couple.note.shared"), entry => Assert.Null(entry.DetailsJson));
    }

    [Fact]
    public async Task Note_text_and_titles_are_encrypted_at_rest()
    {
        var (world, noteId) = await WorldWithPrivateNote();

        var row = await WithDb(db => db.CoupleNotes.AsNoTracking().SingleAsync(note => note.Id == noteId));

        Assert.DoesNotContain("CANARY", row.BodyCipher);
        Assert.DoesNotContain("CANARY", row.TitleCipher ?? "");
        Assert.NotEqual(SecretBody, row.BodyCipher);
        Assert.NotNull(row.TitleCipher);
        var raw = await WithDb(db => db.Database.SqlQueryRaw<string>("SELECT \"BodyCipher\" AS \"Value\" FROM couple_notes WHERE \"SpaceId\" = {0}", world.SpaceId).ToListAsync());
        Assert.DoesNotContain(raw, text => text.Contains("CANARY"));
    }

    [Fact]
    public async Task Only_the_author_can_switch_a_note_between_mine_and_shared_and_the_partner_sees_it_only_while_shared()
    {
        var (world, noteId) = await WorldWithPrivateNote();
        await AssertProblem(await world.Second.Client.GetAsync(NoteUrl(world.SpaceId, noteId)), HttpStatusCode.NotFound, "not_found");

        var shared = await world.First.Client.PutAsJsonAsync(NoteUrl(world.SpaceId, noteId), new { title = SecretTitle, body = SecretBody, visibility = "Shared" });
        Assert.Equal("Shared", (await JsonOf(shared)).GetProperty("visibility").GetString());

        var seen = await GetOk(world.Second, NoteUrl(world.SpaceId, noteId));
        Assert.Equal(SecretBody, seen.GetProperty("body").GetString());
        Assert.False(seen.GetProperty("isMine").GetBoolean());
        Assert.Equal(world.First.Id, seen.GetProperty("author").GetProperty("userId").GetGuid());
        Assert.Equal(noteId, IdOf(Assert.Single((await GetOk(world.Second, CoupleUrl(world.SpaceId, "/notes"))).GetProperty("items").EnumerateArray())));

        await AssertProblem(await world.Second.Client.PutAsJsonAsync(NoteUrl(world.SpaceId, noteId), new { title = "x", body = "x", visibility = "Mine" }), HttpStatusCode.Forbidden, "forbidden");
        await AssertProblem(await world.Second.Client.DeleteAsync(NoteUrl(world.SpaceId, noteId)), HttpStatusCode.Forbidden, "forbidden");
        Assert.Equal("Shared", (await GetOk(world.First, NoteUrl(world.SpaceId, noteId))).GetProperty("visibility").GetString());

        var back = await world.First.Client.PutAsJsonAsync(NoteUrl(world.SpaceId, noteId), new { title = SecretTitle, body = SecretBody, visibility = "Mine" });
        Assert.Equal("Mine", (await JsonOf(back)).GetProperty("visibility").GetString());
        await AssertProblem(await world.Second.Client.GetAsync(NoteUrl(world.SpaceId, noteId)), HttpStatusCode.NotFound, "not_found");
        Assert.Empty((await GetOk(world.Second, CoupleUrl(world.SpaceId, "/notes"))).GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task Deleting_a_note_removes_the_row_for_good()
    {
        var (world, noteId) = await WorldWithPrivateNote();

        Assert.Equal(HttpStatusCode.NoContent, (await world.First.Client.DeleteAsync(NoteUrl(world.SpaceId, noteId))).StatusCode);

        Assert.Equal(0, await WithDb(db => db.CoupleNotes.CountAsync(note => note.Id == noteId)));
        await AssertProblem(await world.First.Client.GetAsync(NoteUrl(world.SpaceId, noteId)), HttpStatusCode.NotFound, "not_found");
    }

    [Fact]
    public async Task Leaving_deletes_my_private_notes_and_anonymises_the_shared_ones()
    {
        var world = await CoupleSpace();
        var mine = IdOf(await AddNote(world.Second, world.SpaceId, SecretBody, SecretTitle));
        var shared = IdOf(await AddNote(world.Second, world.SpaceId, "shared " + SecretBody, "shared " + SecretTitle, "Shared"));
        var partners = IdOf(await AddNote(world.First, world.SpaceId, "partner " + SecretBody, "partner " + SecretTitle));

        Assert.Equal(HttpStatusCode.NoContent, (await world.Second.Client.PostAsync(Url(world.SpaceId, "/leave"), null)).StatusCode);

        Assert.Equal(0, await WithDb(db => db.CoupleNotes.CountAsync(note => note.Id == mine)));
        var left = await WithDb(db => db.CoupleNotes.AsNoTracking().SingleAsync(note => note.Id == shared));
        Assert.Null(left.AuthorId);
        Assert.Equal(1, await WithDb(db => db.CoupleNotes.CountAsync(note => note.Id == partners)));
        var seen = await GetOk(world.First, NoteUrl(world.SpaceId, shared));
        Assert.False(seen.GetProperty("isMine").GetBoolean());
        Assert.True(seen.GetProperty("author").GetProperty("isFormerMember").GetBoolean());
        await AssertProblem(await world.First.Client.DeleteAsync(NoteUrl(world.SpaceId, shared)), HttpStatusCode.Forbidden, "forbidden");
        Assert.Equal(SecretBody, (await GetOk(world.First, NoteUrl(world.SpaceId, partners))).GetProperty("body").GetString()!.Replace("partner ", ""));
    }

    [Fact]
    public async Task Deleting_an_account_deletes_all_of_its_notes_and_keeps_the_partners()
    {
        var world = await CoupleSpace();
        await AddNote(world.Second, world.SpaceId, SecretBody, SecretTitle);
        await AddNote(world.Second, world.SpaceId, "shared " + SecretBody, "shared " + SecretTitle, "Shared");
        var partners = IdOf(await AddNote(world.First, world.SpaceId, "partner " + SecretBody, "partner " + SecretTitle));
        var partnersShared = IdOf(await AddNote(world.First, world.SpaceId, "partner shared " + SecretBody, "partner shared " + SecretTitle, "Shared"));

        await DeleteAccount(world.Second);

        var rows = await WithDb(db => db.CoupleNotes.AsNoTracking().Where(note => note.SpaceId == world.SpaceId).Select(note => note.Id).ToListAsync());
        Assert.Equal(new[] { partners, partnersShared }.Order(), rows.Order());
        var list = (await GetOk(world.First, CoupleUrl(world.SpaceId, "/notes"))).GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(2, list.Count);
    }

    [Fact]
    public async Task After_the_relationship_ended_authors_keep_their_notes_and_can_delete_them_but_cannot_add_or_edit()
    {
        var (world, noteId) = await WorldWithPrivateNote();
        var partnersNote = IdOf(await AddNote(world.Second, world.SpaceId, "partner " + SecretBody, "partner " + SecretTitle));
        Assert.Equal(HttpStatusCode.NoContent, (await world.Second.Client.PostAsync(CoupleUrl(world.SpaceId, "/end"), null)).StatusCode);

        Assert.Equal(SecretBody, (await GetOk(world.First, NoteUrl(world.SpaceId, noteId))).GetProperty("body").GetString());
        await AssertProblem(await world.Second.Client.GetAsync(NoteUrl(world.SpaceId, noteId)), HttpStatusCode.NotFound, "not_found");
        await AssertProblem(await world.First.Client.PostAsJsonAsync(CoupleUrl(world.SpaceId, "/notes"), new { body = "new" }), HttpStatusCode.Conflict, "space_archived");
        await AssertProblem(await world.First.Client.PutAsJsonAsync(NoteUrl(world.SpaceId, noteId), new { body = "edit" }), HttpStatusCode.Conflict, "space_archived");

        var export = await TextOf(await world.First.Client.GetAsync("/api/accounts/me/export"));
        Assert.Contains(SecretBody, export);
        Assert.DoesNotContain("partner " + SecretBody, export);
        Assert.Equal(HttpStatusCode.NoContent, (await world.First.Client.DeleteAsync(NoteUrl(world.SpaceId, noteId))).StatusCode);
        Assert.Equal(1, await WithDb(db => db.CoupleNotes.CountAsync(note => note.Id == partnersNote)));
    }

    [Theory]
    [InlineData(null, "", "body")]
    [InlineData("t", "   ", "body")]
    [InlineData("t", "b", "visibility")]
    public async Task Invalid_notes_name_the_offending_field(string? title, string noteBody, string field)
    {
        var world = await CoupleSpace();
        var visibility = field == "visibility" ? "Everyone" : "Mine";

        var response = await world.First.Client.PostAsJsonAsync(CoupleUrl(world.SpaceId, "/notes"), new { title, body = noteBody, visibility });

        await AssertProblem(response, HttpStatusCode.BadRequest, "validation_failed", field);
    }

    [Fact]
    public async Task Length_limits_apply_to_notes_and_titles()
    {
        var world = await CoupleSpace();
        var url = CoupleUrl(world.SpaceId, "/notes");

        Assert.Equal(HttpStatusCode.Created, (await world.First.Client.PostAsJsonAsync(url, new { title = new string('t', 80), body = new string('b', 5000) })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await world.First.Client.PostAsJsonAsync(url, new { title = new string('t', 81), body = "b" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await world.First.Client.PostAsJsonAsync(url, new { body = new string('b', 5001) })).StatusCode);
    }

    [Fact]
    public async Task Non_members_and_other_couples_cannot_reach_a_note_either()
    {
        var (world, noteId) = await WorldWithPrivateNote();
        var outsider = await NewUser();
        var other = await CoupleSpace("Elsewhere");

        await AssertProblem(await outsider.Client.GetAsync(NoteUrl(world.SpaceId, noteId)), HttpStatusCode.NotFound, "not_found");
        await AssertProblem(await outsider.Client.GetAsync(CoupleUrl(world.SpaceId, "/notes")), HttpStatusCode.NotFound, "not_found");
        await AssertProblem(await other.First.Client.GetAsync(NoteUrl(other.SpaceId, noteId)), HttpStatusCode.NotFound, "not_found");
        await AssertProblem(await other.First.Client.GetAsync(NoteUrl(world.SpaceId, noteId)), HttpStatusCode.NotFound, "not_found");
    }
}
