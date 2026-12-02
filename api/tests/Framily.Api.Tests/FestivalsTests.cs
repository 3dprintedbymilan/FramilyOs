using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Framily.Api.Modules.Trips;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Tests;

public sealed class FestivalClashUnitTests
{
    private static FestivalAct Act(int startHour, int? endHour, int startMinute = 0) =>
        new()
        {
            Id = Guid.NewGuid(),
            Name = "Act",
            StartsAt = new DateTimeOffset(2030, 7, 1, startHour, startMinute, 0, TimeSpan.Zero),
            EndsAt = endHour is { } hour ? new DateTimeOffset(2030, 7, 1, hour, 0, 0, TimeSpan.Zero) : null,
        };

    [Fact]
    public void Acts_that_share_time_clash_but_acts_that_only_touch_do_not()
    {
        Assert.True(FestivalClashes.Overlap(Act(18, 20), Act(19, 21)));
        Assert.True(FestivalClashes.Overlap(Act(18, 22), Act(19, 20)));
        Assert.False(FestivalClashes.Overlap(Act(18, 19), Act(19, 20)));
        Assert.False(FestivalClashes.Overlap(Act(18, 19), Act(20, 21)));
    }

    [Fact]
    public void An_act_without_an_end_lasts_an_hour()
    {
        Assert.True(FestivalClashes.Overlap(Act(18, null), Act(18, null, 30)));
        Assert.False(FestivalClashes.Overlap(Act(18, null), Act(19, null)));
        Assert.True(FestivalClashes.Overlap(Act(18, null), Act(17, 19)));
    }

    [Fact]
    public void The_clashes_of_an_act_never_include_itself_and_are_ordered_by_start()
    {
        var mine = Act(18, 22);
        var late = Act(21, 23);
        var early = Act(17, 19);
        var elsewhere = Act(23, null);

        Assert.Equal([early.Id, late.Id], FestivalClashes.For(mine, [mine, late, early, elsewhere]));
    }
}

public sealed class FestivalsTests : TripsTestBase
{
    private const string Day1 = "2030-07-01";

    private static string FestivalUrl(Guid spaceId, string suffix = "") => Url(spaceId, "/festivals" + suffix);

    private static string At(int day, int hour, int minute = 0) => $"2030-07-{day:00}T{hour:00}:{minute:00}:00Z";

    private static Task<JsonElement> AddFestival(TestUser user, Guid spaceId, string name = "Pukkelpop", string start = Day1, string end = "2030-07-03", object? extra = null)
    {
        var body = new Dictionary<string, object?> { ["name"] = name, ["startDate"] = start, ["endDate"] = end };
        if (extra is not null)
        {
            foreach (var property in extra.GetType().GetProperties())
            {
                body[char.ToLowerInvariant(property.Name[0]) + property.Name[1..]] = property.GetValue(extra);
            }
        }

        return CreatedBody(user, FestivalUrl(spaceId), body);
    }

    private static Task<JsonElement> AddAct(TestUser user, Guid spaceId, Guid festival, string name, string startsAt, string? endsAt = null, string? stage = "Main") =>
        CreatedBody(user, FestivalUrl(spaceId, $"/{festival}/acts"), new { name, stage, startsAt, endsAt });

    private static Task<HttpResponseMessage> Want(TestUser user, Guid spaceId, Guid festival, Guid act) =>
        user.Client.PutAsync(FestivalUrl(spaceId, $"/{festival}/acts/{act}/want"), null);

    private static async Task<List<JsonElement>> Schedule(TestUser user, Guid spaceId, Guid festival, bool? mine = null)
    {
        var suffix = mine is null ? "" : $"?mine={mine.ToString()!.ToLowerInvariant()}";
        return (await GetOk(user, FestivalUrl(spaceId, $"/{festival}/schedule{suffix}"))).GetProperty("items").EnumerateArray().ToList();
    }

    private static List<Guid> Clashes(JsonElement act) => act.GetProperty("clashes").EnumerateArray().Select(item => item.GetGuid()).ToList();

