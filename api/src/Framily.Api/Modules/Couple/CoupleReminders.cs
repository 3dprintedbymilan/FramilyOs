using Framily.Api.Modules.Calendar;
using Framily.Api.Modules.Spaces;
using Framily.Api.Shared.Notifications;
using Framily.Api.Shared.Persistence;
using Microsoft.EntityFrameworkCore;
using Quartz;

namespace Framily.Api.Modules.Couple;

public sealed class CoupleReminderService(FramilyDbContext db, TimeProvider clock, ILogger<CoupleReminderService> logger)
{
    public Task<int> SendDueRemindersAsync(CancellationToken cancellationToken) =>
        SendDueRemindersAsync(CalendarDates.Today(clock), cancellationToken);

    public async Task<int> SendDueRemindersAsync(DateOnly today, CancellationToken cancellationToken)
    {
        var couples = await (
                from info in db.CoupleInfos.AsNoTracking()
                join space in db.Spaces.AsNoTracking() on info.SpaceId equals space.Id
                where info.StartDate != null && space.ArchivedAt == null && space.Type == SpaceType.Couple
                select new { info.SpaceId, SpaceName = space.Name, Start = info.StartDate!.Value })
            .ToListAsync(cancellationToken);
        var disabled = await db.SpaceModuleSettings
            .AsNoTracking()
            .Where(setting => setting.Key == CoupleRules.ModuleKey && !setting.Enabled)
            .Select(setting => setting.SpaceId)
            .ToListAsync(cancellationToken);

        var sent = 0;
        foreach (var couple in couples.Where(couple => !disabled.Contains(couple.SpaceId)))
        {
            var milestones = CoupleMilestones.All(couple.Start, today)
                .Where(milestone => milestone.Key.StartsWith(CoupleMilestones.DayKeyPrefix, StringComparison.Ordinal))
                .ToList();
            foreach (var daysBefore in CoupleRules.MilestoneReminderDays)
            {
                var occurrence = today.AddDays(daysBefore);
                foreach (var milestone in milestones.Where(milestone => milestone.Date == occurrence))
                {
                    try
                    {
                        sent += await SendAsync(couple.SpaceId, couple.SpaceName, milestone, daysBefore, cancellationToken);
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        db.ChangeTracker.Clear();
                        logger.LogError(exception, "Could not send the milestone reminder of space {SpaceId}", couple.SpaceId);
                    }
                }
            }
        }

        return sent;
    }

    private async Task<int> SendAsync(Guid spaceId, string spaceName, MilestoneView milestone, int daysBefore, CancellationToken cancellationToken)
    {
        var recipients = await db.SpaceMembers
            .AsNoTracking()
            .Where(member => member.SpaceId == spaceId)
            .Select(member => member.UserId)
            .ToListAsync(cancellationToken);
        var already = await db.CalendarReminderLogs
            .AsNoTracking()
            .Where(log => log.Kind == CoupleRules.MilestoneReminderKind
                && log.TargetId == spaceId
                && log.SpaceId == spaceId
                && log.OccursOn == milestone.Date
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
            Kind = CoupleRules.MilestoneReminderKind,
            TargetId = spaceId,
            SpaceId = spaceId,
            OccursOn = milestone.Date,
            DaysBefore = daysBefore,
            RecipientId = recipient,
            SentAt = now,
        }));
        var payload = new CoupleMilestonePayload(spaceId, spaceName, milestone.Label, daysBefore, CalendarQueries.FormatDay(milestone.Date));
        try
        {
            db.Notifications.AddRange(await NotificationPlanner.BuildAsync(db, pending, CoupleRules.Types.MilestoneUpcoming, payload, spaceId, now, cancellationToken));
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception)
        {
            db.ChangeTracker.Clear();
            logger.LogWarning(exception, "The milestone reminder of space {SpaceId} was already being sent", spaceId);
            return 0;
        }

        return pending.Count;
    }
}

[DisallowConcurrentExecution]
public sealed class CoupleReminderJob(IServiceScopeFactory scopes, IConfiguration configuration, ILogger<CoupleReminderJob> logger) : IJob
{
    public static readonly JobKey Key = new("couple-reminders");

    public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken)
    {
        if (!configuration.GetValue("Calendar:RemindersEnabled", true))
        {
            return;
        }

        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<CoupleReminderService>().SendDueRemindersAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "The couple reminder job failed");
        }
    }
}
