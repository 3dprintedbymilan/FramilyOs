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

public sealed record CalendarProviderView(string Provider, bool Available);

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
    bool CanShowBusy);

public sealed record CalendarConnectionsResponse(IReadOnlyList<CalendarProviderView> Providers, IReadOnlyList<CalendarConnectionView> Connections);

public sealed record CalendarConnectionRequest(bool? SyncEvents, bool? SyncDates, bool? ShowBusy);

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
        row.Id, row.Provider, row.AccountEmail, row.Status, row.LastSyncAt, row.LastError, row.SyncEvents, row.SyncDates, row.ShowBusy, row.BusyGranted);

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
            providers.All.Select(provider => new CalendarProviderView(provider.Name, provider.IsConfigured)).ToList(),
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
            var sameAccount = existing is not null && existing.ExternalCalendarId.Length > 0
                && string.Equals(existing.AccountEmail, email, StringComparison.OrdinalIgnoreCase);
            var calendarId = sameAccount ? existing!.ExternalCalendarId : await client.EnsureCalendarAsync(tokens.AccessToken, cancellationToken);
            var busy = client.GrantsBusy(saved.ShowBusy);

            if (existing is null)
            {
                existing = new CalendarConnection { Id = Guid.NewGuid(), UserId = userId.Value, Provider = provider, CreatedAt = now };
                db.CalendarConnections.Add(existing);
            }
            else if (!sameAccount)
            {
                await db.CalendarSyncMaps.Where(row => row.ConnectionId == existing.Id).ExecuteDeleteAsync(cancellationToken);
                existing.DeltaToken = null;
            }

            existing.AccountEmail = email;
            existing.ExternalCalendarId = calendarId;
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
        try
        {
            var token = await vault.AccessTokenAsync(connection, provider, cancellationToken);
            try
            {
                await provider.DeleteCalendarAsync(token, connection.ExternalCalendarId, cancellationToken);
            }
            catch (ProviderException)
            {
                var externalIds = await db.CalendarSyncMaps
                    .AsNoTracking()
                    .Where(row => row.ConnectionId == connection.Id)
                    .Select(row => row.ExternalEventId)
                    .ToListAsync(cancellationToken);
                foreach (var externalId in externalIds)
                {
                    try
                    {
                        await provider.DeleteEventAsync(token, connection.ExternalCalendarId, externalId, cancellationToken);
                    }
                    catch (ProviderException)
                    {
                    }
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
