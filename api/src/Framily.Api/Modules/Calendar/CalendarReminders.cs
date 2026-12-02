using System.Text.Json.Serialization;
using Framily.Api.Modules.Spaces;
using Framily.Api.Modules.Trips;
using Framily.Api.Shared.Notifications;
using Framily.Api.Shared.Persistence;
using Microsoft.EntityFrameworkCore;
using Quartz;

namespace Framily.Api.Modules.Calendar;

public sealed record CalendarReminderPayload(
    Guid SpaceId,
    string SpaceName,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Name,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Title,
    int DaysBefore,
    string Date,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Turning);

public sealed class CalendarReminderService(FramilyDbContext db, TimeProvider clock, ILogger<CalendarReminderService> logger)
{
    private const string BirthdayKind = "birthday";
    private const string DateKind = "date";
    private static readonly int[] AllDays = [0, 1, 7];

    private const string TripKind = "trip";

    private sealed record Target(
        string Kind, Guid TargetId, Guid SpaceId, string SpaceName, string Type, object Payload, Guid? ExcludedUserId, IReadOnlyList<Guid>? OnlyUsers = null);

    public Task<int> SendDueRemindersAsync(CancellationToken cancellationToken) =>
        SendDueRemindersAsync(CalendarDates.Today(clock), cancellationToken);

