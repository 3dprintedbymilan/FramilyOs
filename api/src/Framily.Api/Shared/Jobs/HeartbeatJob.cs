using Framily.Api.Modules.Calendar;
using Framily.Api.Modules.Calendar.Sync;
using Framily.Api.Modules.Couple;
using Framily.Api.Modules.Events;
using Framily.Api.Modules.Notifications;
using Quartz;

namespace Framily.Api.Shared.Jobs;

[DisallowConcurrentExecution]
public sealed class HeartbeatJob(ILogger<HeartbeatJob> logger) : IJob
{
    public static readonly JobKey Key = new("heartbeat");

    public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken)
    {
        logger.LogInformation("Background job heartbeat at {FiredAt}", context.FireTimeUtc);
        return ValueTask.CompletedTask;
    }
}

public static class JobRegistration
{
    public static IServiceCollection AddFramilyJobs(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddQuartz(quartz =>
        {
            quartz.AddJob<HeartbeatJob>(job => job.WithIdentity(HeartbeatJob.Key));
            quartz.AddTrigger(trigger => trigger
                .ForJob(HeartbeatJob.Key)
                .WithIdentity("heartbeat-trigger")
                .WithSimpleSchedule(schedule => schedule.WithInterval(TimeSpan.FromMinutes(5)).RepeatForever()));
            quartz.AddJob<EventReminderJob>(job => job.WithIdentity(EventReminderJob.Key));
            quartz.AddTrigger(trigger => trigger
                .ForJob(EventReminderJob.Key)
                .WithIdentity("event-reminders-trigger")
                .WithSimpleSchedule(schedule => schedule.WithInterval(TimeSpan.FromMinutes(1)).RepeatForever()));
            quartz.AddJob<NotificationEmailJob>(job => job.WithIdentity(NotificationEmailJob.Key));
            quartz.AddTrigger(trigger => trigger
                .ForJob(NotificationEmailJob.Key)
                .WithIdentity("notification-emails-trigger")
                .WithSimpleSchedule(schedule => schedule.WithInterval(TimeSpan.FromMinutes(1)).RepeatForever()));
            quartz.AddJob<PushDeliveryJob>(job => job.WithIdentity(PushDeliveryJob.Key));
            quartz.AddTrigger(trigger => trigger
                .ForJob(PushDeliveryJob.Key)
                .WithIdentity("push-delivery-trigger")
                .WithSimpleSchedule(schedule => schedule.WithInterval(TimeSpan.FromSeconds(15)).RepeatForever()));
            quartz.AddJob<CalendarReminderJob>(job => job.WithIdentity(CalendarReminderJob.Key));
            quartz.AddTrigger(trigger => trigger
                .ForJob(CalendarReminderJob.Key)
                .WithIdentity("calendar-reminders-trigger")
                .WithCronSchedule(configuration["Calendar:RemindersCron"] ?? "0 0 8 * * ?", cron => cron.InTimeZone(TimeZoneInfo.Utc)));
            quartz.AddTrigger(trigger => trigger
                .ForJob(CalendarReminderJob.Key)
                .WithIdentity("calendar-reminders-startup-trigger")
                .StartAt(DateTimeOffset.UtcNow.AddMinutes(2)));
            quartz.AddJob<CoupleReminderJob>(job => job.WithIdentity(CoupleReminderJob.Key));
            quartz.AddTrigger(trigger => trigger
                .ForJob(CoupleReminderJob.Key)
                .WithIdentity("couple-reminders-trigger")
                .WithCronSchedule(configuration["Calendar:RemindersCron"] ?? "0 0 8 * * ?", cron => cron.InTimeZone(TimeZoneInfo.Utc)));
            quartz.AddTrigger(trigger => trigger
                .ForJob(CoupleReminderJob.Key)
                .WithIdentity("couple-reminders-startup-trigger")
                .StartAt(DateTimeOffset.UtcNow.AddMinutes(3)));
            quartz.AddJob<CalendarSyncJob>(job => job.WithIdentity(CalendarSyncJob.Key).StoreDurably());
            quartz.AddTrigger(trigger => trigger
                .ForJob(CalendarSyncJob.Key)
                .WithIdentity("calendar-sync-trigger")
                .WithSimpleSchedule(schedule => schedule.WithInterval(TimeSpan.FromMinutes(5)).RepeatForever()));
            quartz.AddJob<NotificationRetentionJob>(job => job.WithIdentity(NotificationRetentionJob.Key));
            quartz.AddTrigger(trigger => trigger
                .ForJob(NotificationRetentionJob.Key)
                .WithIdentity("notification-retention-trigger")
                .WithCronSchedule("0 30 3 * * ?", cron => cron.InTimeZone(TimeZoneInfo.Utc)));
        });
        services.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);
        return services;
    }
}
