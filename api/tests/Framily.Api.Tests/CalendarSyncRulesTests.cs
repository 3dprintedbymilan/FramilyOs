using System.Net;
using System.Net.Http.Json;
using Framily.Api.Modules.Calendar.Sync;
using Framily.Api.Modules.Events;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Tests;

public sealed class CalendarSyncRulesTests : CalendarSyncTestBase
{
    private static DateTimeOffset Start => DateTimeOffset.UtcNow.AddDays(5);

    private async Task<(TestUser Owner, TestUser Admin, TestUser Member, TestUser Other, Guid SpaceId, Guid EventId, DateTimeOffset Start)> PlannedEvent(string title = "Barbecue")
    {
        var (owner, admin, member, other, spaceId) = await CalendarSpace();
        var start = Start;
        var eventId = await CreateEventId(owner, spaceId, EventBody(title, start, location: "Garden"));
        return (owner, admin, member, other, spaceId, eventId, start);
    }

    private static async Task Going(TestUser user, Guid spaceId, Guid eventId, string status = "Going")
    {
        Assert.Equal(HttpStatusCode.OK, (await Rsvp(user, spaceId, eventId, status)).StatusCode);
    }

    private static Dictionary<string, object?> Edited(string title, DateTimeOffset start, string? location = "Garden") =>
        EventBody(title, start, location: location);

    [Fact]
    public async Task Going_events_are_pushed_with_a_link_back_and_nothing_is_pushed_twice()
    {
        var (owner, _, _, _, spaceId, eventId, start) = await PlannedEvent();
        await Going(owner, spaceId, eventId);
        await Connect(owner);

        await Sync();

        var external = OnlyExternal(Google);
        Assert.Equal("Barbecue", external.Item.Title);
        Assert.Equal("Garden", external.Item.Location);
        Assert.False(external.Item.Tentative);
        Assert.False(external.Item.Free);
        Assert.False(external.Item.AllDay);
        Assert.True(Math.Abs((external.Item.Start - start).TotalSeconds) < 1);
        Assert.Contains($"/spaces/{spaceId}/events/{eventId}", external.Item.Description);
        Assert.Contains("Bring food", external.Item.Description);

        var upserts = Google.UpsertCount;
        await Sync();
        await Sync();
        Assert.Equal(upserts, Google.UpsertCount);
        Assert.NotNull((await LoadConnection(await WithDb(db => db.CalendarConnections.Select(row => row.Id).SingleAsync()))).LastSyncAt);
    }

    [Fact]
    public async Task Maybe_is_pushed_as_tentative_and_declined_or_removed_rsvps_remove_the_copy()
    {
        var (owner, _, _, _, spaceId, eventId, _) = await PlannedEvent();
        await Going(owner, spaceId, eventId, "Maybe");
        await Connect(owner);

        await Sync();
        Assert.True(OnlyExternal(Google).Item.Tentative);

        await Going(owner, spaceId, eventId);
        await Sync();
        Assert.False(OnlyExternal(Google).Item.Tentative);

        await Going(owner, spaceId, eventId, "Declined");
        await Sync();
        Assert.Empty(Google.Live);

        await Going(owner, spaceId, eventId);
        await Sync();
        Assert.Single(Google.Live);
        Assert.True((await owner.Client.DeleteAsync($"/api/spaces/{spaceId}/events/{eventId}")).IsSuccessStatusCode);
        await Sync();
        Assert.Empty(Google.Live);
        Assert.Equal(0, await WithDb(db => db.CalendarSyncMaps.CountAsync()));
    }

    [Fact]
    public async Task Edits_in_framily_are_pushed_and_other_peoples_events_are_not_pushed()
    {
        var (owner, _, member, _, spaceId, eventId, start) = await PlannedEvent();
        await Going(owner, spaceId, eventId);
        await Connect(member);
        await Sync();
        Assert.Empty(Google.Live);

        await Going(member, spaceId, eventId);
        await Sync();
        Assert.Equal("Barbecue", OnlyExternal(Google).Item.Title);

        await Put(owner, spaceId, eventId, Edited("Barbecue at six", start.AddHours(1)));
        await Sync();
        Assert.Equal("Barbecue at six", OnlyExternal(Google).Item.Title);
        Assert.True(Math.Abs((OnlyExternal(Google).Item.Start - start.AddHours(1)).TotalSeconds) < 1);
    }

