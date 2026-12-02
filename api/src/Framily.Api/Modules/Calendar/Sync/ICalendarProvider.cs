namespace Framily.Api.Modules.Calendar.Sync;

public enum ProviderFailureKind
{
    Unauthorized,
    RateLimited,
    Transient,
    DeltaExpired,
    NotFound,
    Rejected,
}

public sealed class ProviderException(ProviderFailureKind kind, string message, TimeSpan? retryAfter = null) : Exception(message)
{
    public ProviderFailureKind Kind { get; } = kind;

    public TimeSpan? RetryAfter { get; } = retryAfter;
}

public sealed record ProviderTokens(string AccessToken, string? RefreshToken, DateTimeOffset ExpiresAt, string? AccountEmail);

public sealed record OutboundEvent(
    string Title,
    string? Description,
    string? Location,
    bool AllDay,
    DateTimeOffset Start,
    DateTimeOffset End,
    DateOnly StartDay,
    DateOnly EndDayExclusive,
    bool Tentative,
    bool Free,
    bool YearlyRecurrence,
    string? SourceUrl);

public sealed record PushedEvent(string ExternalId, string? ETag);

public sealed record InboundChange(
    string ExternalId,
    bool Deleted,
    string? ETag,
    string? Title,
    string? Location,
    bool AllDay,
    DateTimeOffset? Start,
    DateTimeOffset? End,
    DateOnly? StartDay,
    DateOnly? EndDayExclusive,
    DateTimeOffset? UpdatedAt);

public sealed record InboundChanges(IReadOnlyList<InboundChange> Changes, string? NextToken, bool Complete = false);

public sealed record ExternalCalendar(string Id, string Name, bool Primary, bool Writable, string? Color);

public sealed record ExternalItem(
    string ExternalId,
    string SeriesId,
    string Title,
    string? Location,
    bool AllDay,
    DateTimeOffset Start,
    DateTimeOffset End);

public sealed record BusyInterval(DateTimeOffset Start, DateTimeOffset End);

public interface ICalendarProvider
{
    string Name { get; }

    bool IsConfigured { get; }

    bool CanWrite => true;

    bool UsesStoredSecret => false;

    Task<string> VerifySecretAsync(string secret, CancellationToken cancellationToken) => throw new NotSupportedException();

    Task<IReadOnlyList<ExternalCalendar>> ListCalendarsAsync(string accessToken, CancellationToken cancellationToken);

    Task<IReadOnlyList<ExternalItem>> ListWindowAsync(
        string accessToken, string calendarId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken);

    Uri BuildAuthorizeUrl(string state, string codeChallenge, string redirectUri, bool includeBusyScope);

    bool GrantsBusy(bool requestedBusyScope);

    Task<ProviderTokens> ExchangeCodeAsync(string code, string codeVerifier, string redirectUri, CancellationToken cancellationToken);

    Task<ProviderTokens> RefreshAsync(string refreshToken, CancellationToken cancellationToken);

    Task<string> EnsureCalendarAsync(string accessToken, CancellationToken cancellationToken);

    Task<PushedEvent> UpsertEventAsync(
        string accessToken, string calendarId, string? externalId, OutboundEvent item, CancellationToken cancellationToken);

    Task DeleteEventAsync(string accessToken, string calendarId, string externalId, CancellationToken cancellationToken);

    Task DeleteCalendarAsync(string accessToken, string calendarId, CancellationToken cancellationToken);

    Task<InboundChanges> ListChangesAsync(string accessToken, string calendarId, string? deltaToken, CancellationToken cancellationToken);

    Task<IReadOnlyList<BusyInterval>> FreeBusyAsync(
        string accessToken, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken);

    Task RevokeAsync(string token, CancellationToken cancellationToken);
}

public interface ICalendarProviders
{
    ICalendarProvider? Find(string provider);

    IEnumerable<ICalendarProvider> All { get; }
}

public sealed class CalendarProviders(IEnumerable<ICalendarProvider> providers) : ICalendarProviders
{
    public ICalendarProvider? Find(string provider) =>
        providers.FirstOrDefault(item => string.Equals(item.Name, provider, StringComparison.Ordinal));

    public IEnumerable<ICalendarProvider> All => providers;
}
