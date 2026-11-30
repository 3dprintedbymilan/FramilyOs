using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Framily.Api.Modules.Events;
using Framily.Api.Shared.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Framily.Api.Tests;

public sealed class EventsNotificationTests : EventsTestBase
{
    private Task<List<Notification>> Notifications(string type, Guid? userId = null) =>
        WithDb(db => db.Notifications.AsNoTracking().Where(row => row.Type == type && (userId == null || row.UserId == userId)).ToListAsync());

    private Task<int> RunReminders(DateTimeOffset now) =>
        WithDb(db => new EventReminderService(db, new FixedTimeProvider(now), NullLogger<EventReminderService>.Instance).SendDueRemindersAsync(CancellationToken.None));

    private Task<DateTimeOffset> StartOf(Guid eventId) => WithDb(async db => (await db.Events.AsNoTracking().FirstAsync(item => item.Id == eventId)).StartsAt);

    [Fact]
    public async Task Creating_an_event_invites_every_other_member()
    {
        var (owner, admin, member, other, spaceId) = await EventsSpace();

        var created = await CreateEvent(member, spaceId);
        var rows = await Notifications("event.invited");

        Assert.Equal(new[] { owner.Id, admin.Id, other.Id }.Order(), rows.Select(row => row.UserId).Order());
        Assert.All(rows, row =>
        {
            Assert.Equal(spaceId, row.SpaceId);
            Assert.Null(row.ReadAt);
            var payload = JsonDocument.Parse(row.PayloadJson).RootElement;
            Assert.Equal(created.GetProperty("id").GetGuid(), payload.GetProperty("eventId").GetGuid());
            Assert.Equal("Barbecue", payload.GetProperty("title").GetString());
            Assert.Equal("Europe/Brussels", payload.GetProperty("timeZone").GetString());
            Assert.Equal("Party space", payload.GetProperty("spaceName").GetString());
            Assert.True(payload.TryGetProperty("startsAt", out _));
            Assert.False(payload.TryGetProperty("hoursBefore", out _));
        });
    }

    [Fact]
    public async Task Material_updates_notify_going_and_maybe_but_not_declined_or_the_editor()
    {
        var (owner, admin, member, other, spaceId) = await EventsSpace();
        var eventId = await CreateEventId(owner, spaceId);
        await RsvpOk(member, spaceId, eventId, "Going");
        await RsvpOk(other, spaceId, eventId, "Maybe");
        await RsvpOk(admin, spaceId, eventId, "Declined");
        await RsvpOk(owner, spaceId, eventId, "Going");
        var url = EventsUrl(spaceId, $"/{eventId}");
        var start = await StartOf(eventId);

        await owner.Client.PutAsJsonAsync(url, EventBody(title: "Renamed", startsAt: start));
        Assert.Empty(await Notifications("event.updated"));

        var moved = await owner.Client.PutAsJsonAsync(url, EventBody(title: "Renamed", startsAt: start.AddHours(2)));
        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);
        var relocated = await owner.Client.PutAsJsonAsync(url, EventBody(title: "Renamed", startsAt: start.AddHours(2), location: "Elsewhere"));
        Assert.Equal(HttpStatusCode.OK, relocated.StatusCode);