    public async Task<int> SendDueRemindersAsync(DateOnly today, CancellationToken cancellationToken)
    {
        var sent = 0;
        foreach (var daysBefore in AllDays)
        {
            var occurrence = today.AddDays(daysBefore);
            List<Target> targets;
            try
            {
                targets = await TargetsAsync(occurrence, daysBefore, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                db.ChangeTracker.Clear();
                logger.LogError(exception, "Could not collect the calendar reminders for {Occurrence}", occurrence);
                continue;
            }

            foreach (var target in targets)
            {
                try
                {
                    sent += await SendAsync(target, occurrence, daysBefore, cancellationToken);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    db.ChangeTracker.Clear();
                    logger.LogError(exception, "Could not send the {Kind} reminder of {TargetId}", target.Kind, target.TargetId);
                }
            }
        }

        var cutoff = today.AddYears(-2);
        await db.CalendarReminderLogs.Where(log => log.OccursOn < cutoff).ExecuteDeleteAsync(cancellationToken);
        return sent;
    }

    private async Task<List<Target>> TargetsAsync(DateOnly occurrence, int daysBefore, CancellationToken cancellationToken)
    {
        var month = occurrence.Month;
        var day = occurrence.Day;
        var leapFallback = month == 2 && day == 28 && !DateTime.IsLeapYear(occurrence.Year);
        var found = new List<Target>();

        if (CalendarRules.BirthdayRemindDays.Contains(daysBefore))
        {
            var people = await (
                    from member in db.SpaceMembers.AsNoTracking()
                    join user in db.Users.AsNoTracking() on member.UserId equals user.Id
                    join space in db.Spaces.AsNoTracking() on member.SpaceId equals space.Id
                    where user.ShareBirthday
                        && user.Birthday != null
                        && ((user.Birthday.Value.Month == month && user.Birthday.Value.Day == day)
                            || (leapFallback && user.Birthday.Value.Month == 2 && user.Birthday.Value.Day == 29))
                    select new { user.Id, user.DisplayName, Birthday = user.Birthday!.Value, SpaceId = space.Id, SpaceName = space.Name, space.Type })
                .ToListAsync(cancellationToken);
            var enabled = await EnabledSpacesAsync(people.Select(row => (row.SpaceId, row.Type)), cancellationToken);
            foreach (var row in people.Where(row => enabled.Contains(row.SpaceId) && occurrence.Year >= row.Birthday.Year))
            {
                found.Add(new Target(
                    BirthdayKind,
                    row.Id,
                    row.SpaceId,
                    row.SpaceName,
                    CalendarRules.Types.BirthdayUpcoming,
                    new CalendarReminderPayload(row.SpaceId, row.SpaceName, row.DisplayName, null, daysBefore, CalendarQueries.FormatDay(occurrence), occurrence.Year - row.Birthday.Year),
                    row.Id));
            }
        }

        var dates = await (
                from item in db.ImportantDates.AsNoTracking()
                join space in db.Spaces.AsNoTracking() on item.SpaceId equals space.Id
                where item.DeletedAt == null
                    && item.RemindDaysBefore == daysBefore
                    && ((!item.RepeatsYearly && item.Date == occurrence)
                        || (item.RepeatsYearly
                            && ((item.Date.Month == month && item.Date.Day == day)
                                || (leapFallback && item.Date.Month == 2 && item.Date.Day == 29))))
                select new { item.Id, item.Title, item.Date, item.RepeatsYearly, SpaceId = space.Id, SpaceName = space.Name, space.Type })
            .ToListAsync(cancellationToken);
        var datesEnabled = await EnabledSpacesAsync(dates.Select(row => (row.SpaceId, row.Type)), cancellationToken);
        foreach (var row in dates.Where(row => datesEnabled.Contains(row.SpaceId) && CalendarDates.OccurrencesBetween(row.Date, row.RepeatsYearly, occurrence, occurrence).Any()))
        {
            found.Add(new Target(
                DateKind,
                row.Id,
                row.SpaceId,
                row.SpaceName,
                CalendarRules.Types.DateUpcoming,
                new CalendarReminderPayload(row.SpaceId, row.SpaceName, null, row.Title, daysBefore, CalendarQueries.FormatDay(occurrence), null),
                null));
        }

        if (TripRules.ReminderDays.Contains(daysBefore))
        {
            var trips = await (
                    from trip in db.Trips.AsNoTracking()
                    join space in db.Spaces.AsNoTracking() on trip.SpaceId equals space.Id
                    where trip.DeletedAt == null && trip.Status != TripStatus.Cancelled && trip.StartDate == occurrence
                    select new { trip.Id, trip.Name, SpaceId = space.Id, SpaceName = space.Name, space.Type })
                .ToListAsync(cancellationToken);
            var tripsEnabled = await EnabledSpacesAsync(trips.Select(row => (row.SpaceId, row.Type)), cancellationToken, TripRules.ModuleKey);
            foreach (var row in trips.Where(row => tripsEnabled.Contains(row.SpaceId)))
            {
                var participants = await db.TripParticipants
                    .AsNoTracking()
                    .Where(participant => participant.TripId == row.Id)
                    .Select(participant => participant.UserId)
                    .ToListAsync(cancellationToken);
                found.Add(new Target(
                    TripKind,
                    row.Id,
                    row.SpaceId,
                    row.SpaceName,
                    TripRules.Types.Reminder,
                    new TripNotificationPayload(row.SpaceId, row.SpaceName, row.Id, row.Name, null, null, daysBefore, CalendarQueries.FormatDay(occurrence)),
                    null,
                    participants));
            }
        }

        return found;
    }

    private async Task<HashSet<Guid>> EnabledSpacesAsync(
        IEnumerable<(Guid SpaceId, SpaceType Type)> spaces, CancellationToken cancellationToken, string moduleKey = CalendarRules.ModuleKey)
    {
        var distinct = spaces.Distinct().ToList();
        var ids = distinct.Select(space => space.SpaceId).ToList();
        var overrides = await db.SpaceModuleSettings
            .AsNoTracking()
            .Where(setting => setting.Key == moduleKey && ids.Contains(setting.SpaceId))
            .ToDictionaryAsync(setting => setting.SpaceId, setting => setting.Enabled, cancellationToken);
        return distinct
            .Where(space => overrides.TryGetValue(space.SpaceId, out var on) ? on : SpaceModuleCatalog.IsEnabledByDefault(space.Type, moduleKey))
            .Select(space => space.SpaceId)
            .ToHashSet();
    }

    private async Task<int> SendAsync(Target target, DateOnly occurrence, int daysBefore, CancellationToken cancellationToken)
    {
        var restricted = target.OnlyUsers is not null;
        var only = target.OnlyUsers?.ToList() ?? [];
        var recipients = await db.SpaceMembers
            .AsNoTracking()
            .Where(member => member.SpaceId == target.SpaceId
                && member.UserId != target.ExcludedUserId
                && (!restricted || only.Contains(member.UserId)))
            .Select(member => member.UserId)
            .ToListAsync(cancellationToken);
        if (recipients.Count == 0)
        {
            return 0;
        }

        var already = await db.CalendarReminderLogs
            .AsNoTracking()
            .Where(log => log.Kind == target.Kind
                && log.TargetId == target.TargetId
                && log.SpaceId == target.SpaceId
                && log.OccursOn == occurrence
                && log.DaysBefore == daysBefore)
            .Select(log => log.RecipientId)
            .ToListAsync(cancellationToken);
        var pending = recipients.Except(already).ToList();
        if (pending.Count == 0)
        {
            return 0;
        }

        var now = clock.GetUtcNow();
        db.CalendarReminderLogs.AddRange(pending.Select(recipient => new CalendarReminderLog
        {
            Kind = target.Kind,
            TargetId = target.TargetId,
            SpaceId = target.SpaceId,
            OccursOn = occurrence,
            DaysBefore = daysBefore,
            RecipientId = recipient,
            SentAt = now,
        }));
        try
        {
            db.Notifications.AddRange(await NotificationPlanner.BuildAsync(db, pending, target.Type, target.Payload, target.SpaceId, now, cancellationToken));
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception)
        {
            db.ChangeTracker.Clear();
            logger.LogWarning(exception, "The {Kind} reminder of {TargetId} was already being sent", target.Kind, target.TargetId);
            return 0;
        }

        return pending.Count;
    }
}

[DisallowConcurrentExecution]
public sealed class CalendarReminderJob(IServiceScopeFactory scopes, IConfiguration configuration, ILogger<CalendarReminderJob> logger) : IJob
{
    public static readonly JobKey Key = new("calendar-reminders");

    public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken)
    {
        if (!configuration.GetValue("Calendar:RemindersEnabled", true))
        {
            return;
        }

        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<CalendarReminderService>().SendDueRemindersAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "The calendar reminder job failed");
        }
    }
}