    [Fact]
    public async Task Birthdays_and_important_dates_are_pushed_as_yearly_free_all_day_items_when_enabled()
    {
        var (owner, _, member, _, spaceId) = await CalendarSpace();
        await SetProfile(member, "1990-05-17");
        await CreateDate(owner, spaceId, DateBody("Our anniversary", "2020-06-01"));
        var id = await Connect(owner);

        await Sync();

        Assert.Equal(2, Google.Live.Count());
        var birthday = Google.Live.Single(item => item.Item.Title.Contains("birthday", StringComparison.Ordinal));
        Assert.True(birthday.Item.AllDay);
        Assert.True(birthday.Item.Free);
        Assert.True(birthday.Item.YearlyRecurrence);
        Assert.Equal(new DateOnly(1990, 5, 17), birthday.Item.StartDay);
        Assert.Contains(Google.Live, item => item.Item.Title == "Our anniversary" && item.Item.StartDay == new DateOnly(2020, 6, 1));

        Assert.Equal(HttpStatusCode.OK, (await owner.Client.PutAsJsonAsync($"/api/calendar/connections/{id}", new { syncDates = false })).StatusCode);
        await Sync();
        Assert.Empty(Google.Live);
    }

    [Fact]
    public async Task Dates_are_not_pushed_when_the_user_turned_them_off_and_events_can_be_turned_off_alone()
    {
        var (owner, _, member, _, spaceId) = await CalendarSpace();
        await SetProfile(member, "1990-05-17");
        var eventId = await CreateEventId(owner, spaceId, EventBody("Barbecue", Start));
        await Going(owner, spaceId, eventId);
        var id = await Connect(owner);
        await owner.Client.PutAsJsonAsync($"/api/calendar/connections/{id}", new { syncDates = false });

        await Sync();
        Assert.Equal("Barbecue", OnlyExternal(Google).Item.Title);

        await owner.Client.PutAsJsonAsync($"/api/calendar/connections/{id}", new { syncEvents = false, syncDates = true });
        await Sync();
        Assert.Single(Google.Live);
        Assert.Contains("birthday", Google.Live.Single().Item.Title);
    }

    [Fact]
    public async Task Leaving_a_space_removes_its_items_from_the_external_calendar_on_the_next_sync()
    {
        var (owner, _, member, _, spaceId, eventId, _) = await PlannedEvent();
        await Going(member, spaceId, eventId);
        await Connect(member);
        await Sync();
        Assert.Single(Google.Live);

        Assert.True((await owner.Client.DeleteAsync($"/api/spaces/{spaceId}/members/{member.Id}")).IsSuccessStatusCode);
        await Sync();

        Assert.Empty(Google.Live);
    }

    [Fact]
    public async Task The_creator_can_edit_the_event_from_the_external_calendar_and_attendees_are_told()
    {
        var (owner, _, member, _, spaceId, eventId, start) = await PlannedEvent();
        await Going(owner, spaceId, eventId);
        await Going(member, spaceId, eventId);
        await Connect(owner);
        await Sync();
        var external = OnlyExternal(Google);
        var upserts = Google.UpsertCount;
        await Task.Delay(20);

        Google.Edit(external.Id, item => item with { Title = "Barbecue moved", Start = start.AddHours(2), End = start.AddHours(3), Location = "Park" });
        await Sync();

        var changed = await GetEvent(owner, spaceId, eventId);
        Assert.Equal("Barbecue moved", changed.GetProperty("title").GetString());
        Assert.Equal("Park", changed.GetProperty("location").GetString());
        Assert.True(Math.Abs((changed.GetProperty("startsAt").GetDateTimeOffset() - start.AddHours(2)).TotalSeconds) < 1);
        Assert.Equal(upserts, Google.UpsertCount);
        Assert.True(await AuditContains("calendar.sync.updated", spaceId));
        Assert.Single(await Reminders(EventRules.Types.Updated, member.Id));
        Assert.Empty(await Reminders(EventRules.Types.Updated, owner.Id));

        await Sync();
        Assert.Equal(upserts, Google.UpsertCount);
    }

    [Fact]
    public async Task An_admin_of_the_space_can_edit_back_but_a_plain_attendee_is_reverted()
    {
        var (owner, admin, member, _, spaceId, eventId, _) = await PlannedEvent();
        await Going(admin, spaceId, eventId);
        await Going(member, spaceId, eventId);
        await Connect(admin);
        await Connect(member, "microsoft");
        await Sync();
        await Task.Delay(20);

        Google.Edit(OnlyExternal(Google).Id, item => item with { Title = "Admin title" });
        Microsoft.Edit(OnlyExternal(Microsoft).Id, item => item with { Title = "Member title" });
        await Sync();
        await Sync();

        Assert.Equal("Admin title", (await GetEvent(owner, spaceId, eventId)).GetProperty("title").GetString());
        Assert.Equal("Admin title", OnlyExternal(Microsoft).Item.Title);
        Assert.Equal("Admin title", OnlyExternal(Google).Item.Title);
    }

