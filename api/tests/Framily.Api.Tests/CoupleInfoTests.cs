using System.Net;
using System.Net.Http.Json;
using Framily.Api.Modules.Couple;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Tests;

public sealed class CoupleMilestoneRulesTests
{
    [Fact]
    public void Day_marks_and_yearly_anniversaries_are_computed_from_the_start_date()
    {
        var start = new DateOnly(2020, 1, 10);
        var all = CoupleMilestones.All(start, new DateOnly(2020, 1, 10));

        Assert.Equal(new DateOnly(2020, 4, 19), all.Single(item => item.Key == "days-100").Date);
        Assert.Equal(new DateOnly(2022, 10, 6), all.Single(item => item.Key == "days-1000").Date);
        Assert.Equal(new DateOnly(2021, 1, 10), all.Single(item => item.Key == "years-1").Date);
        Assert.Equal("1 year", all.Single(item => item.Key == "years-1").Label);
        Assert.Equal("2 years", all.Single(item => item.Key == "years-2").Label);
        Assert.Equal("100 days", all.Single(item => item.Key == "days-100").Label);
    }

    [Fact]
    public void A_day_mark_that_lands_on_a_yearly_anniversary_is_listed_once_as_the_anniversary()
    {
        var start = new DateOnly(2021, 3, 1);
        var all = CoupleMilestones.All(start, start);

        Assert.DoesNotContain(all, item => item.Key == "days-365");
        Assert.Equal(new DateOnly(2022, 3, 1), all.Single(item => item.Key == "years-1").Date);
        Assert.Equal(all.Count, all.Select(item => item.Date).Distinct().Count());
    }

    [Fact]
    public void A_leap_day_start_anniversary_falls_on_the_28th_in_common_years()
    {
        var all = CoupleMilestones.All(new DateOnly(2020, 2, 29), new DateOnly(2020, 3, 1));

        Assert.Equal(new DateOnly(2021, 2, 28), all.Single(item => item.Key == "years-1").Date);
        Assert.Equal(new DateOnly(2024, 2, 29), all.Single(item => item.Key == "years-4").Date);
    }

    [Fact]
    public void Shown_lists_every_reached_milestone_and_the_next_three_upcoming_ones()
    {
        var start = new DateOnly(2020, 1, 10);
        var today = start.AddDays(250);
        var shown = CoupleMilestones.Shown(start, today);

        Assert.Equal(["days-100", "days-200"], shown.Where(item => item.Reached).Select(item => item.Key));
        var upcoming = shown.Where(item => !item.Reached).ToList();
        Assert.Equal(3, upcoming.Count);
        Assert.Equal(["days-365", "years-1", "days-500"], upcoming.Select(item => item.Key));
        Assert.Equal(upcoming[0].Date.DayNumber - today.DayNumber, upcoming[0].DaysUntil);
        Assert.Equal(100, shown[0].DaysFromStart);
        Assert.Null(shown[0].DaysUntil);
    }

    [Fact]
    public void A_milestone_today_counts_as_reached_with_zero_days_until()
    {
        var start = new DateOnly(2020, 1, 10);
        var shown = CoupleMilestones.Shown(start, start.AddDays(100));

        var today = shown.Single(item => item.Key == "days-100");
        Assert.True(today.Reached);
        Assert.Equal(0, today.DaysUntil);
    }

    [Fact]
    public void The_next_anniversary_counts_years_and_days_and_includes_today()
    {
        var start = new DateOnly(2020, 6, 15);

        var before = CoupleMilestones.NextAnniversary(start, new DateOnly(2023, 6, 10))!;
        Assert.Equal(new DateOnly(2023, 6, 15), before.Date);
        Assert.Equal(3, before.Years);
        Assert.Equal(5, before.DaysUntil);

        var onTheDay = CoupleMilestones.NextAnniversary(start, new DateOnly(2023, 6, 15))!;
        Assert.Equal(0, onTheDay.DaysUntil);

        var fresh = CoupleMilestones.NextAnniversary(start, start)!;
        Assert.Equal(1, fresh.Years);
        Assert.Equal(365, fresh.DaysUntil);
    }

    [Fact]
    public void Days_together_is_null_without_a_start_date_and_never_negative()
    {
        Assert.Null(CoupleMilestones.DaysTogether(null, new DateOnly(2024, 1, 1)));
        Assert.Equal(366, CoupleMilestones.DaysTogether(new DateOnly(2023, 1, 1), new DateOnly(2024, 1, 2)));
        Assert.Equal(0, CoupleMilestones.DaysTogether(new DateOnly(2025, 1, 1), new DateOnly(2024, 1, 1)));
    }
}

