using Framily.Api.Modules.Events;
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
    public static IServiceCollection AddFramilyJobs(this IServiceCollection services)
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
        });
        services.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);
        return services;
    }
}