    [Fact]
    public async Task Creating_a_festival_returns_the_documented_shape()
    {
        var world = await GroupSpace();
        var trip = IdOf(await CreateTrip(world.Member, world.SpaceId, "Dour trip"));
        var festival = await AddFestival(world.Member, world.SpaceId, "  Dour ", extra: new { Location = "Dour", Url = "https://dour.example/", Notes = "Bring boots", TripId = trip });

        Assert.Equal("Dour", festival.GetProperty("name").GetString());
        Assert.Equal("Dour", festival.GetProperty("location").GetString());
        Assert.Equal(Day1, festival.GetProperty("startDate").GetString());
        Assert.Equal("2030-07-03", festival.GetProperty("endDate").GetString());
        Assert.Equal("https://dour.example/", festival.GetProperty("url").GetString());
        Assert.Equal("Bring boots", festival.GetProperty("notes").GetString());
        Assert.Equal(trip, festival.GetProperty("tripId").GetGuid());
        Assert.Equal(0, festival.GetProperty("acts").GetInt32());
        Assert.Equal(0, festival.GetProperty("myActs").GetInt32());
        Assert.Equal(world.Member.Id, festival.GetProperty("createdBy").GetProperty("userId").GetGuid());
        Assert.True(festival.GetProperty("canManage").GetBoolean());
        Assert.True(await AuditContains("festival.created", world.SpaceId));
    }

    [Fact]
    public async Task Invalid_festivals_are_rejected_with_field_errors()
    {
        var world = await GroupSpace();
        async Task Bad(object body, string field) =>
            await AssertProblem(await world.Member.Client.PostAsJsonAsync(FestivalUrl(world.SpaceId), body), HttpStatusCode.BadRequest, "validation_failed", field);

        await Bad(new { name = "", startDate = Day1, endDate = Day1 }, "name");
        await Bad(new { name = new string('x', 101), startDate = Day1, endDate = Day1 }, "name");
        await Bad(new { name = "ok", endDate = Day1 }, "startDate");
        await Bad(new { name = "ok", startDate = Day1 }, "endDate");
        await Bad(new { name = "ok", startDate = "2030-02-30", endDate = Day1 }, "startDate");
        await Bad(new { name = "ok", startDate = Day1, endDate = "2030-06-30" }, "endDate");
        await Bad(new { name = "ok", startDate = Day1, endDate = "2030-07-15" }, "endDate");
        await Bad(new { name = "ok", startDate = Day1, endDate = Day1, url = "http://insecure.example/" }, "url");
        await Bad(new { name = "ok", startDate = Day1, endDate = Day1, tripId = Guid.NewGuid() }, "tripId");
        Assert.Equal(HttpStatusCode.Created, (await world.Member.Client.PostAsJsonAsync(FestivalUrl(world.SpaceId), new { name = "ok", startDate = Day1, endDate = "2030-07-14" })).StatusCode);
    }

    [Fact]
    public async Task Listing_pages_and_filters_by_upcoming_and_past()
    {
        var world = await GroupSpace();
        var past = await AddFestival(world.Member, world.SpaceId, "Past", DaysFromToday(-20), DaysFromToday(-18));
        var soon = await AddFestival(world.Member, world.SpaceId, "Soon", DaysFromToday(10), DaysFromToday(12));
        var later = await AddFestival(world.Member, world.SpaceId, "Later", DaysFromToday(60), DaysFromToday(61));

        async Task<List<Guid>> Ids(string query) =>
            (await GetOk(world.Other, FestivalUrl(world.SpaceId, query))).GetProperty("items").EnumerateArray().Select(IdOf).ToList();

        Assert.Equal([IdOf(later), IdOf(soon), IdOf(past)], await Ids(""));
        Assert.Equal([IdOf(soon), IdOf(later)], await Ids("?when=upcoming"));
        Assert.Equal([IdOf(past)], await Ids("?when=past"));
        var page = await GetOk(world.Other, FestivalUrl(world.SpaceId, "?when=upcoming&limit=1"));
        var next = await GetOk(world.Other, FestivalUrl(world.SpaceId, $"?when=upcoming&limit=1&cursor={Uri.EscapeDataString(page.GetProperty("nextCursor").GetString()!)}"));
        Assert.Equal(IdOf(soon), IdOf(page.GetProperty("items")[0]));
        Assert.Equal(IdOf(later), IdOf(next.GetProperty("items")[0]));
        Assert.Equal(JsonValueKind.Null, next.GetProperty("nextCursor").ValueKind);
        await AssertProblem(await world.Other.Client.GetAsync(FestivalUrl(world.SpaceId, "?when=never")), HttpStatusCode.BadRequest, "validation_failed", "when");
    }

