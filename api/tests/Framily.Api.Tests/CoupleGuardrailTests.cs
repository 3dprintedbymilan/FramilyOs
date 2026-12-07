using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Tests;

public sealed class CoupleGuardrailTests : CoupleTestBase
{
    private async Task<JsonElement> SpaceOf(TestUser user, Guid spaceId) => await GetOk(user, $"/api/spaces/{spaceId}");

    [Theory]
    [InlineData("Friends")]
    [InlineData("Family")]
    [InlineData("Personal")]
    [InlineData("Festival")]
    public async Task Other_space_types_answer_module_disabled_on_every_couple_route_even_when_the_module_is_switched_on(string type)
    {
        var owner = await NewUser();
        var spaceId = await CreateSpace(owner, type, "Not a couple");
        var urls = new[] { "", "/overview", "/timeline", "/notes", "/date-nights", "/date-nights/random" };

        foreach (var url in urls)
        {
            await AssertProblem(await owner.Client.GetAsync(CoupleUrl(spaceId, url)), HttpStatusCode.NotFound, "module_disabled");
        }

        await SetModule(owner, spaceId, "couple", true);
        foreach (var url in urls)
        {
            await AssertProblem(await owner.Client.GetAsync(CoupleUrl(spaceId, url)), HttpStatusCode.NotFound, "module_disabled");
        }

        await AssertProblem(await owner.Client.PutAsJsonAsync(CoupleUrl(spaceId), new { startDate = "2020-01-01" }), HttpStatusCode.NotFound, "module_disabled");
        await AssertProblem(await owner.Client.PostAsync(CoupleUrl(spaceId, "/end"), null), HttpStatusCode.NotFound, "module_disabled");
        Assert.Equal(0, await WithDb(db => db.CoupleInfos.CountAsync(info => info.SpaceId == spaceId)));
    }

    [Fact]
    public async Task The_couple_module_is_on_by_default_in_couple_spaces_and_a_member_can_switch_it_off()
    {
        var world = await CoupleSpace();

        var modules = (await GetOk(world.First, Url(world.SpaceId, "/modules"))).EnumerateArray().ToList();
        Assert.True(modules.Single(item => item.GetProperty("key").GetString() == "couple").GetProperty("enabled").GetBoolean());

        await SetModule(world.First, world.SpaceId, "couple", false);
        await AssertProblem(await world.First.Client.GetAsync(CoupleUrl(world.SpaceId)), HttpStatusCode.NotFound, "module_disabled");
    }

    [Fact]
    public async Task A_third_person_cannot_join_a_couple_space_and_gets_couple_full()
    {
        var world = await CoupleSpace();
        var third = await NewUser();
        var (_, code) = await CreateSpaceInvite(world.First, world.SpaceId);

        var response = await JoinWith(third, code);

        await AssertProblem(response, HttpStatusCode.Conflict, "couple_full");
        Assert.Equal(2, await WithDb(db => db.SpaceMembers.CountAsync(member => member.SpaceId == world.SpaceId)));
    }

    [Fact]
    public async Task A_person_can_only_be_an_active_partner_in_one_couple_space()
    {
        var world = await CoupleSpace();

        var second = await world.First.Client.PostAsJsonAsync("/api/spaces", new { name = "Another us", type = "Couple" });
        await AssertProblem(second, HttpStatusCode.Conflict, "already_in_couple");
        Assert.Equal(HttpStatusCode.Created, (await world.First.Client.PostAsJsonAsync("/api/spaces", new { name = "Friends too", type = "Friends" })).StatusCode);

        var stranger = await NewUser();
        var elsewhere = await CreateSpace(stranger, "Couple", "Elsewhere");
        var (_, code) = await CreateSpaceInvite(stranger, elsewhere);
        await AssertProblem(await JoinWith(world.Second, code), HttpStatusCode.Conflict, "already_in_couple");
        Assert.Equal(1, await WithDb(db => db.SpaceMembers.CountAsync(member => member.SpaceId == elsewhere)));
        var invite = await WithDb(db => db.SpaceInvites.AsNoTracking().SingleAsync(row => row.SpaceId == elsewhere));
        Assert.Equal(0, invite.UsedCount);
    }

