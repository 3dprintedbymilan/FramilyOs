using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Framily.Api.Modules.Accounts;
using Framily.Api.Shared.Audit;
using Framily.Api.Shared.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Quartz;

namespace Framily.Api.Modules.Calendar.Sync;

public sealed record CalendarProviderView(string Provider, bool Available, string Auth);

public sealed record CalendarConnectionView(
    Guid Id,
    string Provider,
    string AccountEmail,
    string Status,
    DateTimeOffset? LastSyncAt,
    string? LastError,
    bool SyncEvents,
    bool SyncDates,
    bool ShowBusy,
    bool CanShowBusy,
    string? Name,
    bool Writable,
    string? TargetCalendarId,
    string? TargetCalendarName,
    string DedicatedCalendarId,
    bool ImportEvents,
    IReadOnlyList<string> ImportCalendarIds,
    DateTimeOffset? LastImportAt);

public sealed record CalendarConnectionsResponse(IReadOnlyList<CalendarProviderView> Providers, IReadOnlyList<CalendarConnectionView> Connections);

public sealed class CalendarConnectionRequest
{
    private string? targetCalendarId;

    public bool? SyncEvents { get; init; }

    public bool? SyncDates { get; init; }

    public bool? ShowBusy { get; init; }

    public string? TargetCalendarId
    {
        get => targetCalendarId;
        init
        {
            targetCalendarId = value;
            TargetCalendarIdSent = true;
        }
    }

    public bool TargetCalendarIdSent { get; private set; }

    public string[]? ImportCalendarIds { get; init; }

    public bool? ImportEvents { get; init; }
}

public sealed record CalendarListItem(string Id, string Name, bool Primary, bool Writable, string? Color, bool Dedicated);

public sealed record CalendarListResponse(IReadOnlyList<CalendarListItem> Items);

public sealed record ICloudConnectRequest(string? AppleId, string? AppPassword);

public sealed record IcsConnectRequest(string? Url, string? Name);

public sealed record CalendarAuthorizeResponse(string AuthorizeUrl);

public sealed record CalendarBusyItem(string Start, string End);

public sealed record CalendarBusyResponse(IReadOnlyList<CalendarBusyItem> Items);