    [Fact]
    public async Task Creators_and_admins_manage_festivals_and_acts_while_other_members_add_acts_and_want_them()
    {
        var world = await GroupSpace();
        var festival = IdOf(await AddFestival(world.Member, world.SpaceId));
        var url = FestivalUrl(world.SpaceId, $"/{festival}");

        await AssertProblem(await world.Other.Client.PutAsJsonAsync(url, new { name = "Hijack", startDate = Day1, endDate = Day1 }), HttpStatusCode.Forbidden, "forbidden");
        await AssertProblem(await world.Other.Client.DeleteAsync(url), HttpStatusCode.Forbidden, "forbidden");
        var edited = await world.Admin.Client.PutAsJsonAsync(url, new { name = "Renamed", startDate = Day1, endDate = "2030-07-02" });
        Assert.Equal("Renamed", (await Body(edited)).GetProperty("name").GetString());

        var act = IdOf(await AddAct(world.Other, world.SpaceId, festival, "Opener", At(1, 15)));
        var other = IdOf(await AddAct(world.Member, world.SpaceId, festival, "Headliner", At(1, 21)));
        var actUrl = $"{url}/acts/{act}";

        var otherActUrl = $"{url}/acts/{other}";
        await AssertProblem(await world.Other.Client.PutAsJsonAsync(otherActUrl, new { name = "Hijack", startsAt = At(1, 21) }), HttpStatusCode.Forbidden, "forbidden");
        await AssertProblem(await world.Other.Client.DeleteAsync(otherActUrl), HttpStatusCode.Forbidden, "forbidden");
        var byAdmin = await world.Admin.Client.PutAsJsonAsync($"{url}/acts/{other}", new { name = "Edited by admin", startsAt = At(1, 21) });
        Assert.Equal("Edited by admin", (await Body(byAdmin)).GetProperty("name").GetString());
        var byCreator = await world.Other.Client.PutAsJsonAsync(actUrl, new { name = "Opener 2", stage = "Side", startsAt = At(1, 16), endsAt = At(1, 17) });
        Assert.Equal("Side", (await Body(byCreator)).GetProperty("stage").GetString());

        Assert.Equal(HttpStatusCode.NoContent, (await world.Other.Client.DeleteAsync(actUrl)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await world.Member.Client.DeleteAsync(otherActUrl)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await world.Admin.Client.DeleteAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await world.Member.Client.GetAsync(url)).StatusCode);
        Assert.True(await AuditContains("festival.act_created", world.SpaceId));
        Assert.True(await AuditContains("festival.act_updated", world.SpaceId));
        Assert.True(await AuditContains("festival.act_deleted", world.SpaceId));
        Assert.True(await AuditContains("festival.updated", world.SpaceId));
        Assert.True(await AuditContains("festival.deleted", world.SpaceId));
    }

