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
        services.AddScoped<CalendarTokenVault>();
        services.AddScoped<CalendarSyncPlanner>();
        services.AddScoped<CalendarSyncService>();
        services.AddScoped<CalendarConnectionService>();
        services.AddRateLimiter(options =>
        {
            options.AddPolicy(CalendarSyncRules.SyncRateLimitPolicy, context =>
            {
                var limit = context.RequestServices.GetRequiredService<IOptions<CalendarSyncOptions>>().Value.SyncNowPerMinute;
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

        var scopeChanged = (request.SyncEvents ?? row.SyncEvents) != row.SyncEvents || (request.SyncDates ?? row.SyncDates) != row.SyncDates;
        row.SyncEvents = request.SyncEvents ?? row.SyncEvents;
        row.SyncDates = request.SyncDates ?? row.SyncDates;
        row.ShowBusy = request.ShowBusy ?? row.ShowBusy;
        row.NextAttemptAt = scopeChanged ? null : row.NextAttemptAt;
        await db.SaveChangesAsync(ct);
        await audit.RecordAsync(
            new AuditRecord("calendar.connection.updated", userId, null, "CalendarConnection", row.Id.ToString(),
                JsonSerializer.Serialize(new { row.SyncEvents, row.SyncDates, row.ShowBusy }, JsonSerializerOptions.Web)),
            ct);
        if (scopeChanged && row.Status != CalendarSyncRules.ConnectionNeedsReauth)
        {
            await service.TriggerSyncAsync();
        }

        return Results.Ok(CalendarConnectionService.View(row));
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
