using Framily.Api.Shared.Notifications;
using Framily.Api.Shared.Persistence;
using Microsoft.EntityFrameworkCore;
using Quartz;

namespace Framily.Api.Modules.Events;

public sealed class EventReminderService(FramilyDbContext db, TimeProvider clock, ILogger<EventReminderService> logger)
{
    public async Task<int> SendDueRemindersAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var in24h = now.AddHours(24);
        var in1h = now.AddHours(1);

        var candidates = await db.Events
            .AsNoTracking()
            .Where(item => item.DeletedAt == null
                && item.StartsAt > now
                && item.StartsAt <= in24h
                && (item.Reminder24hSentAt == null || item.Reminder1hSentAt == null))
            .Select(item => new { item.Id, item.SpaceId, item.Title, item.StartsAt, item.TimeZone, item.CreatedAt, item.Reminder24hSentAt, item.Reminder1hSentAt })
            .ToListAsync(cancellationToken);

        var sent = 0;
        foreach (var candidate in candidates)
        {
            var hoursBefore = candidate.StartsAt <= in1h ? 1 : 24;
            if (hoursBefore == 1 ? candidate.Reminder1hSentAt is not null : candidate.Reminder24hSentAt is not null || candidate.CreatedAt > candidate.StartsAt.AddHours(-24))
            {
                continue;
            }

            try
            {
                if (await SendAsync(candidate.Id, candidate.SpaceId, candidate.Title, candidate.StartsAt, candidate.TimeZone, hoursBefore, now, cancellationToken))
                {
                    sent++;
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                db.ChangeTracker.Clear();
                logger.LogError(exception, "Could not send the {HoursBefore}h reminder of event {EventId}", hoursBefore, candidate.Id);
            }
        }

        return sent;
    }

    private async Task<bool> SendAsync(
        Guid eventId, Guid spaceId, string title, DateTimeOffset startsAt, string timeZone, int hoursBefore, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var claimed = hoursBefore == 1
            ? await db.Events
                .Where(item => item.Id == eventId && item.DeletedAt == null && item.StartsAt == startsAt && item.Reminder1hSentAt == null)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(item => item.Reminder1hSentAt, now)
                    .SetProperty(item => item.Reminder24hSentAt, item => item.Reminder24hSentAt ?? now), cancellationToken)
            : await db.Events
                .Where(item => item.Id == eventId && item.DeletedAt == null && item.StartsAt == startsAt && item.Reminder24hSentAt == null)
                .ExecuteUpdateAsync(set => set.SetProperty(item => item.Reminder24hSentAt, now), cancellationToken);
        if (claimed == 0)
        {
            return false;
        }

        var recipients = await db.EventRsvps
            .Where(rsvp => rsvp.EventId == eventId
                && rsvp.Status != RsvpStatus.Declined
                && db.SpaceMembers.Any(member => member.SpaceId == spaceId && member.UserId == rsvp.UserId))
            .Select(rsvp => rsvp.UserId)
            .ToListAsync(cancellationToken);
        if (recipients.Count > 0)
        {
            var spaceName = await db.Spaces.Where(space => space.Id == spaceId).Select(space => space.Name).FirstAsync(cancellationToken);
            db.Notifications.AddRange(await NotificationPlanner.BuildAsync(
                db, recipients, EventRules.Types.Reminder, new EventNotificationPayload(eventId, title, startsAt, timeZone, spaceName, hoursBefore), spaceId, now, cancellationToken));
            await db.SaveChangesAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return true;
    }
}

[DisallowConcurrentExecution]
public sealed class EventReminderJob(IServiceScopeFactory scopes, IConfiguration configuration) : IJob
{
    public static readonly JobKey Key = new("event-reminders");

    public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken)
    {
        if (!configuration.GetValue("Events:RemindersEnabled", true))
        {
            return;
        }

        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<EventReminderService>().SendDueRemindersAsync(cancellationToken);
    }
}