    [Fact]
    public async Task Invalid_acts_are_rejected_with_field_errors()
    {
        var world = await GroupSpace();
        var festival = IdOf(await AddFestival(world.Member, world.SpaceId));
        var url = FestivalUrl(world.SpaceId, $"/{festival}/acts");
        async Task Bad(object body, string field) =>
            await AssertProblem(await world.Member.Client.PostAsJsonAsync(url, body), HttpStatusCode.BadRequest, "validation_failed", field);

        await Bad(new { name = "", startsAt = At(1, 12) }, "name");
        await Bad(new { name = new string('x', 101), startsAt = At(1, 12) }, "name");
        await Bad(new { name = "ok" }, "startsAt");
        await Bad(new { name = "ok", startsAt = "2030-06-29T12:00:00Z" }, "startsAt");
        await Bad(new { name = "ok", startsAt = "2030-07-06T12:00:00Z" }, "startsAt");
        await Bad(new { name = "ok", startsAt = At(1, 12), endsAt = At(1, 11) }, "endsAt");
        await Bad(new { name = "ok", startsAt = At(1, 12), endsAt = "2030-07-02T13:00:00Z" }, "endsAt");
        await Bad(new { name = "ok", startsAt = At(1, 12), stage = new string('x', 101) }, "stage");
        Assert.Equal(HttpStatusCode.Created, (await world.Member.Client.PostAsJsonAsync(url, new { name = "ok", startsAt = "2030-06-30T23:00:00Z", endsAt = "2030-07-01T23:00:00Z" })).StatusCode);
    }

    [Fact]
    public async Task Acts_show_the_documented_shape_and_wants_are_idempotent()
    {
        var world = await GroupSpace();
        var festival = IdOf(await AddFestival(world.Member, world.SpaceId));
        var act = await AddAct(world.Member, world.SpaceId, festival, "  Opener ", At(1, 15), At(1, 16), "Main");

        Assert.Equal("Opener", act.GetProperty("name").GetString());
        Assert.Equal(festival, act.GetProperty("festivalId").GetGuid());
        Assert.Equal("Main", act.GetProperty("stage").GetString());
        Assert.Equal(DateTimeOffset.Parse(At(1, 15)), act.GetProperty("startsAt").GetDateTimeOffset());
        Assert.Equal(0, act.GetProperty("wantCount").GetInt32());
        Assert.False(act.GetProperty("wantedByMe").GetBoolean());
        Assert.Empty(Clashes(act));

        var id = IdOf(act);
        Assert.Equal(HttpStatusCode.OK, (await Want(world.Other, world.SpaceId, festival, id)).StatusCode);
        var again = await Body(await Want(world.Other, world.SpaceId, festival, id));
        Assert.Equal(1, again.GetProperty("wantCount").GetInt32());
        Assert.True(again.GetProperty("wantedByMe").GetBoolean());
        Assert.Equal(1, await WithDb(db => db.FestivalActWants.CountAsync()));

        var seenByMember = (await Schedule(world.Member, world.SpaceId, festival)).Single();
        Assert.Equal(1, seenByMember.GetProperty("wantCount").GetInt32());
        Assert.False(seenByMember.GetProperty("wantedByMe").GetBoolean());

        var removed = await Body(await world.Other.Client.DeleteAsync(FestivalUrl(world.SpaceId, $"/{festival}/acts/{id}/want")));
        Assert.Equal(0, removed.GetProperty("wantCount").GetInt32());
        Assert.Equal(HttpStatusCode.OK, (await world.Other.Client.DeleteAsync(FestivalUrl(world.SpaceId, $"/{festival}/acts/{id}/want"))).StatusCode);
    }

