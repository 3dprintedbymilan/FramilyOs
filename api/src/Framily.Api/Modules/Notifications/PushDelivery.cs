using System.Text.Json;
using Framily.Api.Modules.Accounts;
using Framily.Api.Shared.Notifications;
using Framily.Api.Shared.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Quartz;

namespace Framily.Api.Modules.Notifications;

public sealed class PushKeyVault(IDataProtectionProvider protection)
{
    private readonly IDataProtector protector = protection.CreateProtector("Framily.Push.Keys.v1");

    public string Protect(string value) => protector.Protect(value);

    public string? TryUnprotect(string value)
    {
        try
        {
            return protector.Unprotect(value);
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return null;
        }
    }
}

public static class PushPayloadBuilder
{
    public static byte[] Build(string title, string body, string url, string tag, string type)
    {
        var limit = WebPushCrypto.MaxPayloadBytes;
        var bytes = Serialize(title, body, url, tag, type);
        while (bytes.Length > limit && body.Length > 1)
        {
            body = body[..Math.Max(1, body.Length - Math.Max(8, (bytes.Length - limit) / 2))];
            bytes = Serialize(title, body, url, tag, type);
        }

        return bytes.Length <= limit ? bytes : Serialize(title[..Math.Min(title.Length, 80)], "", "/notifications", tag, type);
    }

    public static byte[] ForNotification(string locale, Notification notification, string webBaseUrl)
    {
        var (subject, line, link) = NotificationEmailTemplates.BuildText(locale, notification.Type, notification.SpaceId, notification.PayloadJson, webBaseUrl);
        var path = Uri.TryCreate(link, UriKind.Absolute, out var absolute) ? absolute.PathAndQuery : "/notifications";
        return Build(subject, line.Replace('\n', ' '), path, notification.Id.ToString(), notification.Type);
    }

    public static byte[] ForTest(string locale) => Build(
        "Framily",
        locale == "nl" ? "Dit is een testmelding. Pushmeldingen werken op dit apparaat." : "This is a test notification. Push works on this device.",
        "/notifications",
        "framily-test",
        "push.test");

    private static byte[] Serialize(string title, string body, string url, string tag, string type) =>
        JsonSerializer.SerializeToUtf8Bytes(new { title, body, url, tag, type }, JsonSerializerOptions.Web);
}