public sealed class CalendarConnectionService(
    FramilyDbContext db,
    ICalendarProviders providers,
    CalendarTokenVault vault,
    IOptions<AccountsOptions> accounts,
    IAuditLog audit,
    ISchedulerFactory schedulers,
    TimeProvider clock,
    ILogger<CalendarConnectionService> logger)
{
    public static CalendarConnectionView View(CalendarConnection row) => new(
        row.Id, row.Provider, row.AccountEmail, row.Status, row.LastSyncAt, row.LastError, row.SyncEvents, row.SyncDates, row.ShowBusy, row.BusyGranted,
        row.DisplayName, row.Provider != CalendarSyncRules.Ics, row.ExternalCalendarId == row.DedicatedCalendarId ? null : row.ExternalCalendarId, null, row.DedicatedCalendarId, row.ImportEvents, row.ImportCalendarIds,
        row.ImportedAt);

    private static string AuthOf(ICalendarProvider provider) =>
        provider.Name == CalendarSyncRules.Ics ? "link" : provider.UsesStoredSecret ? "password" : "oauth";

    private string RedirectUri(string provider) => $"{accounts.Value.WebBaseUrl.TrimEnd('/')}/api/calendar/connections/{provider}/callback";

    public ICalendarProvider? AvailableProvider(string provider) =>
        providers.Find(provider) is { IsConfigured: true } found ? found : null;

    public async Task<CalendarConnectionsResponse> ListAsync(Guid userId, CancellationToken cancellationToken)
    {
        var rows = await db.CalendarConnections
            .AsNoTracking()
            .Where(row => row.UserId == userId)
            .OrderBy(row => row.CreatedAt)
            .ToListAsync(cancellationToken);
        return new CalendarConnectionsResponse(
            providers.All.Select(provider => new CalendarProviderView(provider.Name, provider.IsConfigured, AuthOf(provider))).ToList(),
            rows.Select(View).ToList());
    }

    public async Task<string> StartAsync(Guid userId, ICalendarProvider provider, bool showBusy, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var verifier = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(48));
        var challenge = Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var state = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        await db.CalendarOAuthStates
            .Where(row => row.UserId == userId && row.Provider == provider.Name && row.UsedAt == null)
            .ExecuteDeleteAsync(cancellationToken);
        db.CalendarOAuthStates.Add(new CalendarOAuthState
        {
            Id = Guid.NewGuid(),
            StateHash = HashState(state),
            UserId = userId,
            Provider = provider.Name,
            CodeVerifierProtected = vault.Protect(verifier),
            ShowBusy = showBusy,
            CreatedAt = now,
            ExpiresAt = now.AddMinutes(CalendarSyncRules.StateLifetimeMinutes),
        });
        await db.SaveChangesAsync(cancellationToken);
        return provider.BuildAuthorizeUrl(state, challenge, RedirectUri(provider.Name), showBusy).AbsoluteUri;
    }

    private static string HashState(string state) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(state)));

    public async Task<bool> CompleteAsync(Guid? userId, string provider, string? code, string? state, CancellationToken cancellationToken)
    {
        if (userId is null || string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(state) || code.Length > 2048 || state.Length > 256
            || AvailableProvider(provider) is not { } client)
        {
            return false;
        }

        var hash = HashState(state);
        var saved = await db.CalendarOAuthStates.AsNoTracking().FirstOrDefaultAsync(row => row.StateHash == hash, cancellationToken);
        if (saved is null || saved.UserId != userId || saved.Provider != provider)
        {
            return false;
        }

        var now = clock.GetUtcNow();
        var claimed = await db.CalendarOAuthStates
            .Where(row => row.Id == saved.Id && row.UsedAt == null && row.ExpiresAt > now)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.UsedAt, now), cancellationToken);
        if (claimed == 0)
        {
            return false;
        }

        var verifier = vault.Unprotect(saved.CodeVerifierProtected);
        if (verifier is null)
        {
            return false;
        }

        try
        {
            var tokens = await client.ExchangeCodeAsync(code, verifier, RedirectUri(provider), cancellationToken);
            if (tokens.RefreshToken is null)
            {
                return false;
            }

            var email = (tokens.AccountEmail ?? "").Trim();
            email = email.Length > 320 ? email[..320] : email;
            var existing = await db.CalendarConnections.FirstOrDefaultAsync(row => row.UserId == userId && row.Provider == provider, cancellationToken);
            var sameAccount = existing is not null && existing.DedicatedCalendarId.Length > 0
                && string.Equals(existing.AccountEmail, email, StringComparison.OrdinalIgnoreCase);
            var calendarId = sameAccount ? existing!.DedicatedCalendarId : await client.EnsureCalendarAsync(tokens.AccessToken, cancellationToken);
            var busy = client.GrantsBusy(saved.ShowBusy);

            if (existing is null)
            {
                existing = new CalendarConnection { Id = Guid.NewGuid(), UserId = userId.Value, Provider = provider, CreatedAt = now };
                db.CalendarConnections.Add(existing);
            }
            else if (!sameAccount)
            {
                await db.CalendarSyncMaps.Where(row => row.ConnectionId == existing.Id).ExecuteDeleteAsync(cancellationToken);
                await db.ExternalEvents.Where(row => row.ConnectionId == existing.Id).ExecuteDeleteAsync(cancellationToken);
                existing.DeltaToken = null;
            }

            existing.AccountEmail = email;
            existing.DedicatedCalendarId = calendarId;
            if (!sameAccount)
            {
                existing.ExternalCalendarId = calendarId;
                existing.ImportEvents = false;
                existing.ImportCalendarIds = [];
                existing.ImportedAt = null;
            }

            existing.RefreshTokenProtected = vault.Protect(tokens.RefreshToken);
            existing.AccessTokenProtected = vault.Protect(tokens.AccessToken);
            existing.AccessTokenExpiresAt = tokens.ExpiresAt;
            existing.Status = CalendarSyncRules.ConnectionActive;
            existing.LastError = null;
            existing.FailureCount = 0;
            existing.NextAttemptAt = null;
            existing.BusyGranted = busy;
            existing.ShowBusy = busy && (saved.ShowBusy || existing.ShowBusy);
            await db.SaveChangesAsync(cancellationToken);
            await audit.RecordAsync(
                new AuditRecord("calendar.connection.created", userId, null, "CalendarConnection", existing.Id.ToString(), JsonSerializer.Serialize(new { provider }, JsonSerializerOptions.Web)),
                cancellationToken);
            await TriggerSyncAsync();
            return true;
        }
        catch (ProviderException exception)
        {
            logger.LogWarning("Connecting the {Provider} calendar failed with {Kind}", provider, exception.Kind);
            return false;
        }
    }

    public async Task<CalendarConnection> ConnectSecretAsync(
        Guid userId, ICalendarProvider client, string secret, string? name, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var isLink = client.Name == CalendarSyncRules.Ics;
        var label = (await client.VerifySecretAsync(secret, cancellationToken)).Trim();
        label = label.Length > 320 ? label[..320] : label;
        var existing = isLink
            ? null
            : await db.CalendarConnections.FirstOrDefaultAsync(row => row.UserId == userId && row.Provider == client.Name, cancellationToken);
        var sameAccount = existing is not null && existing.DedicatedCalendarId.Length > 0
            && string.Equals(existing.AccountEmail, label, StringComparison.OrdinalIgnoreCase);
        var dedicated = isLink ? "" : sameAccount ? existing!.DedicatedCalendarId : await client.EnsureCalendarAsync(secret, cancellationToken);

        if (existing is null)
        {
            existing = new CalendarConnection { Id = Guid.NewGuid(), UserId = userId, Provider = client.Name, CreatedAt = now };
            db.CalendarConnections.Add(existing);
        }
        else if (!sameAccount)
        {
            await db.CalendarSyncMaps.Where(row => row.ConnectionId == existing.Id).ExecuteDeleteAsync(cancellationToken);
            await db.ExternalEvents.Where(row => row.ConnectionId == existing.Id).ExecuteDeleteAsync(cancellationToken);
            existing.DeltaToken = null;
        }

        existing.AccountEmail = label;
        existing.DisplayName = isLink ? name : null;
        existing.DedicatedCalendarId = dedicated;
        if (!sameAccount)
        {
            existing.ExternalCalendarId = dedicated;
            existing.ImportEvents = isLink;
            existing.ImportCalendarIds = isLink ? [CalendarSyncRules.IcsCalendarId] : [];
            existing.ImportedAt = null;
        }

        existing.RefreshTokenProtected = vault.Protect(secret);
        existing.AccessTokenProtected = null;
        existing.AccessTokenExpiresAt = null;
        existing.Status = CalendarSyncRules.ConnectionActive;
        existing.LastError = null;
        existing.FailureCount = 0;
        existing.NextAttemptAt = null;
        existing.BusyGranted = true;
        if (isLink)
        {
            existing.SyncEvents = false;
            existing.SyncDates = false;
        }

        await db.SaveChangesAsync(cancellationToken);
        await audit.RecordAsync(
            new AuditRecord("calendar.connection.created", userId, null, "CalendarConnection", existing.Id.ToString(), JsonSerializer.Serialize(new { provider = client.Name }, JsonSerializerOptions.Web)),
            cancellationToken);
        await TriggerSyncAsync();
        return existing;
    }

    public async Task<IReadOnlyList<CalendarListItem>> CalendarsAsync(CalendarConnection connection, CancellationToken cancellationToken)
    {
        var provider = AvailableProvider(connection.Provider)
            ?? throw new ProviderException(ProviderFailureKind.Rejected, "The calendar provider is not available.");
        var token = await vault.AccessTokenAsync(connection, provider, cancellationToken);
        var calendars = await provider.ListCalendarsAsync(token, cancellationToken);
        return calendars
            .Where(calendar => calendar.Id != connection.DedicatedCalendarId)
            .Select(calendar => new CalendarListItem(
                calendar.Id,
                provider.Name == CalendarSyncRules.Ics ? connection.DisplayName ?? calendar.Name : calendar.Name,
                calendar.Primary,
                calendar.Writable,
                calendar.Color,
                calendar.Id == connection.DedicatedCalendarId))
            .ToList();
    }

    public async Task<bool> HasIcsLinkAsync(Guid userId, string url, CancellationToken cancellationToken)
    {
        var secrets = await db.CalendarConnections
            .AsNoTracking()
            .Where(row => row.UserId == userId && row.Provider == CalendarSyncRules.Ics)
            .Select(row => row.RefreshTokenProtected)
            .ToListAsync(cancellationToken);
        return secrets.Any(protectedUrl => vault.Unprotect(protectedUrl) == url);
    }

    public async Task MarkNeedsReauthAsync(CalendarConnection connection, CancellationToken cancellationToken)
    {
        connection.Status = CalendarSyncRules.ConnectionNeedsReauth;
        connection.LastError = "The sign-in with the calendar provider expired. Reconnect to continue syncing.";
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task TriggerSyncAsync()
    {
        try
        {
            var scheduler = await schedulers.GetScheduler();
            await scheduler.TriggerJob(CalendarSyncJob.Key);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Could not queue an immediate calendar sync");
        }
    }

    public async Task DisconnectAsync(CalendarConnection connection, Guid actorId, CancellationToken cancellationToken)
    {
        var provider = providers.Find(connection.Provider);
        if (provider is { IsConfigured: true })
        {
            await RemoveExternalCopiesAsync(connection, provider, cancellationToken);
        }

        var id = connection.Id;
        var name = connection.Provider;
        db.ChangeTracker.Clear();
        await db.CalendarSyncMaps.Where(row => row.ConnectionId == id).ExecuteDeleteAsync(cancellationToken);
        await db.CalendarConnections.Where(row => row.Id == id).ExecuteDeleteAsync(cancellationToken);
        await audit.RecordAsync(
            new AuditRecord("calendar.connection.removed", actorId, null, "CalendarConnection", id.ToString(), JsonSerializer.Serialize(new { provider = name }, JsonSerializerOptions.Web)),
            cancellationToken);
    }

    private async Task RemoveExternalCopiesAsync(CalendarConnection connection, ICalendarProvider provider, CancellationToken cancellationToken)
    {
        if (!provider.CanWrite)
        {
            return;
        }

        try
        {
            var token = await vault.AccessTokenAsync(connection, provider, cancellationToken);
            var copies = await db.CalendarSyncMaps
                .AsNoTracking()
                .Where(row => row.ConnectionId == connection.Id)
                .Select(row => new { row.CalendarId, row.ExternalEventId })
                .ToListAsync(cancellationToken);
            var dedicatedGone = false;
            if (connection.DedicatedCalendarId.Length > 0)
            {
                try
                {
                    await provider.DeleteCalendarAsync(token, connection.DedicatedCalendarId, cancellationToken);
                    dedicatedGone = true;
                }
                catch (ProviderException)
                {
                }
            }

            foreach (var copy in copies.Where(copy => !dedicatedGone || copy.CalendarId != connection.DedicatedCalendarId))
            {
                try
                {
                    await provider.DeleteEventAsync(token, copy.CalendarId, copy.ExternalEventId, cancellationToken);
                }
                catch (ProviderException)
                {
                }
            }

            if (vault.Unprotect(connection.RefreshTokenProtected) is { } refresh)
            {
                await provider.RevokeAsync(refresh, cancellationToken);
            }
        }
        catch (ProviderException exception)
        {
            logger.LogWarning("Removing the external calendar copy of {Provider} failed with {Kind}", connection.Provider, exception.Kind);
        }
    }

    public async Task DisconnectAllAsync(Guid userId, CancellationToken cancellationToken)
    {
        var rows = await db.CalendarConnections.AsNoTracking().Where(row => row.UserId == userId).ToListAsync(cancellationToken);
        foreach (var row in rows)
        {
            await DisconnectAsync(row, userId, cancellationToken);
        }
    }

    public async Task<IReadOnlyList<BusyInterval>> BusyAsync(Guid userId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken)
    {
        var rows = await db.CalendarConnections
            .Where(row => row.UserId == userId && row.ShowBusy && row.BusyGranted && row.Status == CalendarSyncRules.ConnectionActive)
            .ToListAsync(cancellationToken);
        var result = new List<BusyInterval>();
        foreach (var row in rows)
        {
            if (providers.Find(row.Provider) is not { IsConfigured: true } provider)
            {
                continue;
            }

            if (row.ImportEvents && row.ImportCalendarIds.Length > 0)
            {
                var imported = await db.ExternalEvents
                    .AsNoTracking()
                    .Where(item => item.ConnectionId == row.Id && !item.AllDay && item.StartsAt < to && item.EndsAt > from)
                    .Select(item => new { item.StartsAt, item.EndsAt })
                    .ToListAsync(cancellationToken);
                result.AddRange(imported.Select(item => new BusyInterval(item.StartsAt, item.EndsAt)));
            }

            var targetsOwnCalendar = row.ExternalCalendarId == row.DedicatedCalendarId;
            if (!provider.CanWrite || !targetsOwnCalendar)
            {
                continue;
            }

            try
            {
                var token = await vault.AccessTokenAsync(row, provider, cancellationToken);
                result.AddRange(await provider.FreeBusyAsync(token, from, to, cancellationToken));
            }
            catch (ProviderException exception)
            {
                logger.LogWarning("Reading busy times from {Provider} failed with {Kind}", row.Provider, exception.Kind);
                if (exception.Kind == ProviderFailureKind.Unauthorized)
                {
                    row.Status = CalendarSyncRules.ConnectionNeedsReauth;
                    row.LastError = "The sign-in with the calendar provider expired. Reconnect to continue syncing.";
                    await db.SaveChangesAsync(cancellationToken);
                }
            }
        }

        return result.OrderBy(item => item.Start).ThenBy(item => item.End).ToList();
    }
}

[DisallowConcurrentExecution]
public sealed class CalendarSyncJob(IServiceScopeFactory scopes, IOptions<CalendarSyncOptions> options, ILogger<CalendarSyncJob> logger) : IJob
{
    public static readonly JobKey Key = new("calendar-sync");

    public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken)
    {
        if (!options.Value.Enabled)
        {
            return;
        }

        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<CalendarSyncService>().SyncDueAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "The calendar sync job failed");
        }
    }
}