    [Fact]
    public async Task The_schedule_is_ordered_flags_clashes_for_wanted_acts_and_filters_on_mine()
    {
        var world = await GroupSpace();
        var festival = IdOf(await AddFestival(world.Member, world.SpaceId));
        var late = IdOf(await AddAct(world.Member, world.SpaceId, festival, "Late", At(1, 22), At(1, 23)));
        var first = IdOf(await AddAct(world.Member, world.SpaceId, festival, "First", At(1, 18), At(1, 20)));
        var second = IdOf(await AddAct(world.Member, world.SpaceId, festival, "Second", At(1, 19), At(1, 21)));
        var touching = IdOf(await AddAct(world.Member, world.SpaceId, festival, "Touching", At(1, 20), At(1, 21), "Side"));

        Assert.Equal([first, second, touching, late], (await Schedule(world.Other, world.SpaceId, festival)).Select(IdOf).ToList());
        Assert.All(await Schedule(world.Other, world.SpaceId, festival), act => Assert.Empty(Clashes(act)));

        await Want(world.Other, world.SpaceId, festival, first);
        await Want(world.Other, world.SpaceId, festival, second);
        await Want(world.Other, world.SpaceId, festival, late);

        var all = await Schedule(world.Other, world.SpaceId, festival);
        Assert.Equal([second], Clashes(all.Single(act => IdOf(act) == first)));
        Assert.Equal([first], Clashes(all.Single(act => IdOf(act) == second)));
        Assert.Equal([second], Clashes(all.Single(act => IdOf(act) == touching)));
        Assert.Empty(Clashes(all.Single(act => IdOf(act) == late)));

        var mine = await Schedule(world.Other, world.SpaceId, festival, mine: true);
        Assert.Equal([first, second, late], mine.Select(IdOf).ToList());
        Assert.Empty(await Schedule(world.Member, world.SpaceId, festival, mine: true));
        Assert.Equal(4, (await Schedule(world.Other, world.SpaceId, festival, mine: false)).Count);
        Assert.Equal(3, (await GetOk(world.Other, FestivalUrl(world.SpaceId, $"/{festival}"))).GetProperty("myActs").GetInt32());
    }

    [Fact]
    public async Task The_group_view_lists_only_acts_somebody_wants_with_their_members()
    {
        var world = await GroupSpace();
        var festival = IdOf(await AddFestival(world.Member, world.SpaceId));
        var liked = IdOf(await AddAct(world.Member, world.SpaceId, festival, "Liked", At(1, 18), At(1, 19)));
        var ignored = IdOf(await AddAct(world.Member, world.SpaceId, festival, "Ignored", At(1, 20)));
        var popular = IdOf(await AddAct(world.Member, world.SpaceId, festival, "Popular", At(1, 21)));
        await Want(world.Other, world.SpaceId, festival, liked);
        await Want(world.Other, world.SpaceId, festival, popular);
        await Want(world.Admin, world.SpaceId, festival, popular);

        var group = (await GetOk(world.Member, FestivalUrl(world.SpaceId, $"/{festival}/group"))).GetProperty("items").EnumerateArray().ToList();

        Assert.Equal([liked, popular], group.Select(item => IdOf(item.GetProperty("act"))).ToList());
        Assert.DoesNotContain(group, item => IdOf(item.GetProperty("act")) == ignored);
        Assert.Equal("Liked", group[0].GetProperty("act").GetProperty("name").GetString());
        Assert.Equal(2, group[1].GetProperty("act").GetProperty("wantCount").GetInt32());
        Assert.Equal([world.Other.Id], group[0].GetProperty("members").EnumerateArray().Select(member => member.GetProperty("userId").GetGuid()).ToList());
        Assert.Equal(2, group[1].GetProperty("members").GetArrayLength());
    }