    [Fact]
    public async Task After_a_couple_space_is_archived_both_people_may_start_a_new_one()
    {
        var world = await CoupleSpace();
        Assert.Equal(HttpStatusCode.NoContent, (await world.First.Client.PostAsync(CoupleUrl(world.SpaceId, "/end"), null)).StatusCode);

        Assert.Equal(HttpStatusCode.Created, (await world.First.Client.PostAsJsonAsync("/api/spaces", new { name = "New chapter", type = "Couple" })).StatusCode);
        var stranger = await NewUser();
        var elsewhere = await CreateSpace(stranger, "Couple", "Elsewhere");
        var (_, code) = await CreateSpaceInvite(stranger, elsewhere);
        Assert.Equal(HttpStatusCode.OK, (await JoinWith(world.Second, code)).StatusCode);
    }

    [Fact]
    public async Task Ending_the_relationship_archives_the_space_notifies_the_partner_neutrally_and_removes_the_anniversary()
    {
        var world = await CoupleSpace("Our home");
        await SetInfo(world.First, world.SpaceId, Day(Today.AddDays(-400)), "Us");
        Assert.Single((await GetOk(world.First, Url(world.SpaceId, "/important-dates"))).GetProperty("items").EnumerateArray());

        Assert.Equal(HttpStatusCode.NoContent, (await world.Second.Client.PostAsync(CoupleUrl(world.SpaceId, "/end"), null)).StatusCode);

        var detail = await SpaceOf(world.First, world.SpaceId);
        Assert.NotEqual(JsonValueKind.Null, detail.GetProperty("archivedAt").ValueKind);
        var summary = (await GetOk(world.First, "/api/spaces")).EnumerateArray().Single(item => item.GetProperty("id").GetGuid() == world.SpaceId);
        Assert.NotEqual(JsonValueKind.Null, summary.GetProperty("archivedAt").ValueKind);
        var row = Assert.Single(await CoupleNotifications("couple.ended"));
        Assert.Equal(world.First.Id, row.UserId);
        var payload = PayloadOf(row);
        Assert.Equal(world.SpaceId, payload.GetProperty("spaceId").GetGuid());
        Assert.Equal("Our home", payload.GetProperty("spaceName").GetString());
        Assert.False(payload.TryGetProperty("by", out _));
        Assert.Empty((await GetOk(world.First, Url(world.SpaceId, "/important-dates"))).GetProperty("items").EnumerateArray());
        var range = $"from={Day(Today)}&to={Day(Today.AddDays(90))}";
        Assert.DoesNotContain((await GetOk(world.First, Url(world.SpaceId, "/calendar?" + range))).GetProperty("items").EnumerateArray(), item => item.GetProperty("type").GetString() == "important_date");
        Assert.True(await AuditContains("couple.ended", world.SpaceId));

        await AssertProblem(await world.First.Client.PostAsync(CoupleUrl(world.SpaceId, "/end"), null), HttpStatusCode.Conflict, "space_archived");
        Assert.Single(await CoupleNotifications("couple.ended"));
    }