    [Fact]
    public async Task A_plain_attendee_edit_is_reverted_to_the_framily_version()
    {
        var (owner, _, member, _, spaceId, eventId, start) = await PlannedEvent();
        await Going(member, spaceId, eventId);
        await Connect(member);
        await Sync();
        await Task.Delay(20);

        Google.Edit(OnlyExternal(Google).Id, item => item with { Title = "Hijacked", Start = start.AddHours(4), End = start.AddHours(5) });
        await Sync();

        var unchanged = await GetEvent(owner, spaceId, eventId);
        Assert.Equal("Barbecue", unchanged.GetProperty("title").GetString());
        Assert.Equal("Barbecue", OnlyExternal(Google).Item.Title);
        Assert.True(Math.Abs((OnlyExternal(Google).Item.Start - start).TotalSeconds) < 1);
        Assert.False(await AuditContains("calendar.sync.updated", spaceId));
    }

    [Fact]
    public async Task In_a_conflict_framily_wins_unless_the_creator_made_the_external_change()
    {
        var (owner, admin, _, _, spaceId, eventId, start) = await PlannedEvent();
        await Going(admin, spaceId, eventId);
        await Going(owner, spaceId, eventId);
        await Connect(admin);
        await Connect(owner, "microsoft");
        await Sync();
        await Task.Delay(20);

        await Put(owner, spaceId, eventId, Edited("Owner title", start));
        await Task.Delay(20);
        Google.Edit(OnlyExternal(Google).Id, item => item with { Title = "Admin title" });
        Microsoft.Edit(OnlyExternal(Microsoft).Id, item => item with { Title = "Creator external title" });
        await Sync();

        var final = await GetEvent(owner, spaceId, eventId);
        Assert.Equal("Creator external title", final.GetProperty("title").GetString());
        await Sync();
        Assert.Equal("Creator external title", OnlyExternal(Google).Item.Title);
    }

    [Fact]
    public async Task In_a_conflict_with_an_admin_who_is_not_the_creator_framily_wins()
    {
        var (owner, admin, _, _, spaceId, eventId, start) = await PlannedEvent();
        await Going(admin, spaceId, eventId);
        await Connect(admin);
        await Sync();
        await Task.Delay(20);

        await Put(owner, spaceId, eventId, Edited("Owner title", start));
        await Task.Delay(20);
        Google.Edit(OnlyExternal(Google).Id, item => item with { Title = "Admin title" });
        await Sync();

        Assert.Equal("Owner title", (await GetEvent(owner, spaceId, eventId)).GetProperty("title").GetString());
        Assert.Equal("Owner title", OnlyExternal(Google).Item.Title);
    }

    [Fact]
    public async Task Deleting_the_external_copy_declines_the_rsvp_and_never_deletes_the_framily_event()
    {
        var (owner, _, member, _, spaceId, eventId, _) = await PlannedEvent();
        await Going(owner, spaceId, eventId);
        await Going(member, spaceId, eventId);
        await Connect(owner);
        await Sync();

        Google.Remove(OnlyExternal(Google).Id);
        await Sync();

        Assert.Equal(HttpStatusCode.OK, (await owner.Client.GetAsync($"/api/spaces/{spaceId}/events/{eventId}")).StatusCode);
        var status = await WithDb(db => db.EventRsvps.Where(row => row.EventId == eventId && row.UserId == owner.Id).Select(row => row.Status).SingleAsync());
        Assert.Equal(RsvpStatus.Declined, status);
        var memberStatus = await WithDb(db => db.EventRsvps.Where(row => row.EventId == eventId && row.UserId == member.Id).Select(row => row.Status).SingleAsync());
        Assert.Equal(RsvpStatus.Going, memberStatus);
        Assert.Empty(Google.Live);
        Assert.True(await AuditContains("calendar.sync.declined", spaceId));
        Assert.Equal(0, await WithDb(db => db.CalendarSyncMaps.CountAsync()));
    }

