namespace Framily.Api.Modules.Calendar.Sync;

public sealed class IcsLinkProvider(IcsLinkFetcher fetcher) : ICalendarProvider
{
    public string Name => CalendarSyncRules.Ics;

    public bool IsConfigured => true;

    public bool CanWrite => false;

    public bool UsesStoredSecret => true;

    public bool GrantsBusy(bool requestedBusyScope) => true;

    public Uri BuildAuthorizeUrl(string state, string codeChallenge, string redirectUri, bool includeBusyScope) => throw new NotSupportedException();

    public Task<ProviderTokens> ExchangeCodeAsync(string code, string codeVerifier, string redirectUri, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<ProviderTokens> RefreshAsync(string refreshToken, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<string> EnsureCalendarAsync(string accessToken, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<PushedEvent> UpsertEventAsync(string accessToken, string calendarId, string? externalId, OutboundEvent item, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task DeleteEventAsync(string accessToken, string calendarId, string externalId, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task DeleteCalendarAsync(string accessToken, string calendarId, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task<InboundChanges> ListChangesAsync(string accessToken, string calendarId, string? deltaToken, CancellationToken cancellationToken) =>
        Task.FromResult(new InboundChanges([], null));

    public Task<IReadOnlyList<BusyInterval>> FreeBusyAsync(string accessToken, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<BusyInterval>>([]);

    public Task RevokeAsync(string token, CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task<string> VerifySecretAsync(string secret, CancellationToken cancellationToken)
    {
        var url = IcsLinkFetcher.Normalize(secret) ?? throw new ProviderException(ProviderFailureKind.Rejected, "The calendar link is not allowed.");
        var text = await fetcher.FetchAsync(url, cancellationToken);
        IcsParser.Parse(text);
        return url.Host;
    }

    public Task<IReadOnlyList<ExternalCalendar>> ListCalendarsAsync(string accessToken, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ExternalCalendar>>([new ExternalCalendar(CalendarSyncRules.IcsCalendarId, "Calendar link", true, false, null)]);

    public async Task<IReadOnlyList<ExternalItem>> ListWindowAsync(
        string accessToken, string calendarId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken)
    {
        var url = IcsLinkFetcher.Normalize(accessToken) ?? throw new ProviderException(ProviderFailureKind.Rejected, "The calendar link is not allowed.");
        var text = await fetcher.FetchAsync(url, cancellationToken);
        return IcsParser.Expand(IcsParser.Parse(text), from, to)
            .Take(CalendarSyncRules.MaxImportedPerCalendar)
            .Select(item => new ExternalItem(item.InstanceId, item.Uid, item.Title, item.Location, item.AllDay, item.Start, item.End))
            .ToList();
    }
}