public sealed class PushDeliveryService(
    FramilyDbContext db,
    IWebPushSender sender,
    PushKeyVault vault,
    IOptions<AccountsOptions> accounts,
    IOptions<PushOptions> push,
    TimeProvider clock,
    ILogger<PushDeliveryService> logger)
{
    public const int MaxAttempts = 3;
    public const int BackoffSecondsPerAttempt = 30;
    public const int MaxBatch = 200;
    public const int MaxFailures = 10;
    public static readonly TimeSpan MaxAge = TimeSpan.FromHours(1);

    public async Task<int> SendPendingAsync(CancellationToken cancellationToken)
    {
        if (!push.Value.IsAvailable)
        {
            return 0;
        }

        var now = clock.GetUtcNow();
        var since = now - MaxAge;
        List<Candidate> candidates;
        try
        {
            candidates = await (
                from notification in db.Notifications.AsNoTracking()
                join user in db.Users.AsNoTracking() on notification.UserId equals user.Id
                where notification.PushRequested
                    && notification.PushSentAt == null
                    && notification.PushAttempts < MaxAttempts
                    && notification.CreatedAt >= since
                    && (notification.SpaceId == null
                        || db.SpaceMembers.Any(member => member.SpaceId == notification.SpaceId && member.UserId == notification.UserId))
                orderby notification.CreatedAt
                select new Candidate(notification, user.Locale))
                .Take(MaxBatch)
                .ToListAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "Could not load the pending push notifications");
            return 0;
        }

        var handled = 0;
        foreach (var candidate in candidates)
        {
            var notification = candidate.Notification;
            if (notification.PushLastAttemptAt is { } last && last + TimeSpan.FromSeconds(notification.PushAttempts * BackoffSecondsPerAttempt) > now)
            {
                continue;
            }

            try
            {
                if (await DeliverAsync(candidate, now, cancellationToken))
                {
                    handled++;
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogError(exception, "Could not deliver the push of notification {NotificationId}", notification.Id);
            }
        }

        return handled;
    }

    public async Task<PushOutcome> SendTestAsync(PushSubscription subscription, string locale, CancellationToken cancellationToken)
    {
        var outcome = await SendToAsync(subscription, PushPayloadBuilder.ForTest(locale), cancellationToken);
        await RecordAsync(subscription.Id, outcome, clock.GetUtcNow(), cancellationToken);
        return outcome;
    }

    private async Task<bool> DeliverAsync(Candidate candidate, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var notification = candidate.Notification;
        var claimed = await db.Notifications
            .Where(row => row.Id == notification.Id && row.PushSentAt == null && row.PushAttempts == notification.PushAttempts)
            .ExecuteUpdateAsync(set => set
                .SetProperty(row => row.PushAttempts, notification.PushAttempts + 1)
                .SetProperty(row => row.PushLastAttemptAt, now), cancellationToken);
        if (claimed == 0)
        {
            return false;
        }

        var subscriptions = await db.PushSubscriptions.AsNoTracking().Where(subscription => subscription.UserId == notification.UserId).ToListAsync(cancellationToken);
        if (subscriptions.Count == 0)
        {
            await db.Notifications.Where(row => row.Id == notification.Id).ExecuteUpdateAsync(set => set.SetProperty(row => row.PushRequested, false), cancellationToken);
            return false;
        }

        var payload = PushPayloadBuilder.ForNotification(candidate.Locale, notification, accounts.Value.WebBaseUrl);
        var delivered = false;
        var retry = false;
        foreach (var subscription in subscriptions)
        {
            PushOutcome outcome;
            try
            {
                outcome = await SendToAsync(subscription, payload, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogError(exception, "Sending a push to device {SubscriptionId} failed unexpectedly", subscription.Id);
                outcome = PushOutcome.Retry;
            }

            delivered |= outcome == PushOutcome.Delivered;
            retry |= outcome == PushOutcome.Retry;
            await RecordAsync(subscription.Id, outcome, now, cancellationToken);
        }

        if (delivered || !retry || notification.PushAttempts + 1 >= MaxAttempts)
        {
            await db.Notifications.Where(row => row.Id == notification.Id).ExecuteUpdateAsync(set => set
                .SetProperty(row => row.PushSentAt, delivered ? now : (DateTimeOffset?)null)
                .SetProperty(row => row.PushRequested, delivered), cancellationToken);
        }

        return delivered;
    }

    private async Task<PushOutcome> SendToAsync(PushSubscription subscription, byte[] payload, CancellationToken cancellationToken)
    {
        var p256dh = vault.TryUnprotect(subscription.P256dhProtected);
        var auth = vault.TryUnprotect(subscription.AuthProtected);
        if (p256dh is null || auth is null)
        {
            return PushOutcome.Gone;
        }

        return await sender.SendAsync(new PushTarget(subscription.Endpoint, p256dh, auth), payload, cancellationToken);
    }

    private async Task RecordAsync(Guid subscriptionId, PushOutcome outcome, DateTimeOffset now, CancellationToken cancellationToken)
    {
        switch (outcome)
        {
            case PushOutcome.Delivered:
                await db.PushSubscriptions.Where(row => row.Id == subscriptionId)
                    .ExecuteUpdateAsync(set => set.SetProperty(row => row.LastSuccessAt, now).SetProperty(row => row.FailureCount, 0), cancellationToken);
                break;
            case PushOutcome.Gone:
                await db.PushSubscriptions.Where(row => row.Id == subscriptionId).ExecuteDeleteAsync(cancellationToken);
                break;
            default:
                await db.PushSubscriptions.Where(row => row.Id == subscriptionId)
                    .ExecuteUpdateAsync(set => set.SetProperty(row => row.FailureCount, row => row.FailureCount + 1), cancellationToken);
                await db.PushSubscriptions.Where(row => row.Id == subscriptionId && row.FailureCount >= MaxFailures).ExecuteDeleteAsync(cancellationToken);
                break;
        }
    }

    private sealed record Candidate(Notification Notification, string Locale);
}

[DisallowConcurrentExecution]
public sealed class PushDeliveryJob(IServiceScopeFactory scopes, IConfiguration configuration, ILogger<PushDeliveryJob> logger) : IJob
{
    public static readonly JobKey Key = new("push-delivery");

    public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken)
    {
        if (!configuration.GetValue("Push:Enabled", true))
        {
            return;
        }

        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<PushDeliveryService>().SendPendingAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "The push delivery job failed");
        }
    }
}
