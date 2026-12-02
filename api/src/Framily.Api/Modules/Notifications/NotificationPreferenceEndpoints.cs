using System.Security.Claims;
using System.Threading.RateLimiting;
using Framily.Api.Modules.Calendar.Sync;
using Framily.Api.Shared.Notifications;
using Framily.Api.Shared.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Framily.Api.Modules.Notifications;

public sealed record ChannelPatch(bool? InApp, bool? Email, bool? Push);

public sealed record UpdateNotificationPreferencesRequest(
    Dictionary<string, ChannelPatch>? Categories,
    List<Guid>? MutedSpaceIds,
    QuietHoursSettings? QuietHours);

public sealed record NotificationPreferencesView(
    Dictionary<string, ChannelSettings> Categories,
    List<Guid> MutedSpaceIds,
    QuietHoursSettings QuietHours,
    bool PushAvailable);

public sealed record PushKeys(string? P256dh, string? Auth);

public sealed record RegisterPushSubscriptionRequest(string? Endpoint, PushKeys? Keys, string? Label);

public sealed record PushSubscriptionView(Guid Id, string? Label, DateTimeOffset CreatedAt, DateTimeOffset? LastSuccessAt);

public sealed record PublicKeyView(string PublicKey);

public sealed record PushTestResult(bool Delivered);

public static class NotificationPreferenceRules
{
    public const string TestRateLimitPolicy = "push-test";
    public const int MaxSubscriptionsPerUser = 10;
    public const int MaxLabelLength = 80;
    public const int MaxEndpointLength = 1000;
    public const int MaxMutedSpaces = 200;
}