        var rows = await Notifications("event.updated");
        Assert.Equal(4, rows.Count);
        Assert.Equal(new[] { member.Id, other.Id }.Order(), rows.Select(row => row.UserId).Distinct().Order());
        Assert.Equal("Renamed", JsonDocument.Parse(rows[0].PayloadJson).RootElement.GetProperty("title").GetString());
    }

    [Fact]
    public async Task Cancelling_notifies_going_and_maybe_users()
    {
        var (owner, admin, member, other, spaceId) = await EventsSpace();
        var eventId = await CreateEventId(owner, spaceId);
        await RsvpOk(member, spaceId, eventId, "Going");
        await RsvpOk(other, spaceId, eventId, "Maybe");
        await RsvpOk(admin, spaceId, eventId, "Declined");

        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.DeleteAsync(EventsUrl(spaceId, $"/{eventId}"))).StatusCode);

        var rows = await Notifications("event.cancelled");
        Assert.Equal(new[] { member.Id, other.Id }.Order(), rows.Select(row => row.UserId).Order());
    }

    [Fact]
    public async Task Reminders_fire_once_per_window_for_going_and_maybe_users_only()
    {
        var (owner, admin, member, other, spaceId) = await EventsSpace();
        var eventId = await CreateEventId(owner, spaceId, EventBody(startsAt: DateTimeOffset.UtcNow.AddDays(3)));
        await RsvpOk(member, spaceId, eventId, "Going");
        await RsvpOk(other, spaceId, eventId, "Maybe");
        await RsvpOk(admin, spaceId, eventId, "Declined");
        var start = await StartOf(eventId);

        Assert.Equal(0, await RunReminders(start.AddHours(-25)));
        Assert.Empty(await Notifications("event.reminder"));

        Assert.Equal(1, await RunReminders(start.AddHours(-23)));
        Assert.Equal(0, await RunReminders(start.AddHours(-22)));
        var day = await Notifications("event.reminder");
        Assert.Equal(new[] { member.Id, other.Id }.Order(), day.Select(row => row.UserId).Order());
        Assert.All(day, row => Assert.Equal(24, JsonDocument.Parse(row.PayloadJson).RootElement.GetProperty("hoursBefore").GetInt32()));

        Assert.Equal(1, await RunReminders(start.AddMinutes(-30)));
        Assert.Equal(0, await RunReminders(start.AddMinutes(-10)));
        var all = await Notifications("event.reminder");
        Assert.Equal(4, all.Count);
        Assert.Equal(2, all.Count(row => JsonDocument.Parse(row.PayloadJson).RootElement.GetProperty("hoursBefore").GetInt32() == 1));

        Assert.Equal(0, await RunReminders(start.AddMinutes(5)));
        Assert.Equal(4, (await Notifications("event.reminder")).Count);
    }

    [Fact]
    public async Task A_late_job_run_sends_only_the_one_hour_reminder()
    {
        var (owner, _, member, _, spaceId) = await EventsSpace();
        var eventId = await CreateEventId(owner, spaceId, EventBody(startsAt: DateTimeOffset.UtcNow.AddDays(3)));
        await RsvpOk(member, spaceId, eventId, "Going");
        var start = await StartOf(eventId);

        Assert.Equal(1, await RunReminders(start.AddMinutes(-30)));
        Assert.Equal(0, await RunReminders(start.AddHours(-23)));

        var rows = await Notifications("event.reminder");
        Assert.Single(rows);
        Assert.Equal(1, JsonDocument.Parse(rows[0].PayloadJson).RootElement.GetProperty("hoursBefore").GetInt32());
    }

    [Fact]
    public async Task Events_created_less_than_a_day_ahead_skip_the_day_reminder()
    {
        var (owner, _, member, _, spaceId) = await EventsSpace();
        var eventId = await CreateEventId(owner, spaceId, EventBody(startsAt: DateTimeOffset.UtcNow.AddHours(10)));
        await RsvpOk(member, spaceId, eventId, "Going");
        var start = await StartOf(eventId);

        Assert.Equal(0, await RunReminders(start.AddHours(-9)));
        Assert.Empty(await Notifications("event.reminder"));
        Assert.Equal(1, await RunReminders(start.AddMinutes(-45)));
        Assert.Single(await Notifications("event.reminder"));
    }

    [Fact]
    public async Task Deleted_started_and_rescheduled_events_follow_the_reminder_rules()
    {
        var (owner, _, member, _, spaceId) = await EventsSpace();
        var deleted = await CreateEventId(owner, spaceId, EventBody(startsAt: DateTimeOffset.UtcNow.AddDays(3)));
        var moved = await CreateEventId(owner, spaceId, EventBody(startsAt: DateTimeOffset.UtcNow.AddDays(3)));
        await RsvpOk(member, spaceId, deleted, "Going");
        await RsvpOk(member, spaceId, moved, "Going");
        await owner.Client.DeleteAsync(EventsUrl(spaceId, $"/{deleted}"));
        var start = await StartOf(moved);

        Assert.Equal(1, await RunReminders(start.AddHours(-23)));
        var reschedule = await owner.Client.PutAsJsonAsync(EventsUrl(spaceId, $"/{moved}"), EventBody(startsAt: start.AddDays(1)));
        Assert.Equal(HttpStatusCode.OK, reschedule.StatusCode);

        Assert.Equal(0, await RunReminders(start.AddDays(1).AddHours(-26)));
        Assert.Equal(1, await RunReminders(start.AddDays(1).AddHours(-23)));
        Assert.Equal(2, (await Notifications("event.reminder", member.Id)).Count);
        Assert.Equal(0, await RunReminders(start.AddDays(1).AddMinutes(1)));
    }

    [Fact]
    public async Task Concurrent_reminder_runs_never_double_send()
    {
        var (owner, _, member, _, spaceId) = await EventsSpace();
        var eventId = await CreateEventId(owner, spaceId, EventBody(startsAt: DateTimeOffset.UtcNow.AddDays(3)));
        await RsvpOk(member, spaceId, eventId, "Going");
        var start = await StartOf(eventId);

        var runs = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => RunReminders(start.AddHours(-20))));

        Assert.Equal(1, runs.Sum());
        Assert.Single(await Notifications("event.reminder"));
    }

    [Fact]
    public async Task Account_export_lists_events_rsvps_and_notifications()
    {
        var (owner, _, member, _, spaceId) = await EventsSpace();
        var mine = await CreateEventId(member, spaceId, EventBody(title: "Mine"));
        var theirs = await CreateEventId(owner, spaceId, EventBody(title: "Theirs"));
        await RsvpOk(member, spaceId, theirs, "Maybe");

        var export = await Body(await member.Client.GetAsync("/api/accounts/me/export"));
        var modules = export.GetProperty("modules");

        Assert.Equal(mine, modules.GetProperty("Events").GetProperty("events")[0].GetProperty("id").GetGuid());
        Assert.Equal("Maybe", modules.GetProperty("Events").GetProperty("rsvps")[0].GetProperty("status").GetString());
        Assert.NotEmpty(modules.GetProperty("Notifications").EnumerateArray());
    }

    [Fact]
    public async Task Deleting_an_account_removes_events_rsvps_exclusions_covers_and_notifications()
    {
        var (owner, _, member, other, spaceId) = await EventsSpace();
        var key = await Cover(member, spaceId);
        var mine = await CreateEventId(member, spaceId, EventBody(coverImageKey: key));
        var ownersEvent = await CreateEventId(owner, spaceId);
        await RsvpOk(member, spaceId, mine, "Going");
        await RsvpOk(member, spaceId, ownersEvent, "Going");
        await RsvpOk(other, spaceId, mine, "Going");
        await owner.Client.DeleteAsync(EventsUrl(spaceId, $"/{ownersEvent}/attendees/{member.Id}"));
        var secondOwnersEvent = await CreateEventId(owner, spaceId);
        await owner.Client.DeleteAsync(EventsUrl(spaceId, $"/{secondOwnersEvent}/attendees/{member.Id}"));

        var deleted = await member.Client.SendAsync(new HttpRequestMessage(HttpMethod.Delete, "/api/accounts/me") { Content = JsonContent.Create(new { password = StrongPassword }) });
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

        Assert.False(Factory.Storage.Contains(key));
        Assert.Equal(HttpStatusCode.NotFound, (await owner.Client.GetAsync(EventsUrl(spaceId, $"/{mine}"))).StatusCode);
        Assert.Empty(await Notifications("event.invited", member.Id));
        var left = await WithDb(async db => new
        {
            Rsvps = await db.EventRsvps.CountAsync(rsvp => rsvp.UserId == member.Id),
            Exclusions = await db.EventExclusions.CountAsync(exclusion => exclusion.UserId == member.Id),
            Events = await db.Events.CountAsync(item => item.CreatedById == member.Id),
            Notifications = await db.Notifications.CountAsync(row => row.UserId == member.Id),
        });
        Assert.Equal((0, 0, 0, 0), (left.Rsvps, left.Exclusions, left.Events, left.Notifications));
        Assert.Contains(ownersEvent, await ListIds(owner, EventsUrl(spaceId)));
    }
}
