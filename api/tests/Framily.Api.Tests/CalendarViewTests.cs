using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Framily.Api.Tests;

public sealed class CalendarViewTests : CalendarTestBase
{
    private static Task<HttpResponseMessage> PostEvent(TestUser user, Guid spaceId, string title, DateTimeOffset startsAt) =>
        user.Client.PostAsJsonAsync($"/api/spaces/{spaceId}/events", new { title, startsAt, timeZone = "Europe/Brussels" });

    private static async Task<Guid> CreateEventId(TestUser user, Guid spaceId, string title, DateTimeOffset startsAt)
    {
        var response = await PostEvent(user, spaceId, title, startsAt);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await Body(response)).GetProperty("id").GetGuid();
    }

    [Fact]
    public async Task A_shared_birthday_shows_for_every_member_with_the_age_but_never_the_birth_year()
    {
        var (owner, _, member, _, spaceId) = await CalendarSpace();
        await SetProfile(member, "1987-05-17");

        foreach (var viewer in new[] { owner, member })
        {
            var response = await viewer.Client.GetAsync($"/api/spaces/{spaceId}/calendar?{Range(new DateOnly(2027, 5, 10), new DateOnly(2027, 5, 20))}");
            var text = await response.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.DoesNotContain("1987-05", text);
            Assert.DoesNotContain("19870517", text);
            var item = Assert.Single(OfType(JsonDocument.Parse(text).RootElement.GetProperty("items").EnumerateArray(), "birthday"));
            Assert.Equal("2027-05-17", item.GetProperty("start").GetString());
            Assert.Equal(40, item.GetProperty("turning").GetInt32());
            Assert.Equal(member.Id, item.GetProperty("userId").GetGuid());
            Assert.Equal(spaceId, item.GetProperty("spaceId").GetGuid());
            Assert.True(item.GetProperty("allDay").GetBoolean());
            Assert.Equal(JsonValueKind.Null, item.GetProperty("end").ValueKind);
        }

        Assert.Empty(await CalendarItems(owner, $"/api/spaces/{spaceId}/calendar?{Range(new DateOnly(2027, 6, 1), new DateOnly(2027, 6, 30))}"));
    }

    [Fact]
    public async Task Sharing_is_on_by_default_and_turning_it_off_hides_the_birthday_from_everyone()
    {
        var (owner, _, member, _, spaceId) = await CalendarSpace();
        var profile = await SetProfile(member, "1987-05-17");
        Assert.True(profile.GetProperty("shareBirthday").GetBoolean());
        var url = $"/api/spaces/{spaceId}/calendar?{Range(new DateOnly(2027, 5, 10), new DateOnly(2027, 5, 20))}";
        Assert.Single(await CalendarItems(owner, url));

        Assert.False((await SetProfile(member, "1987-05-17", false)).GetProperty("shareBirthday").GetBoolean());

        Assert.Empty(await CalendarItems(owner, url));
        Assert.Empty(await CalendarItems(member, url));
        Assert.Empty(await CalendarItems(owner, $"/api/me/calendar?{Range(new DateOnly(2027, 5, 10), new DateOnly(2027, 5, 20))}"));
        var me = await member.Client.GetFromJsonAsync<JsonElement>("/api/accounts/me");
        Assert.False(me.GetProperty("shareBirthday").GetBoolean());

        await SetProfile(member, "1987-05-17", true);
        Assert.Single(await CalendarItems(owner, url));
    }

    [Fact]
    public async Task A_profile_update_without_shareBirthday_keeps_the_choice()
    {
        var (_, _, member, _, _) = await CalendarSpace();
        await SetProfile(member, "1987-05-17", false);

        var profile = await SetProfile(member, "1987-05-17");

        Assert.False(profile.GetProperty("shareBirthday").GetBoolean());
    }

    [Fact]
    public async Task A_leap_day_birthday_falls_on_28_February_in_non_leap_years_and_29_in_leap_years()
    {
        var (owner, _, member, _, spaceId) = await CalendarSpace();
        await SetProfile(member, "2000-02-29");

        var plain = Assert.Single(await CalendarItems(owner, $"/api/spaces/{spaceId}/calendar?{Range(new DateOnly(2027, 2, 20), new DateOnly(2027, 3, 5))}"));
        var leap = Assert.Single(await CalendarItems(owner, $"/api/spaces/{spaceId}/calendar?{Range(new DateOnly(2028, 2, 20), new DateOnly(2028, 3, 5))}"));

        Assert.Equal("2027-02-28", plain.GetProperty("start").GetString());
        Assert.Equal(27, plain.GetProperty("turning").GetInt32());
        Assert.Equal("2028-02-29", leap.GetProperty("start").GetString());
        Assert.Equal(28, leap.GetProperty("turning").GetInt32());
    }

    [Fact]
    public async Task A_leap_day_important_date_also_moves_to_28_February()
    {
        var (owner, _, _, _, spaceId) = await CalendarSpace();
        await CreateDate(owner, spaceId, DateBody("Leap day", "2020-02-29"));

        var item = Assert.Single(await CalendarItems(owner, $"/api/spaces/{spaceId}/calendar?{Range(new DateOnly(2027, 2, 20), new DateOnly(2027, 3, 5))}"));

        Assert.Equal("important_date", item.GetProperty("type").GetString());
        Assert.Equal("2027-02-28", item.GetProperty("start").GetString());
        Assert.Equal("Anniversary", item.GetProperty("kind").GetString());
    }

    [Fact]
    public async Task Important_dates_repeat_yearly_or_occur_once_and_never_before_their_first_year()
    {
        var (owner, _, _, _, spaceId) = await CalendarSpace();
        await CreateDate(owner, spaceId, DateBody("Yearly", "2020-05-17"));
        await CreateDate(owner, spaceId, DateBody("Once", "2027-05-18", "Custom", repeatsYearly: false));
        await CreateDate(owner, spaceId, DateBody("Future start", "2030-05-19", "Milestone"));

        var in2027 = await CalendarItems(owner, $"/api/spaces/{spaceId}/calendar?{Range(new DateOnly(2027, 5, 1), new DateOnly(2027, 5, 31))}");
        var in2028 = await CalendarItems(owner, $"/api/spaces/{spaceId}/calendar?{Range(new DateOnly(2028, 5, 1), new DateOnly(2028, 5, 31))}");

        Assert.Equal(["Yearly", "Once"], in2027.Select(item => item.GetProperty("title").GetString()));
        Assert.Equal(["Yearly"], in2028.Select(item => item.GetProperty("title").GetString()));
    }

    [Fact]
    public async Task The_range_is_capped_at_93_days_and_must_be_positive_and_valid()
    {
        var (owner, _, _, _, spaceId) = await CalendarSpace();
        var from = new DateOnly(2027, 1, 1);

        foreach (var url in new[] { $"/api/spaces/{spaceId}/calendar", "/api/me/calendar" })
        {
            Assert.Equal(HttpStatusCode.OK, (await owner.Client.GetAsync($"{url}?{Range(from, from.AddDays(93))}")).StatusCode);
            await AssertProblem(await owner.Client.GetAsync($"{url}?{Range(from, from.AddDays(94))}"), HttpStatusCode.BadRequest, "validation_failed", "to");
            await AssertProblem(await owner.Client.GetAsync($"{url}?{Range(from, from.AddDays(-1))}"), HttpStatusCode.BadRequest, "validation_failed", "to");
            await AssertProblem(await owner.Client.GetAsync($"{url}?from=2027-02-30"), HttpStatusCode.BadRequest, "validation_failed", "from");
            await AssertProblem(await owner.Client.GetAsync($"{url}?from=2027-01-01&to=nope"), HttpStatusCode.BadRequest, "validation_failed", "to");
            Assert.Equal(HttpStatusCode.OK, (await owner.Client.GetAsync(url)).StatusCode);
        }
    }

    [Fact]
    public async Task Events_come_with_my_rsvp_and_respect_exclusions_deletions_and_the_range()
    {
        var (owner, admin, member, other, spaceId) = await CalendarSpace();
        var start = DateTimeOffset.UtcNow.AddDays(3);
        var going = await CreateEventId(owner, spaceId, "Barbecue", start);
        var excluded = await CreateEventId(owner, spaceId, "Hidden from member", start.AddHours(1));
        var deleted = await CreateEventId(owner, spaceId, "Cancelled", start.AddHours(2));
        await CreateEventId(owner, spaceId, "Far away", DateTimeOffset.UtcNow.AddDays(40));
        Assert.Equal(HttpStatusCode.OK, (await member.Client.PutAsJsonAsync($"/api/spaces/{spaceId}/events/{going}/rsvp", new { status = "Going" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await other.Client.PutAsJsonAsync($"/api/spaces/{spaceId}/events/{going}/rsvp", new { status = "Declined" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.DeleteAsync($"/api/spaces/{spaceId}/events/{excluded}/attendees/{member.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.DeleteAsync($"/api/spaces/{spaceId}/events/{deleted}")).StatusCode);
        var url = $"/api/spaces/{spaceId}/calendar?{Range(Today, Today.AddDays(10))}";

        var asMember = OfType(await CalendarItems(member, url), "event");
        var asOther = OfType(await CalendarItems(other, url), "event");
        var asAdmin = OfType(await CalendarItems(admin, url), "event");

        Assert.Equal(["Barbecue"], asMember.Select(item => item.GetProperty("title").GetString()));
        Assert.Equal("Going", asMember[0].GetProperty("myRsvp").GetString());
        Assert.Equal(going, asMember[0].GetProperty("id").GetGuid());
        Assert.Equal("Europe/Brussels", asMember[0].GetProperty("timeZone").GetString());
        Assert.EndsWith("Z", asMember[0].GetProperty("start").GetString());
        Assert.Equal("Declined", asOther.Single(item => item.GetProperty("id").GetGuid() == going).GetProperty("myRsvp").GetString());
        Assert.Equal(2, asOther.Count);
        Assert.Equal(JsonValueKind.Null, asAdmin[0].GetProperty("myRsvp").ValueKind);
    }

    [Fact]
    public async Task Items_are_sorted_by_start_with_all_day_items_first_on_the_same_day()
    {
        var (owner, _, member, _, spaceId) = await CalendarSpace();
        var day = Today.AddDays(2);
        await CreateEventId(owner, spaceId, "Late", new DateTimeOffset(day.ToDateTime(new TimeOnly(20, 0)), TimeSpan.Zero));
        await CreateEventId(owner, spaceId, "Early", new DateTimeOffset(day.ToDateTime(new TimeOnly(8, 0)), TimeSpan.Zero));
        await CreateDate(owner, spaceId, DateBody("All day", $"2000-{day:MM-dd}"));
        await SetProfile(member, $"1990-{day:MM-dd}");

        var items = await CalendarItems(owner, $"/api/spaces/{spaceId}/calendar?{Range(day, day)}");

        Assert.Equal(4, items.Count);
        Assert.Equal(["birthday", "important_date"], items.Take(2).Select(item => item.GetProperty("type").GetString()).Order());
        Assert.Equal(["Early", "Late"], items.Skip(2).Select(item => item.GetProperty("title").GetString()));
    }

    [Fact]
    public async Task The_personal_calendar_spans_all_spaces_of_the_caller_and_never_others()
    {
        var (owner, _, member, _, firstSpace) = await CalendarSpace();
        var secondSpace = await CreateSpace(owner, "Family", "Second space");
        var strangerSpace = await CreateSpace(member, "Friends", "Member only");
        await CreateDate(owner, firstSpace, DateBody("First", "2020-05-17"));
        await CreateDate(owner, secondSpace, DateBody("Second", "2020-05-18"));
        await CreateDate(member, strangerSpace, DateBody("Private", "2020-05-19"));
        var url = $"/api/me/calendar?{Range(new DateOnly(2027, 5, 1), new DateOnly(2027, 5, 31))}";

        var items = await CalendarItems(owner, url);

        Assert.Equal(["First", "Second"], items.Select(item => item.GetProperty("title").GetString()));
        Assert.Equal("Calendar space", items[0].GetProperty("spaceName").GetString());
        Assert.Equal("Second space", items[1].GetProperty("spaceName").GetString());
        Assert.Equal(secondSpace, items[1].GetProperty("spaceId").GetGuid());
        Assert.Equal(["First", "Private"], (await CalendarItems(member, url)).Select(item => item.GetProperty("title").GetString()));
    }

    [Fact]
    public async Task A_birthday_shows_once_per_shared_space_in_the_personal_calendar()
    {
        var (owner, _, member, _, firstSpace) = await CalendarSpace();
        var secondSpace = await CreateSpace(owner, "Family", "Second space");
        await JoinSpace(owner, secondSpace, member);
        await SetProfile(member, "1990-05-17");

        var items = OfType(await CalendarItems(owner, $"/api/me/calendar?{Range(new DateOnly(2027, 5, 10), new DateOnly(2027, 5, 20))}"), "birthday");

        Assert.Equal(new[] { firstSpace, secondSpace }.Order(), items.Select(item => item.GetProperty("spaceId").GetGuid()).Order());
    }

    [Fact]
    public async Task Modules_decide_which_kinds_of_items_a_space_contributes()
    {
        var (owner, _, member, _, spaceId) = await CalendarSpace();
        await CreateEventId(owner, spaceId, "Barbecue", DateTimeOffset.UtcNow.AddDays(3));
        await CreateDate(owner, spaceId, DateBody("Our date", $"2000-{Today.AddDays(3):MM-dd}"));
        var url = $"/api/spaces/{spaceId}/calendar?{Range(Today, Today.AddDays(10))}";
        Assert.Equal(2, (await CalendarItems(member, url)).Count);

        await SetModule(owner, spaceId, "events", false);
        Assert.Equal(["important_date"], (await CalendarItems(member, url)).Select(item => item.GetProperty("type").GetString()));

        await SetModule(owner, spaceId, "calendar", false);
        await AssertProblem(await member.Client.GetAsync(url), HttpStatusCode.NotFound, "module_disabled");
        Assert.Empty(await CalendarItems(member, $"/api/me/calendar?{Range(Today, Today.AddDays(10))}"));
    }

    [Fact]
    public async Task A_removed_member_no_longer_sees_the_space_in_any_calendar()
    {
        var (owner, _, member, _, spaceId) = await CalendarSpace();
        await CreateDate(owner, spaceId, DateBody("Our date", "2020-05-17"));
        var range = Range(new DateOnly(2027, 5, 1), new DateOnly(2027, 5, 31));
        Assert.Single(await CalendarItems(member, $"/api/me/calendar?{range}"));

        await RemoveFromSpace(owner, spaceId, member);

        Assert.Empty(await CalendarItems(member, $"/api/me/calendar?{range}"));
        await AssertProblem(await member.Client.GetAsync($"/api/spaces/{spaceId}/calendar?{range}"), HttpStatusCode.NotFound, "not_found");
    }
}
