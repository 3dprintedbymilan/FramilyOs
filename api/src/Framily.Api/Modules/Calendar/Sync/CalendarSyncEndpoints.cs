using System.Globalization;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Framily.Api.Modules.Spaces;
using Framily.Api.Shared.Audit;
using Framily.Api.Shared.Persistence;
using Framily.Api.Shared.Web;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using System.Text.Json;

namespace Framily.Api.Modules.Calendar.Sync;

public static class CalendarSyncEndpoints
{
    public static void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<CalendarSyncOptions>(configuration.GetSection("CalendarSync"));
        services.AddScoped<ICalendarProviders, CalendarProviders>();
        services.AddHttpClient<GoogleCalendarProvider>(client => client.Timeout = TimeSpan.FromSeconds(30));
        services.AddHttpClient<MicrosoftCalendarProvider>(client => client.Timeout = TimeSpan.FromSeconds(30));
        services.AddTransient<ICalendarProvider>(provider => provider.GetRequiredService<GoogleCalendarProvider>());
        services.AddTransient<ICalendarProvider>(provider => provider.GetRequiredService<MicrosoftCalendarProvider>());
        services.AddHttpClient<IcsLinkFetcher>().ConfigurePrimaryHttpMessageHandler(PublicNetworkGuard.CreateHandler);
        services.AddHttpClient<ICloudCalendarProvider>(client => client.Timeout = TimeSpan.FromSeconds(30)).ConfigurePrimaryHttpMessageHandler(PublicNetworkGuard.CreateHandler);
        services.AddTransient<IcsLinkProvider>();
        services.AddTransient<ICalendarProvider>(provider => provider.GetRequiredService<ICloudCalendarProvider>());
        services.AddTransient<ICalendarProvider>(provider => provider.GetRequiredService<IcsLinkProvider>());
        services.AddScoped<CalendarTokenVault>();
        services.AddScoped<CalendarSyncPlanner>();
        services.AddScoped<CalendarSyncService>();
        services.AddScoped<CalendarConnectionService>();
        services.AddRateLimiter(options =>
        {
            options.AddPolicy(CalendarSyncRules.SyncRateLimitPolicy, context =>
            {
                var limit = context.RequestServices.GetRequiredService<IOptions<CalendarSyncOptions>>().Value.SyncNowPerMinute;
                var key = context.Request.RouteValues["id"]?.ToString() ?? context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
                return RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = Math.Max(1, limit),
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                });
            });
            options.AddPolicy(CalendarSyncRules.LinkRateLimitPolicy, context =>
            {
                var limit = context.RequestServices.GetRequiredService<IConfiguration>().GetValue("CalendarSync:LinkRequestsPerMinute", 10);
                var key = context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
                return RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = Math.Max(1, limit),
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                });
            });
            options.AddPolicy(CalendarSyncRules.CallbackRateLimitPolicy, context =>
            {
                var limit = context.RequestServices.GetRequiredService<IConfiguration>().GetValue("CalendarSync:CallbackRequestsPerMinute", 30);
                return RateLimitPartition.GetFixedWindowLimiter(context.Connection.RemoteIpAddress?.ToString() ?? "unknown", _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = Math.Max(1, limit),
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                });
            });
        });
    }

    public static void MapConnections(RouteGroupBuilder routes)
    {
        routes.MapGet("/connections/{provider}/callback", CallbackAsync).RequireRateLimiting(CalendarSyncRules.CallbackRateLimitPolicy);
        var connections = routes.MapGroup("/connections").RequireAuthorization();
        connections.MapGet("", ListAsync);
        connections.MapPost("/{provider}/start", StartAsync);
        connections.MapGet("/{id:guid}/calendars", CalendarsAsync);
        connections.MapPost("/icloud", ConnectICloudAsync).RequireRateLimiting(CalendarSyncRules.LinkRateLimitPolicy);
        connections.MapPost("/ics", ConnectIcsAsync).RequireRateLimiting(CalendarSyncRules.LinkRateLimitPolicy);
        connections.MapPut("/{id:guid}", UpdateAsync);
        connections.MapDelete("/{id:guid}", DisconnectAsync);
        connections.MapPost("/{id:guid}/sync", SyncNowAsync).RequireRateLimiting(CalendarSyncRules.SyncRateLimitPolicy);
    }

    public static void MapMe(RouteGroupBuilder me) => me.MapGet("/calendar/busy", BusyAsync);

    private static Guid CurrentUserId(HttpContext http) => Guid.Parse(http.User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    private static async Task<IResult> ListAsync(HttpContext http, CalendarConnectionService service, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        return Results.Ok(await service.ListAsync(CurrentUserId(http), ct));
    }

    private static async Task<IResult> StartAsync(string provider, bool? showBusy, HttpContext http, CalendarConnectionService service, CancellationToken ct)
    {
        if (service.AvailableProvider(provider) is not { } client)
        {
            return SpaceProblems.Problem(StatusCodes.Status404NotFound, "provider_unavailable", "This calendar provider is not available.");
        }

        http.Response.Headers.CacheControl = "no-store";
        return Results.Ok(new CalendarAuthorizeResponse(await service.StartAsync(CurrentUserId(http), client, showBusy ?? false, ct)));
    }

    private static async Task<IResult> CallbackAsync(
        string provider, string? code, string? state, string? error, HttpContext http, CalendarConnectionService service, CancellationToken ct)
    {
        Guid? userId = http.User.Identity?.IsAuthenticated == true && Guid.TryParse(http.User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;
        var connected = error is null && await service.CompleteAsync(userId, provider, code, state, ct);
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers["Referrer-Policy"] = "no-referrer";
        return Results.Redirect(connected ? "/profile?calendar=connected" : "/profile?calendar=error");
    }

    private static async Task<IResult> UpdateAsync(
        Guid id, CalendarConnectionRequest request, HttpContext http, FramilyDbContext db, CalendarConnectionService service, IAuditLog audit, CancellationToken ct)
    {
        var userId = CurrentUserId(http);
        var row = await db.CalendarConnections.FirstOrDefaultAsync(item => item.Id == id && item.UserId == userId, ct);
        if (row is null)
        {
            return SpaceProblems.NotFound();
        }

        if (request.ShowBusy == true && !row.BusyGranted)
        {
            return SpaceProblems.Problem(StatusCodes.Status409Conflict, "busy_scope_missing", "Reconnect this calendar and allow busy times to turn this on.");
        }

        var requestedTarget = !request.TargetCalendarIdSent ? null : string.IsNullOrEmpty(request.TargetCalendarId) ? row.DedicatedCalendarId : request.TargetCalendarId;
        var targetChanged = requestedTarget is not null && requestedTarget != row.ExternalCalendarId;
        var targetIsOwn = requestedTarget == row.DedicatedCalendarId;
        var ids = request.ImportCalendarIds?.Distinct(StringComparer.Ordinal).ToArray();
        if (ids is { Length: > CalendarSyncRules.MaxImportCalendars } || ids?.Any(item => string.IsNullOrEmpty(item) || item.Length > 512) == true)
        {
            return ValidationFailure.Single("importCalendarIds", "Pick at most 50 calendars.", "invalid_calendars");
        }

        if ((targetChanged && !targetIsOwn) || ids is { Length: > 0 })
        {
            if (row.Status == CalendarSyncRules.ConnectionNeedsReauth)
            {
                return SpaceProblems.Problem(StatusCodes.Status409Conflict, "reauth_required", "Reconnect this calendar before changing which calendars are used.");
            }

            IReadOnlyList<CalendarListItem> calendars;
            try
            {
                calendars = await service.CalendarsAsync(row, ct);
            }
            catch (ProviderException exception)
            {
                return await CalendarFailureAsync(row, exception, service, ct);
            }

            var failure = new ValidationFailure();
            if (targetChanged && !targetIsOwn && calendars.FirstOrDefault(item => item.Id == requestedTarget) is not { Writable: true })
            {
                failure.Add("targetCalendarId", "Pick a calendar that you can add events to.", "calendar_not_writable");
            }

            if (ids is not null && ids.Any(item => calendars.All(calendar => calendar.Id != item)))
            {
                failure.Add("importCalendarIds", "One of these calendars was not found in the account.", "unknown_calendar");
            }

            if (failure.Any)
            {
                return failure.ToResult();
            }
        }

        var importChanged = ids is not null || (request.ImportEvents is { } flag && flag != row.ImportEvents);
        var scopeChanged = (request.SyncEvents ?? row.SyncEvents) != row.SyncEvents || (request.SyncDates ?? row.SyncDates) != row.SyncDates;
        row.SyncEvents = request.SyncEvents ?? row.SyncEvents;
        row.SyncDates = request.SyncDates ?? row.SyncDates;
        row.ShowBusy = request.ShowBusy ?? row.ShowBusy;
        row.ImportEvents = request.ImportEvents ?? row.ImportEvents;
        if (ids is not null)
        {
            row.ImportCalendarIds = ids;
        }

        if (targetChanged)
        {
            row.ExternalCalendarId = requestedTarget!;
            row.DeltaToken = null;
        }

        if (importChanged)
        {
            row.ImportedAt = null;
        }

        row.NextAttemptAt = scopeChanged || targetChanged || importChanged ? null : row.NextAttemptAt;
        await db.SaveChangesAsync(ct);
        if (importChanged)
        {
            var kept = row.ImportEvents ? row.ImportCalendarIds : Array.Empty<string>();
            await db.ExternalEvents.Where(item => item.ConnectionId == row.Id && !kept.Contains(item.CalendarId)).ExecuteDeleteAsync(ct);
        }

        await audit.RecordAsync(
            new AuditRecord("calendar.connection.updated", userId, null, "CalendarConnection", row.Id.ToString(),
                JsonSerializer.Serialize(new { row.SyncEvents, row.SyncDates, row.ShowBusy, row.ImportEvents, importCalendars = row.ImportCalendarIds.Length, targetChanged }, JsonSerializerOptions.Web)),
            ct);
        if ((scopeChanged || targetChanged || importChanged) && row.Status != CalendarSyncRules.ConnectionNeedsReauth)
        {
            await service.TriggerSyncAsync();
        }

        return Results.Ok(CalendarConnectionService.View(row));
    }

    private static async Task<IResult> CalendarFailureAsync(CalendarConnection row, ProviderException exception, CalendarConnectionService service, CancellationToken ct)
    {
        if (exception.Kind == ProviderFailureKind.Unauthorized)
        {
            await service.MarkNeedsReauthAsync(row, ct);
            return SpaceProblems.Problem(StatusCodes.Status409Conflict, "reauth_required", "Reconnect this calendar to continue.");
        }

        return SpaceProblems.Problem(StatusCodes.Status502BadGateway, "provider_unreachable", "The calendar provider could not be reached. Try again later.");
    }

    private static async Task<IResult> CalendarsAsync(Guid id, HttpContext http, FramilyDbContext db, CalendarConnectionService service, CancellationToken ct)
    {
        var userId = CurrentUserId(http);
        var row = await db.CalendarConnections.FirstOrDefaultAsync(item => item.Id == id && item.UserId == userId, ct);
        if (row is null)
        {
            return SpaceProblems.NotFound();
        }

        if (row.Status == CalendarSyncRules.ConnectionNeedsReauth)
        {
            return SpaceProblems.Problem(StatusCodes.Status409Conflict, "reauth_required", "Reconnect this calendar before listing its calendars.");
        }

        http.Response.Headers.CacheControl = "no-store";
        try
        {
            return Results.Ok(new CalendarListResponse(await service.CalendarsAsync(row, ct)));
        }
        catch (ProviderException exception)
        {
            return await CalendarFailureAsync(row, exception, service, ct);
        }
    }

    private static IResult ConnectFailure(ProviderException exception, string field)
    {
        var message = field == "url"
            ? "This link could not be read as a calendar. Check that it is a public https calendar link."
            : "Apple did not accept these details. Use an app-specific password from appleid.apple.com.";
        return exception.Kind switch
        {
            ProviderFailureKind.Unauthorized => ValidationFailure.Single(field, message, "invalid_credentials"),
            ProviderFailureKind.Rejected or ProviderFailureKind.NotFound => ValidationFailure.Single(field, message, field == "url" ? "invalid_url" : "invalid_credentials"),
            _ => SpaceProblems.Problem(StatusCodes.Status502BadGateway, "provider_unreachable", "The calendar provider could not be reached. Try again later."),
        };
    }

    private static async Task<IResult> ConnectICloudAsync(
        ICloudConnectRequest request, HttpContext http, CalendarConnectionService service, CancellationToken ct)
    {
        var failure = new ValidationFailure();
        var appleId = request.AppleId?.Trim();
        var password = request.AppPassword?.Trim();
        if (appleId is null || appleId.Length is < 3 or > 320 || appleId.Contains(':') || appleId.Any(char.IsControl))
        {
            failure.Add("appleId", "Enter the Apple ID you use for iCloud.");
        }

        if (password is null || password.Length is < 8 or > 64 || password.Any(char.IsControl))
        {
            failure.Add("appPassword", "Enter an app-specific password from appleid.apple.com.");
        }

        if (failure.Any)
        {
            return failure.ToResult();
        }

        http.Response.Headers.CacheControl = "no-store";
        try
        {
            var row = await service.ConnectSecretAsync(CurrentUserId(http), service.AvailableProvider(CalendarSyncRules.ICloud)!, ICloudCalendarProvider.Secret(appleId!, password!), null, ct);
            return Results.Created($"/api/calendar/connections/{row.Id}", CalendarConnectionService.View(row));
        }
        catch (ProviderException exception)
        {
            return ConnectFailure(exception, "appPassword");
        }
    }

    private static async Task<IResult> ConnectIcsAsync(
        IcsConnectRequest request, HttpContext http, FramilyDbContext db, CalendarConnectionService service, CancellationToken ct)
    {
        var userId = CurrentUserId(http);
        var failure = new ValidationFailure();
        var url = IcsLinkFetcher.Normalize(request.Url);
        if (url is null)
        {
            failure.Add("url", "Enter a public https (or webcal) link to an .ics calendar.", "invalid_url");
        }

        var name = InputText.Clean(request.Name);
        if (name is null || name.Length > 80 || !InputText.IsStorable(name))
        {
            failure.Add("name", "The name must be 1 to 80 characters.");
        }

        if (failure.Any)
        {
            return failure.ToResult();
        }

        if (await service.HasIcsLinkAsync(userId, url!.AbsoluteUri, ct))
        {
            return SpaceProblems.Problem(StatusCodes.Status409Conflict, "duplicate", "This calendar link is already added.");
        }

        if (await db.CalendarConnections.CountAsync(item => item.UserId == userId && item.Provider == CalendarSyncRules.Ics, ct) >= CalendarSyncRules.MaxIcsLinksPerUser)
        {
            return SpaceProblems.Problem(StatusCodes.Status409Conflict, "limit_reached", $"You can add at most {CalendarSyncRules.MaxIcsLinksPerUser} calendar links.");
        }

        http.Response.Headers.CacheControl = "no-store";
        try
        {
            var row = await service.ConnectSecretAsync(userId, service.AvailableProvider(CalendarSyncRules.Ics)!, url!.AbsoluteUri, name, ct);
            return Results.Created($"/api/calendar/connections/{row.Id}", CalendarConnectionService.View(row));
        }
        catch (ProviderException exception)
        {
            return ConnectFailure(exception, "url");
        }
    }

    private static async Task<IResult> DisconnectAsync(Guid id, HttpContext http, FramilyDbContext db, CalendarConnectionService service, CancellationToken ct)
    {
        var userId = CurrentUserId(http);
        var row = await db.CalendarConnections.FirstOrDefaultAsync(item => item.Id == id && item.UserId == userId, ct);
        if (row is null)
        {
            return SpaceProblems.NotFound();
        }

        await service.DisconnectAsync(row, userId, ct);
        return Results.NoContent();
    }

    private static async Task<IResult> SyncNowAsync(Guid id, HttpContext http, FramilyDbContext db, CalendarConnectionService service, CancellationToken ct)
    {
        var userId = CurrentUserId(http);
        var row = await db.CalendarConnections.FirstOrDefaultAsync(item => item.Id == id && item.UserId == userId, ct);
        if (row is null)
        {
            return SpaceProblems.NotFound();
        }

        if (row.Status == CalendarSyncRules.ConnectionNeedsReauth)
        {
            return SpaceProblems.Problem(StatusCodes.Status409Conflict, "reauth_required", "Reconnect this calendar before syncing.");
        }

        row.NextAttemptAt = null;
        await db.SaveChangesAsync(ct);
        await service.TriggerSyncAsync();
        return Results.Accepted();
    }

    private static bool TryParseBound(string? text, bool endOfDay, out DateTimeOffset value)
    {
        value = default;
        if (text is null)
        {
            return false;
        }

        if (InputText.TryParseDate(text, out var day))
        {
            value = new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).AddDays(endOfDay ? 1 : 0);
            return true;
        }

        if (text.Length <= 40 && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var instant))
        {
            value = instant;
            return true;
        }

        return false;
    }

    private static async Task<IResult> BusyAsync(string? from, string? to, HttpContext http, CalendarConnectionService service, TimeProvider clock, CancellationToken ct)
    {
        var start = clock.GetUtcNow();
        if (from is not null && !TryParseBound(from, false, out start))
        {
            return ValidationFailure.Single("from", "The from value must be a date (YYYY-MM-DD) or an ISO 8601 date and time.");
        }

        var end = start.AddDays(1);
        if (to is not null && !TryParseBound(to, true, out end))
        {
            return ValidationFailure.Single("to", "The to value must be a date (YYYY-MM-DD) or an ISO 8601 date and time.");
        }

        if (end <= start || end - start > TimeSpan.FromDays(CalendarSyncRules.MaxBusyRangeDays))
        {
            return ValidationFailure.Single("to", $"The range must be positive and at most {CalendarSyncRules.MaxBusyRangeDays} days.");
        }

        var busy = await service.BusyAsync(CurrentUserId(http), start, end, ct);
        http.Response.Headers.CacheControl = "no-store";
        return Results.Ok(new CalendarBusyResponse(busy.Select(item => new CalendarBusyItem(CalendarQueries.FormatInstant(item.Start), CalendarQueries.FormatInstant(item.End))).ToList()));
    }
}