    [Fact]
    public async Task An_archived_space_is_read_only_for_every_module_but_still_readable_and_exportable()
    {
        var world = await CoupleSpace();
        var entry = await AddEntry(world.First, world.SpaceId);
        var post = await CreatedBody(world.First, Url(world.SpaceId, "/feed/posts"), new { text = "before the end" });
        Assert.Equal(HttpStatusCode.NoContent, (await world.First.Client.PostAsync(CoupleUrl(world.SpaceId, "/end"), null)).StatusCode);

        var writes = new (HttpMethod Method, string Url, object? Body)[]
        {
            (HttpMethod.Post, CoupleUrl(world.SpaceId, "/timeline"), new { title = "x", date = Day(Today), kind = "Moment" }),
            (HttpMethod.Put, CoupleUrl(world.SpaceId, $"/timeline/{IdOf(entry)}"), new { title = "x", date = Day(Today), kind = "Moment" }),
            (HttpMethod.Delete, CoupleUrl(world.SpaceId, $"/timeline/{IdOf(entry)}"), null),
            (HttpMethod.Put, CoupleUrl(world.SpaceId), new { startDate = Day(Today) }),
            (HttpMethod.Post, CoupleUrl(world.SpaceId, "/date-nights"), new { title = "x" }),
            (HttpMethod.Post, CoupleUrl(world.SpaceId, "/notes"), new { body = "x" }),
            (HttpMethod.Post, Url(world.SpaceId, "/feed/posts"), new { text = "after the end" }),
            (HttpMethod.Put, Url(world.SpaceId, $"/feed/posts/{IdOf(post)}"), new { text = "edited" }),
            (HttpMethod.Post, Url(world.SpaceId, "/events"), EventPayload()),
            (HttpMethod.Post, Url(world.SpaceId, "/lists"), new { title = "x", kind = "Checklist" }),
            (HttpMethod.Post, Url(world.SpaceId, "/invites"), new { maxUses = 1, expiresInDays = 1 }),
            (HttpMethod.Put, Url(world.SpaceId, ""), new { name = "Renamed" }),
        };
        foreach (var (method, url, body) in writes)
        {
            await AssertProblem(await Send(world.First.Client, method, url, body), HttpStatusCode.Conflict, "space_archived");
        }

        Assert.Equal(IdOf(entry), IdOf(await GetOk(world.Second, CoupleUrl(world.SpaceId, $"/timeline/{IdOf(entry)}"))));
        Assert.Equal(IdOf(post), IdOf(await GetOk(world.Second, Url(world.SpaceId, $"/feed/posts/{IdOf(post)}"))));
        Assert.Equal(HttpStatusCode.OK, (await world.Second.Client.GetAsync(CoupleUrl(world.SpaceId, "/overview"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await world.Second.Client.GetAsync("/api/accounts/me/export")).StatusCode);
    }

    [Fact]
    public async Task An_archived_space_cannot_be_joined_with_an_old_invite()
    {
        var world = await CoupleSpace();
        var (_, code) = await CreateSpaceInvite(world.First, world.SpaceId, 5);
        await world.Second.Client.PostAsync(Url(world.SpaceId, "/leave"), null);
        var stranger = await NewUser();

        await AssertProblem(await JoinWith(stranger, code), HttpStatusCode.NotFound, "invite_invalid");
        Assert.Equal(1, await WithDb(db => db.SpaceMembers.CountAsync(member => member.SpaceId == world.SpaceId)));
    }

    [Fact]
    public async Task When_a_partner_leaves_the_space_is_archived_for_the_other_who_can_still_read_and_may_then_leave_to_delete_it()
    {
        var world = await CoupleSpace();
        await SetInfo(world.First, world.SpaceId, Day(Today.AddDays(-400)));
        var entry = await AddEntry(world.Second, world.SpaceId);

        Assert.Equal(HttpStatusCode.NoContent, (await world.Second.Client.PostAsync(Url(world.SpaceId, "/leave"), null)).StatusCode);

        var detail = await SpaceOf(world.First, world.SpaceId);
        Assert.NotEqual(JsonValueKind.Null, detail.GetProperty("archivedAt").ValueKind);
        Assert.Equal(1, detail.GetProperty("memberCount").GetInt32());
        Assert.Equal(world.First.Id, (await CoupleNotifications("couple.ended")).Single().UserId);
        Assert.Equal(IdOf(entry), IdOf(await GetOk(world.First, CoupleUrl(world.SpaceId, $"/timeline/{IdOf(entry)}"))));
        Assert.Equal(JsonValueKind.Null, (await GetOk(world.First, CoupleUrl(world.SpaceId))).GetProperty("partner").ValueKind);
        await AssertProblem(await world.First.Client.PostAsJsonAsync(CoupleUrl(world.SpaceId, "/timeline"), new { title = "x", date = Day(Today), kind = "Moment" }), HttpStatusCode.Conflict, "space_archived");
        Assert.Empty((await GetOk(world.First, Url(world.SpaceId, "/important-dates"))).GetProperty("items").EnumerateArray());

        Assert.Equal(HttpStatusCode.NoContent, (await world.First.Client.PostAsync(Url(world.SpaceId, "/leave"), null)).StatusCode);
        Assert.Equal(0, await WithDb(db => db.Spaces.CountAsync(space => space.Id == world.SpaceId)));
    }

    [Fact]
    public async Task The_owner_can_leave_an_ended_space_without_transferring_ownership_first()
    {
        var world = await CoupleSpace();
        await world.Second.Client.PostAsync(CoupleUrl(world.SpaceId, "/end"), null);

        Assert.Equal(HttpStatusCode.NoContent, (await world.First.Client.PostAsync(Url(world.SpaceId, "/leave"), null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await world.Second.Client.PostAsync(Url(world.SpaceId, "/leave"), null)).StatusCode);
        Assert.Equal(0, await WithDb(db => db.Spaces.CountAsync(space => space.Id == world.SpaceId)));
    }

    [Fact]
    public async Task Removing_the_partner_archives_the_space()
    {
        var world = await CoupleSpace();

        var response = await world.First.Client.DeleteAsync(Url(world.SpaceId, $"/members/{world.Second.Id}"));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.NotEqual(JsonValueKind.Null, (await SpaceOf(world.First, world.SpaceId)).GetProperty("archivedAt").ValueKind);
        Assert.Equal(world.First.Id, (await CoupleNotifications("couple.ended")).Single().UserId);
    }

    [Fact]
    public async Task Deleting_the_account_of_a_partner_archives_the_space_and_notifies_the_other()
    {
        var world = await CoupleSpace();
        await SetInfo(world.First, world.SpaceId, Day(Today.AddDays(-400)));
        await AddEntry(world.First, world.SpaceId);

        await DeleteAccount(world.Second);

        var detail = await SpaceOf(world.First, world.SpaceId);
        Assert.NotEqual(JsonValueKind.Null, detail.GetProperty("archivedAt").ValueKind);
        Assert.Equal(1, detail.GetProperty("memberCount").GetInt32());
        Assert.Equal(world.First.Id, (await CoupleNotifications("couple.ended")).Single().UserId);
        Assert.Empty((await GetOk(world.First, Url(world.SpaceId, "/important-dates"))).GetProperty("items").EnumerateArray());
        Assert.Single((await GetOk(world.First, CoupleUrl(world.SpaceId, "/timeline"))).GetProperty("items").EnumerateArray());
        await AssertProblem(await world.First.Client.PostAsJsonAsync(CoupleUrl(world.SpaceId, "/notes"), new { body = "x" }), HttpStatusCode.Conflict, "space_archived");
    }

    [Fact]
    public async Task Leaving_a_non_couple_space_never_archives_it()
    {
        var owner = await NewUser();
        var member = await NewUser();
        var spaceId = await CreateSpace(owner, "Friends");
        await JoinSpace(owner, spaceId, member);

        await member.Client.PostAsync(Url(spaceId, "/leave"), null);

        Assert.Equal(JsonValueKind.Null, (await SpaceOf(owner, spaceId)).GetProperty("archivedAt").ValueKind);
        Assert.Equal(HttpStatusCode.Created, (await owner.Client.PostAsJsonAsync(Url(spaceId, "/feed/posts"), new { text = "still open" })).StatusCode);
    }

    [Fact]
    public async Task The_couple_notification_types_use_the_couple_preference_category()
    {
        var world = await CoupleSpace();
        await world.Second.Client.PutAsJsonAsync("/api/me/notification-preferences", new { categories = new { couple = new { inApp = false } } });

        await SetInfo(world.First, world.SpaceId, Day(Today.AddDays(-5)));
        await AddEntry(world.First, world.SpaceId);
        await world.First.Client.PostAsync(CoupleUrl(world.SpaceId, "/end"), null);

        Assert.Empty(await WithDb(db => db.Notifications.AsNoTracking().Where(row => row.UserId == world.Second.Id && row.Type.StartsWith("couple.")).ToListAsync()));
    }
}