    [Fact]
    public async Task Birthday_and_date_edits_and_deletions_are_reverted()
    {
        var (owner, _, member, _, spaceId) = await CalendarSpace();
        await SetProfile(member, "1990-05-17");
        await CreateDate(owner, spaceId, DateBody("Our anniversary", "2020-06-01"));
        await Connect(owner);
        await Sync();
        await Task.Delay(20);

        var birthday = Google.Live.Single(item => item.Item.Title.Contains("birthday", StringComparison.Ordinal));
        var date = Google.Live.Single(item => item.Item.Title == "Our anniversary");
        Google.Edit(birthday.Id, item => item with { Title = "Renamed" });
        Google.Remove(date.Id);
        await Sync();

        Assert.Equal(2, Google.Live.Count());
        Assert.DoesNotContain(Google.Live, item => item.Item.Title == "Renamed");
        Assert.Contains(Google.Live, item => item.Item.Title == "Our anniversary");
        Assert.Equal(HttpStatusCode.OK, (await owner.Client.GetAsync($"/api/spaces/{spaceId}/important-dates")).StatusCode);
    }

    [Fact]
    public async Task Expired_sign_in_marks_the_connection_needs_reauth_and_notifies_once()
    {
        var (owner, _, _, _, _, _, _) = await PlannedEvent();
        var id = await Connect(owner);
        Google.Fault = new ProviderException(ProviderFailureKind.Unauthorized, "invalid_grant");

        await Sync();
        await Sync();

        var connection = await LoadConnection(id);
        Assert.Equal("needs_reauth", connection.Status);
        Assert.NotNull(connection.LastError);
        Assert.Single(await Reminders("calendar.reauth_needed", owner.Id));
        await AssertProblem(await owner.Client.PostAsync($"/api/calendar/connections/{id}/sync", null), HttpStatusCode.Conflict, "reauth_required");

        Google.Fault = null;
        AssertRedirect(await Callback(owner.Client, State(await StartUrl(owner))), "/profile?calendar=connected");
        Assert.Equal("active", (await LoadConnection(id)).Status);
    }

    [Fact]
    public async Task A_failing_refresh_token_marks_needs_reauth()
    {
        var owner = await NewUser();
        var id = await Connect(owner);
        Google.RefreshFails = true;
        await WithDb(async db =>
        {
            var row = await db.CalendarConnections.SingleAsync();
            row.AccessTokenExpiresAt = DateTimeOffset.UtcNow.AddDays(-1);
            return await db.SaveChangesAsync();
        });

        await Sync();

        Assert.Equal("needs_reauth", (await LoadConnection(id)).Status);
    }

    [Fact]
    public async Task Rate_limits_back_off_per_connection_and_never_block_other_users()
    {
        var (owner, _, member, _, spaceId, eventId, _) = await PlannedEvent();
        await Going(owner, spaceId, eventId);
        await Going(member, spaceId, eventId);
        var slow = await Connect(owner);
        var fine = await Connect(member, "microsoft");
        Google.Fault = new ProviderException(ProviderFailureKind.RateLimited, "slow down", TimeSpan.FromMinutes(1));

        await Sync();

        var failed = await LoadConnection(slow);
        Assert.Equal("active", failed.Status);
        Assert.Equal(1, failed.FailureCount);
        Assert.True(failed.NextAttemptAt > DateTimeOffset.UtcNow);
        Assert.NotNull(failed.LastError);
        Assert.Single(Microsoft.Live);
        Assert.NotNull((await LoadConnection(fine)).LastSyncAt);

        Google.Fault = null;
        await Sync();
        Assert.Empty(Google.Live);

        Factory.Clock.Offset = TimeSpan.FromHours(1);
        await Sync();
        Assert.Single(Google.Live);
        var recovered = await LoadConnection(slow);
        Assert.Equal(0, recovered.FailureCount);
        Assert.Null(recovered.NextAttemptAt);
        Assert.Null(recovered.LastError);
    }

    [Fact]
    public async Task Server_errors_back_off_exponentially_and_turn_into_an_error_status_after_repeated_failures()
    {
        var owner = await NewUser();
        var id = await Connect(owner);
        Google.Fault = new ProviderException(ProviderFailureKind.Transient, "down");

        for (var attempt = 1; attempt <= 5; attempt++)
        {
            Factory.Clock.Offset = TimeSpan.FromDays(attempt);
            await SyncOne(id);
        }

        var connection = await LoadConnection(id);
        Assert.Equal("error", connection.Status);
        Assert.Equal(5, connection.FailureCount);
    }

    [Fact]
    public async Task The_sync_job_does_nothing_without_a_configured_provider()
    {
        var owner = await NewUser();
        var id = await Connect(owner);
        Google.IsConfigured = false;

        await Sync();

        Assert.Null((await LoadConnection(id)).LastSyncAt);
    }
}