    [Fact]
    public async Task Festivals_and_acts_of_other_festivals_and_spaces_are_not_reachable()
    {
        var world = await GroupSpace();
        var festival = IdOf(await AddFestival(world.Member, world.SpaceId));
        var sibling = IdOf(await AddFestival(world.Member, world.SpaceId, "Sibling"));
        var act = IdOf(await AddAct(world.Member, world.SpaceId, festival, "Opener", At(1, 15)));
        var stranger = await NewUser();

        Assert.Equal(HttpStatusCode.NotFound, (await stranger.Client.GetAsync(FestivalUrl(world.SpaceId, $"/{festival}"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await world.Member.Client.PutAsync(FestivalUrl(world.SpaceId, $"/{sibling}/acts/{act}/want"), null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await world.Member.Client.DeleteAsync(FestivalUrl(world.SpaceId, $"/{sibling}/acts/{act}"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await world.Member.Client.GetAsync(FestivalUrl(world.SpaceId, $"/{Guid.NewGuid()}/group"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await world.Member.Client.GetAsync(FestivalUrl(world.SpaceId, $"/{Guid.NewGuid()}/schedule"))).StatusCode);
    }

    [Fact]
    public async Task A_space_can_hold_at_most_20_festivals()
    {
        var world = await GroupSpace();
        await WithDb(async db =>
        {
            for (var index = 0; index < FestivalRules.MaxPerSpace; index++)
            {
                db.Festivals.Add(new Festival
                {
                    Id = Guid.NewGuid(),
                    SpaceId = world.SpaceId,
                    CreatedById = world.Member.Id,
                    Name = $"Seed {index}",
                    StartDate = new DateOnly(2030, 7, 1),
                    EndDate = new DateOnly(2030, 7, 2),
                    CreatedAt = DateTimeOffset.UtcNow,
                    UpdatedAt = DateTimeOffset.UtcNow,
                });
            }

            return await db.SaveChangesAsync();
        });

        await AssertProblem(
            await world.Member.Client.PostAsJsonAsync(FestivalUrl(world.SpaceId), new { name = "One too many", startDate = Day1, endDate = Day1 }),
            HttpStatusCode.Conflict,
            "limit_reached");
    }

    [Fact]
    public async Task A_festival_can_hold_at_most_400_acts()
    {
        var world = await GroupSpace();
        var festival = IdOf(await AddFestival(world.Member, world.SpaceId));
        await WithDb(async db =>
        {
            for (var index = 0; index < FestivalRules.MaxActsPerFestival; index++)
            {
                db.FestivalActs.Add(new FestivalAct
                {
                    Id = Guid.NewGuid(),
                    FestivalId = festival,
                    CreatedById = world.Member.Id,
                    Name = $"Seed {index}",
                    StartsAt = new DateTimeOffset(2030, 7, 1, 12, 0, 0, TimeSpan.Zero),
                    CreatedAt = DateTimeOffset.UtcNow,
                });
            }

            return await db.SaveChangesAsync();
        });

        await AssertProblem(
            await world.Member.Client.PostAsJsonAsync(FestivalUrl(world.SpaceId, $"/{festival}/acts"), new { name = "One too many", startsAt = At(1, 12) }),
            HttpStatusCode.Conflict,
            "limit_reached");
    }

    [Fact]
    public async Task Removing_a_member_or_deleting_an_account_removes_their_wants_and_the_export_lists_their_festivals()
    {
        var world = await GroupSpace();
        var festival = IdOf(await AddFestival(world.Other, world.SpaceId, "Mine"));
        var act = IdOf(await AddAct(world.Other, world.SpaceId, festival, "Opener", At(1, 15)));
        await Want(world.Other, world.SpaceId, festival, act);
        await Want(world.Member, world.SpaceId, festival, act);

        var export = (await GetOk(world.Other, "/api/accounts/me/export")).GetProperty("modules").GetProperty("Trips");
        Assert.Equal(1, export.GetProperty("festivals").GetArrayLength());
        Assert.Equal(1, export.GetProperty("festivalActs").GetArrayLength());
        Assert.Equal(1, export.GetProperty("festivalActWants").GetArrayLength());

        await RemoveFromSpace(world.Owner, world.SpaceId, world.Member);
        var schedule = (await Schedule(world.Other, world.SpaceId, festival)).Single();
        Assert.Equal(1, schedule.GetProperty("wantCount").GetInt32());

        await DeleteAccount(world.Other);
        var left = (await Schedule(world.Admin, world.SpaceId, festival)).Single();
        Assert.Equal(0, left.GetProperty("wantCount").GetInt32());
        Assert.True((await GetOk(world.Admin, FestivalUrl(world.SpaceId, $"/{festival}"))).GetProperty("createdBy").GetProperty("isFormerMember").GetBoolean());
    }
}