public static class NotificationPreferenceEndpoints
{
    public static void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<PushOptions>(configuration.GetSection("Push"));
        services.AddScoped<PushKeyVault>();
        services.AddScoped<PushDeliveryService>();
        services.AddHttpClient<IWebPushSender, VapidWebPushSender>(client => client.Timeout = TimeSpan.FromSeconds(15))
            .ConfigurePrimaryHttpMessageHandler(PublicNetworkGuard.CreateHandler);
        services.AddRateLimiter(options => options.AddPolicy(NotificationPreferenceRules.TestRateLimitPolicy, context =>
        {
            var limit = context.RequestServices.GetRequiredService<IConfiguration>().GetValue("Push:TestsPerMinute", 3);
            var key = context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            return RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = Math.Max(1, limit),
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
            });
        }));
    }

    public static void Map(IEndpointRouteBuilder app)
    {
        var me = app.MapGroup("/api/me").RequireAuthorization();
        me.MapGet("/notification-preferences", GetPreferencesAsync);
        me.MapPut("/notification-preferences", UpdatePreferencesAsync);
        me.MapPost("/push-subscriptions", RegisterAsync);
        me.MapGet("/push-subscriptions", ListAsync);
        me.MapDelete("/push-subscriptions/{id:guid}", DeleteAsync);
        me.MapPost("/push-subscriptions/{id:guid}/test", TestAsync).RequireRateLimiting(NotificationPreferenceRules.TestRateLimitPolicy);
        app.MapGet("/api/push/public-key", PublicKeyAsync).RequireAuthorization();
    }

    private static Guid CurrentUserId(HttpContext http) => Guid.Parse(http.User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    private static IResult Invalid(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });

    private static IResult Coded(int status, string code, string detail) =>
        Results.Problem(detail, statusCode: status, title: code, extensions: new Dictionary<string, object?> { ["code"] = code });

    private static async Task<List<Guid>> CurrentMutedSpacesAsync(FramilyDbContext db, Guid userId, IEnumerable<Guid> muted, CancellationToken cancellationToken)
    {
        var ids = muted.ToList();
        return ids.Count == 0
            ? []
            : await db.SpaceMembers.AsNoTracking().Where(member => member.UserId == userId && ids.Contains(member.SpaceId)).Select(member => member.SpaceId).ToListAsync(cancellationToken);
    }

    private static async Task<NotificationPreferencesView> ViewAsync(FramilyDbContext db, Guid userId, IOptions<PushOptions> push, CancellationToken cancellationToken)
    {
        var settings = await NotificationPreferenceStore.LoadAsync(db, userId, cancellationToken);
        var muted = await CurrentMutedSpacesAsync(db, userId, settings.MutedSpaceIds, cancellationToken);
        return new NotificationPreferencesView(settings.Categories, muted, settings.QuietHours, push.Value.IsAvailable);
    }

    private static async Task<IResult> GetPreferencesAsync(HttpContext http, FramilyDbContext db, IOptions<PushOptions> push, CancellationToken ct) =>
        Results.Ok(await ViewAsync(db, CurrentUserId(http), push, ct));

    private static async Task<IResult> UpdatePreferencesAsync(
        UpdateNotificationPreferencesRequest request, HttpContext http, FramilyDbContext db, IOptions<PushOptions> push, TimeProvider clock, CancellationToken ct)
    {
        var userId = CurrentUserId(http);
        var current = await NotificationPreferenceStore.LoadAsync(db, userId, ct);
        var categories = new Dictionary<string, ChannelSettings>(current.Categories);
        foreach (var (name, patch) in request.Categories ?? [])
        {
            if (!NotificationCategories.All.Contains(name))
            {
                return Invalid($"categories.{name}", "This notification category does not exist.");
            }

            var channels = categories[name];
            channels = channels with { InApp = patch?.InApp ?? channels.InApp, Email = patch?.Email ?? channels.Email, Push = patch?.Push ?? channels.Push };
            if (name == NotificationCategories.System && !channels.InApp)
            {
                return Invalid("categories.system.inApp", "In-app notifications about your account cannot be turned off.");
            }

            categories[name] = channels;
        }

        var muted = current.MutedSpaceIds;
        if (request.MutedSpaceIds is { } requested)
        {
            var distinct = requested.Distinct().ToList();
            if (distinct.Count > NotificationPreferenceRules.MaxMutedSpaces)
            {
                return Invalid("mutedSpaceIds", "Too many spaces are muted.");
            }

            var allowed = await CurrentMutedSpacesAsync(db, userId, distinct, ct);
            if (allowed.Count != distinct.Count)
            {
                return Invalid("mutedSpaceIds", "You can only mute spaces you are a member of.");
            }

            muted = distinct;
        }

        var quiet = current.QuietHours;
        if (request.QuietHours is { } requestedQuiet)
        {
            if (!QuietHoursSettings.TryParseTime(requestedQuiet.Start, out var start))
            {
                return Invalid("quietHours.start", "Start must be a time like 22:00.");
            }

            if (!QuietHoursSettings.TryParseTime(requestedQuiet.End, out var end))
            {
                return Invalid("quietHours.end", "End must be a time like 07:00.");
            }

            if (!QuietHoursSettings.TryFindZone(requestedQuiet.TimeZone, out _))
            {
                return Invalid("quietHours.timeZone", "Time zone is not a known IANA time zone.");
            }

            if (requestedQuiet.Enabled && start == end)
            {
                return Invalid("quietHours.end", "End must differ from start.");
            }

            quiet = requestedQuiet with { Start = start.ToString("HH:mm"), End = end.ToString("HH:mm") };
        }

        await NotificationPreferenceStore.SaveAsync(db, userId, new NotificationSettings(categories, muted, quiet), clock.GetUtcNow(), ct);
        return Results.Ok(await ViewAsync(db, userId, push, ct));
    }

    private static IResult PublicKeyAsync(IOptions<PushOptions> push)
    {
        using var credentials = VapidCredentials.TryCreate(push.Value.Vapid);
        return credentials is null
            ? Coded(StatusCodes.Status404NotFound, "push_unavailable", "Push notifications are not configured on this server.")
            : Results.Ok(new PublicKeyView(credentials.PublicKey));
    }

    private static async Task<IResult> RegisterAsync(
        RegisterPushSubscriptionRequest request, HttpContext http, FramilyDbContext db, PushKeyVault vault, IOptions<PushOptions> push, TimeProvider clock, CancellationToken ct)
    {
        if (!push.Value.IsAvailable)
        {
            return Coded(StatusCodes.Status409Conflict, "push_unavailable", "Push notifications are not configured on this server.");
        }

        var endpoint = request.Endpoint?.Trim();
        if (string.IsNullOrEmpty(endpoint) || endpoint.Length > NotificationPreferenceRules.MaxEndpointLength
            || !Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || !PublicNetworkGuard.IsAllowedUrl(uri))
        {
            return Invalid("endpoint", "Endpoint must be an https push service address.");
        }

        if (!WebPushCrypto.IsValidKeys(request.Keys?.P256dh, request.Keys?.Auth))
        {
            return Invalid("keys", "The subscription keys are not valid.");
        }

        var label = request.Label?.Trim();
        if (label is { Length: > NotificationPreferenceRules.MaxLabelLength })
        {
            return Invalid("label", $"Label may be at most {NotificationPreferenceRules.MaxLabelLength} characters.");
        }

        var userId = CurrentUserId(http);
        var now = clock.GetUtcNow();
        var existing = await db.PushSubscriptions.FirstOrDefaultAsync(subscription => subscription.Endpoint == endpoint, ct);
        var ownCount = await db.PushSubscriptions.CountAsync(subscription => subscription.UserId == userId, ct);
        if ((existing is null || existing.UserId != userId) && ownCount >= NotificationPreferenceRules.MaxSubscriptionsPerUser)
        {
            return Coded(StatusCodes.Status400BadRequest, "push_limit", $"You can register at most {NotificationPreferenceRules.MaxSubscriptionsPerUser} devices.");
        }

        if (existing is not null && existing.UserId != userId)
        {
            var previousId = existing.Id;
            db.Entry(existing).State = EntityState.Detached;
            await db.PushSubscriptions.Where(subscription => subscription.Id == previousId).ExecuteDeleteAsync(ct);
            existing = null;
        }

        PushSubscription subscription;
        if (existing is null)
        {
            subscription = new PushSubscription
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                Endpoint = endpoint,
                P256dhProtected = vault.Protect(request.Keys!.P256dh!.Trim()),
                AuthProtected = vault.Protect(request.Keys.Auth!.Trim()),
                Label = string.IsNullOrEmpty(label) ? null : label,
                CreatedAt = now,
            };
            db.PushSubscriptions.Add(subscription);
        }
        else
        {
            subscription = existing;
            subscription.P256dhProtected = vault.Protect(request.Keys!.P256dh!.Trim());
            subscription.AuthProtected = vault.Protect(request.Keys.Auth!.Trim());
            subscription.Label = string.IsNullOrEmpty(label) ? subscription.Label : label;
            subscription.FailureCount = 0;
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            return Coded(StatusCodes.Status409Conflict, "push_conflict", "This device was registered at the same time. Try again.");
        }

        if (ownCount == 0)
        {
            await NotificationPreferenceStore.EnablePushForFirstDeviceAsync(db, userId, now, ct);
        }

        return Results.Created($"/api/me/push-subscriptions/{subscription.Id}", ToView(subscription));
    }

    private static PushSubscriptionView ToView(PushSubscription subscription) =>
        new(subscription.Id, subscription.Label, subscription.CreatedAt, subscription.LastSuccessAt);

    private static async Task<IResult> ListAsync(HttpContext http, FramilyDbContext db, CancellationToken ct)
    {
        var userId = CurrentUserId(http);
        var rows = await db.PushSubscriptions.AsNoTracking()
            .Where(subscription => subscription.UserId == userId)
            .OrderBy(subscription => subscription.CreatedAt)
            .Select(subscription => new PushSubscriptionView(subscription.Id, subscription.Label, subscription.CreatedAt, subscription.LastSuccessAt))
            .ToListAsync(ct);
        return Results.Ok(rows);
    }

    private static IResult NotFound() => Coded(StatusCodes.Status404NotFound, "not_found", "This device does not exist.");

    private static async Task<IResult> DeleteAsync(Guid id, HttpContext http, FramilyDbContext db, CancellationToken ct)
    {
        var userId = CurrentUserId(http);
        var deleted = await db.PushSubscriptions.Where(subscription => subscription.Id == id && subscription.UserId == userId).ExecuteDeleteAsync(ct);
        return deleted == 0 ? NotFound() : Results.NoContent();
    }

    private static async Task<IResult> TestAsync(Guid id, HttpContext http, FramilyDbContext db, PushDeliveryService delivery, CancellationToken ct)
    {
        var userId = CurrentUserId(http);
        var subscription = await db.PushSubscriptions.AsNoTracking().FirstOrDefaultAsync(row => row.Id == id && row.UserId == userId, ct);
        if (subscription is null)
        {
            return NotFound();
        }

        var locale = await db.Users.AsNoTracking().Where(user => user.Id == userId).Select(user => user.Locale).FirstAsync(ct);
        var outcome = await delivery.SendTestAsync(subscription, locale, ct);
        return outcome switch
        {
            PushOutcome.Delivered => Results.Ok(new PushTestResult(true)),
            PushOutcome.Gone => Coded(StatusCodes.Status409Conflict, "push_subscription_gone", "This device is no longer registered with its push service and was removed."),
            _ => Coded(StatusCodes.Status502BadGateway, "push_failed", "The push service did not accept the message. Try again later."),
        };
    }
}