public sealed class CoupleInfoTests : CoupleTestBase
{
    [Fact]
    public async Task A_fresh_couple_space_has_empty_relationship_info_and_names_the_partner()
    {
        var world = await CoupleSpace();

        var info = await GetOk(world.First, CoupleUrl(world.SpaceId));

        Assert.Equal(world.SpaceId, info.GetProperty("spaceId").GetGuid());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, info.GetProperty("startDate").ValueKind);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, info.GetProperty("nickname").ValueKind);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, info.GetProperty("daysTogether").ValueKind);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, info.GetProperty("nextAnniversary").ValueKind);
        Assert.Empty(info.GetProperty("milestones").EnumerateArray());
        Assert.Equal(world.Second.Id, info.GetProperty("partner").GetProperty("userId").GetGuid());
        Assert.Equal(world.First.Id, (await GetOk(world.Second, CoupleUrl(world.SpaceId))).GetProperty("partner").GetProperty("userId").GetGuid());
    }

    [Fact]
    public async Task Either_partner_sets_the_start_date_and_nickname_and_the_counters_follow()
    {
        var world = await CoupleSpace();
        var start = Today.AddDays(-250);

        var info = await SetInfo(world.Second, world.SpaceId, Day(start), "Team Us");

        Assert.Equal(Day(start), info.GetProperty("startDate").GetString());
        Assert.Equal("Team Us", info.GetProperty("nickname").GetString());
        Assert.Equal(250, info.GetProperty("daysTogether").GetInt32());
        var milestones = info.GetProperty("milestones").EnumerateArray().ToList();
        Assert.Equal(["days-100", "days-200"], milestones.Where(item => item.GetProperty("reached").GetBoolean()).Select(item => item.GetProperty("key").GetString()));
        Assert.Equal(3, milestones.Count(item => !item.GetProperty("reached").GetBoolean()));
        var next = info.GetProperty("nextAnniversary");
        Assert.Equal(1, next.GetProperty("years").GetInt32());
        Assert.True(next.GetProperty("daysUntil").GetInt32() > 0);
        Assert.Equal("Team Us", (await GetOk(world.First, CoupleUrl(world.SpaceId))).GetProperty("nickname").GetString());
    }

    [Fact]
    public async Task Updating_the_info_notifies_only_the_partner_and_only_when_something_changed()
    {
        var world = await CoupleSpace();
        await Rename(world.First, "Sam Sample");

        await SetInfo(world.First, world.SpaceId, Day(Today.AddDays(-10)), "Us");
        var rows = await CoupleNotifications("couple.info_updated");
        var row = Assert.Single(rows);
        Assert.Equal(world.Second.Id, row.UserId);
        Assert.Equal(world.SpaceId, row.SpaceId);
        Assert.Equal("Sam Sample", PayloadOf(row).GetProperty("by").GetString());
        Assert.Equal(world.SpaceId, PayloadOf(row).GetProperty("spaceId").GetGuid());

        await SetInfo(world.First, world.SpaceId, Day(Today.AddDays(-10)), "Us");
        Assert.Single(await CoupleNotifications("couple.info_updated"));
        Assert.True(await AuditContains("couple.updated", world.SpaceId));
    }

    [Theory]
    [InlineData("2999-01-01", null, "startDate")]
    [InlineData("1899-12-31", null, "startDate")]
    [InlineData("2020-02-30", null, "startDate")]
    [InlineData("17-05-2020", null, "startDate")]
    [InlineData(null, "0123456789012345678901234567890123456789X", "nickname")]
    public async Task Invalid_info_is_rejected_with_the_field_named(string? startDate, string? nickname, string field)
    {
        var world = await CoupleSpace();

        var response = await world.First.Client.PutAsJsonAsync(CoupleUrl(world.SpaceId), new { startDate, nickname });

        await AssertProblem(response, HttpStatusCode.BadRequest, "validation_failed", field);
    }

    [Fact]
    public async Task The_start_date_creates_one_yearly_anniversary_in_the_calendar_and_follows_changes_and_clearing()
    {
        var world = await CoupleSpace();
        var start = Today.AddDays(-400);
        await SetInfo(world.First, world.SpaceId, Day(start));

        var dates = (await GetOk(world.Second, Url(world.SpaceId, "/important-dates"))).GetProperty("items").EnumerateArray().ToList();
        var anniversary = Assert.Single(dates);
        Assert.Equal("Anniversary", anniversary.GetProperty("title").GetString());
        Assert.Equal("Anniversary", anniversary.GetProperty("kind").GetString());
        Assert.True(anniversary.GetProperty("repeatsYearly").GetBoolean());
        Assert.Equal(7, anniversary.GetProperty("remindDaysBefore").GetInt32());
        Assert.Equal(Day(start), anniversary.GetProperty("date").GetString());

        var moved = Today.AddYears(-1).AddDays(20);
        await SetInfo(world.Second, world.SpaceId, Day(moved), "Us");
        var after = (await GetOk(world.First, Url(world.SpaceId, "/important-dates"))).GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(anniversary.GetProperty("id").GetGuid(), Assert.Single(after).GetProperty("id").GetGuid());
        Assert.Equal(Day(moved), after[0].GetProperty("date").GetString());

        var range = $"from={Day(Today)}&to={Day(Today.AddDays(90))}";
        var feedItems = (await GetOk(world.First, Url(world.SpaceId, "/calendar?" + range))).GetProperty("items").EnumerateArray();
        Assert.Contains(feedItems, item => item.GetProperty("type").GetString() == "important_date" && item.GetProperty("kind").GetString() == "Anniversary");

        await SetInfo(world.First, world.SpaceId, null, "Us");
        Assert.Empty((await GetOk(world.First, Url(world.SpaceId, "/important-dates"))).GetProperty("items").EnumerateArray());

        await SetInfo(world.First, world.SpaceId, Day(start), "Us");
        Assert.Single((await GetOk(world.First, Url(world.SpaceId, "/important-dates"))).GetProperty("items").EnumerateArray());
        Assert.Equal(1, await WithDb(db => db.ImportantDates.CountAsync(item => item.SpaceId == world.SpaceId && item.DeletedAt == null)));
    }

    [Fact]
    public async Task Milestone_reminders_go_to_both_partners_seven_and_one_days_before_and_on_the_day_exactly_once()
    {
        var world = await CoupleSpace("Our space");
        var start = Today.AddDays(-93);
        await SetInfo(world.First, world.SpaceId, Day(start));
        var milestoneDay = start.AddDays(100);

        Assert.Equal(2, await RunMilestoneReminders(Today));
        Assert.Equal(0, await RunMilestoneReminders(Today));

        var rows = await CoupleNotifications("couple.milestone_upcoming");
        Assert.Equal(new[] { world.First.Id, world.Second.Id }.Order(), rows.Select(row => row.UserId).Order());
        var payload = PayloadOf(rows[0]);
        Assert.Equal(world.SpaceId, payload.GetProperty("spaceId").GetGuid());
        Assert.Equal("Our space", payload.GetProperty("spaceName").GetString());
        Assert.Equal("100 days", payload.GetProperty("label").GetString());
        Assert.Equal(7, payload.GetProperty("daysBefore").GetInt32());
        Assert.Equal(Day(milestoneDay), payload.GetProperty("date").GetString());

        Assert.Equal(2, await RunMilestoneReminders(milestoneDay.AddDays(-1)));
        Assert.Equal(2, await RunMilestoneReminders(milestoneDay));
        Assert.Equal(0, await RunMilestoneReminders(milestoneDay.AddDays(-3)));
        Assert.Equal(6, (await CoupleNotifications("couple.milestone_upcoming")).Count);
    }

    [Fact]
    public async Task Milestone_reminders_skip_archived_spaces_disabled_modules_and_spaces_without_a_start_date()
    {
        var world = await CoupleSpace();
        var other = await CoupleSpace();
        var third = await CoupleSpace();
        var start = Today.AddDays(-93);
        await SetInfo(world.First, world.SpaceId, Day(start));
        await SetInfo(other.First, other.SpaceId, Day(start));
        await SetModule(other.First, other.SpaceId, "couple", false);
        await SetInfo(third.First, third.SpaceId, Day(start));
        Assert.Equal(HttpStatusCode.NoContent, (await third.First.Client.PostAsync(CoupleUrl(third.SpaceId, "/end"), null)).StatusCode);
        var fourth = await CoupleSpace();

        Assert.Equal(2, await RunMilestoneReminders(Today));

        Assert.All(await CoupleNotifications("couple.milestone_upcoming"), row => Assert.Equal(world.SpaceId, row.SpaceId));
        Assert.Empty(await CoupleNotifications("couple.milestone_upcoming", fourth.First.Id));
    }

    [Fact]
    public async Task Notification_preferences_know_the_couple_category_and_can_silence_it()
    {
        var world = await CoupleSpace();
        var prefs = await GetOk(world.Second, "/api/me/notification-preferences");
        var couple = prefs.GetProperty("categories").GetProperty("couple");
        Assert.True(couple.GetProperty("inApp").GetBoolean());
        Assert.False(couple.GetProperty("email").GetBoolean());

        var off = await world.Second.Client.PutAsJsonAsync("/api/me/notification-preferences", new { categories = new { couple = new { inApp = false, email = false, push = false } } });
        Assert.Equal(HttpStatusCode.OK, off.StatusCode);
        await SetInfo(world.First, world.SpaceId, Day(Today.AddDays(-10)));

        Assert.Empty(await CoupleNotifications("couple.info_updated", world.Second.Id));
    }
}
