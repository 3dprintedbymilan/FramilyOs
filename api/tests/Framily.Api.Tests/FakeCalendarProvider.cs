using System.Security.Cryptography;
using System.Text;
using Framily.Api.Modules.Calendar.Sync;

namespace Framily.Api.Tests;

public sealed class FakeExternalEvent
{
    public required string Id { get; init; }
    public required string CalendarId { get; init; }
    public OutboundEvent Item { get; set; } = null!;
    public string ETag { get; set; } = "";
    public bool Deleted { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class FakeCalendarProvider(string name, bool busyScope = false) : ICalendarProvider
{
    private readonly object gate = new();
    private readonly List<(int Sequence, string Id)> log = [];
    private int counter;

    public string Name => name;

    public bool IsConfigured { get; set; } = true;

    public bool Secret { get; set; }

    public bool Writable { get; set; } = true;

    public bool CanWrite => Writable;

    public bool UsesStoredSecret => Secret;

    public List<ExternalCalendar> Calendars { get; } = [];

    public Dictionary<string, List<ExternalItem>> Window { get; } = [];

    public List<string> VerifiedSecrets { get; } = [];

    public string VerifyLabel { get; set; } = "person@example.test";

    public ProviderException? VerifyFault { get; set; }

    public Task<string> VerifySecretAsync(string secret, CancellationToken cancellationToken)
    {
        VerifiedSecrets.Add(secret);
        if (VerifyFault is not null)
        {
            throw VerifyFault;
        }

        return Task.FromResult(VerifyLabel);
    }

    public Task<IReadOnlyList<ExternalCalendar>> ListCalendarsAsync(string accessToken, CancellationToken cancellationToken)
    {
        Check();
        if (!Writable)
        {
            return Task.FromResult<IReadOnlyList<ExternalCalendar>>([new ExternalCalendar("ics", "Calendar link", true, false, null)]);
        }

        IReadOnlyList<ExternalCalendar> all = [.. CalendarsCreated.Select(id => new ExternalCalendar(id, "Framily", false, true, null)), .. Calendars];
        return Task.FromResult(all);
    }

    public Task<IReadOnlyList<ExternalItem>> ListWindowAsync(
        string accessToken, string calendarId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken)
    {
        Check();
        Calls.Add("window");
        IReadOnlyList<ExternalItem> items = Window.TryGetValue(calendarId, out var found) ? found.ToList() : [];
        return Task.FromResult(items);
    }

    public string AccountEmail { get; set; } = "person@example.test";

    public Dictionary<string, FakeExternalEvent> Events { get; } = [];

    public List<string> Calls { get; } = [];

    public List<string> CalendarsCreated { get; } = [];

    public List<string> CalendarsDeleted { get; } = [];

    public List<string> Revoked { get; } = [];

    public List<BusyInterval> Busy { get; } = [];

    public string? LastChallenge { get; private set; }

    public string? LastVerifier { get; private set; }

    public bool LastBusyScope { get; private set; }

    public ProviderException? Fault { get; set; }

    public bool RefreshFails { get; set; }

    public int UpsertCount => Calls.Count(call => call == "upsert");

    public Uri BuildAuthorizeUrl(string state, string codeChallenge, string redirectUri, bool includeBusyScope)
    {
        LastChallenge = codeChallenge;
        LastBusyScope = includeBusyScope;
        return new Uri($"https://fake.test/{name}/authorize?state={Uri.EscapeDataString(state)}&redirect_uri={Uri.EscapeDataString(redirectUri)}");
    }

    public bool GrantsBusy(bool requestedBusyScope) => busyScope || requestedBusyScope;

    public Task<ProviderTokens> ExchangeCodeAsync(string code, string codeVerifier, string redirectUri, CancellationToken cancellationToken)
    {
        LastVerifier = codeVerifier;
        if (code != "good-code")
        {
            throw new ProviderException(ProviderFailureKind.Rejected, "bad code");
        }

        return Task.FromResult(new ProviderTokens("access-secret-1", "refresh-secret-1", DateTimeOffset.UtcNow.AddHours(1), AccountEmail));
    }

    public Task<ProviderTokens> RefreshAsync(string refreshToken, CancellationToken cancellationToken)
    {
        Calls.Add("refresh");
        if (RefreshFails)
        {
            throw new ProviderException(ProviderFailureKind.Unauthorized, "invalid_grant");
        }

        return Task.FromResult(new ProviderTokens("access-secret-" + Guid.NewGuid().ToString("N"), null, DateTimeOffset.UtcNow.AddHours(1), null));
    }

    public Task<string> EnsureCalendarAsync(string accessToken, CancellationToken cancellationToken)
    {
        var id = "cal-" + Guid.NewGuid().ToString("N");
        CalendarsCreated.Add(id);
        return Task.FromResult(id);
    }

    private void Check()
    {
        if (Fault is not null)
        {
            throw Fault;
        }
    }

    public Task<PushedEvent> UpsertEventAsync(string accessToken, string calendarId, string? externalId, OutboundEvent item, CancellationToken cancellationToken)
    {
        Check();
        lock (gate)
        {
            Calls.Add("upsert");
            if (externalId is null || !Events.TryGetValue(externalId, out var existing) || existing.Deleted)
            {
                existing = new FakeExternalEvent { Id = "ext-" + ++counter, CalendarId = calendarId };
                Events[existing.Id] = existing;
            }

            existing.Item = item;
            existing.ETag = Guid.NewGuid().ToString("N");
            existing.UpdatedAt = DateTimeOffset.UtcNow;
            log.Add((log.Count + 1, existing.Id));
            return Task.FromResult(new PushedEvent(existing.Id, existing.ETag));
        }
    }

    public Task DeleteEventAsync(string accessToken, string calendarId, string externalId, CancellationToken cancellationToken)
    {
        Check();
        lock (gate)
        {
            Calls.Add("delete");
            if (Events.TryGetValue(externalId, out var existing))
            {
                existing.Deleted = true;
                log.Add((log.Count + 1, existing.Id));
            }
        }

        return Task.CompletedTask;
    }

    public Task DeleteCalendarAsync(string accessToken, string calendarId, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            CalendarsDeleted.Add(calendarId);
            foreach (var item in Events.Values.Where(item => item.CalendarId == calendarId))
            {
                item.Deleted = true;
            }
        }

        return Task.CompletedTask;
    }

    public Task<InboundChanges> ListChangesAsync(string accessToken, string calendarId, string? deltaToken, CancellationToken cancellationToken)
    {
        Check();
        lock (gate)
        {
            Calls.Add("list");
            var since = deltaToken is null ? 0 : int.Parse(deltaToken);
            var ids = deltaToken is null
                ? Events.Values.Where(item => !item.Deleted && item.CalendarId == calendarId).Select(item => item.Id).ToList()
                : log.Where(entry => entry.Sequence > since).Select(entry => entry.Id).Distinct().ToList();
            var changes = ids
                .Where(id => Events[id].CalendarId == calendarId)
                .Select(id => Events[id])
                .Select(item => item.Deleted
                    ? new InboundChange(item.Id, true, null, null, null, false, null, null, null, null, null)
                    : new InboundChange(
                        item.Id, false, item.ETag, item.Item.Title, item.Item.Location, item.Item.AllDay,
                        item.Item.AllDay ? null : item.Item.Start, item.Item.AllDay ? null : item.Item.End,
                        item.Item.AllDay ? item.Item.StartDay : null, item.Item.AllDay ? item.Item.EndDayExclusive : null, item.UpdatedAt))
                .ToList();
            return Task.FromResult(new InboundChanges(changes, log.Count.ToString()));
        }
    }

    public Task<IReadOnlyList<BusyInterval>> FreeBusyAsync(string accessToken, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken)
    {
        Check();
        IReadOnlyList<BusyInterval> overlapping = Busy.Where(item => item.End > from && item.Start < to).ToList();
        return Task.FromResult(overlapping);
    }

    public Task RevokeAsync(string token, CancellationToken cancellationToken)
    {
        Revoked.Add(token);
        return Task.CompletedTask;
    }

    public void Edit(string externalId, Func<OutboundEvent, OutboundEvent> change)
    {
        lock (gate)
        {
            var existing = Events[externalId];
            existing.Item = change(existing.Item);
            existing.ETag = Guid.NewGuid().ToString("N");
            existing.UpdatedAt = DateTimeOffset.UtcNow;
            log.Add((log.Count + 1, externalId));
        }
    }

    public void Remove(string externalId)
    {
        lock (gate)
        {
            Events[externalId].Deleted = true;
            log.Add((log.Count + 1, externalId));
        }
    }

    public IEnumerable<FakeExternalEvent> Live => Events.Values.Where(item => !item.Deleted);

    public static string Challenge(string verifier) =>
        Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

public sealed class FakeCalendarProviders(params FakeCalendarProvider[] providers) : ICalendarProviders
{
    public ICalendarProvider? Find(string provider) => providers.FirstOrDefault(item => item.Name == provider);

    public IEnumerable<ICalendarProvider> All => providers;

    public FakeCalendarProvider Google => providers.First(item => item.Name == "google");

    public FakeCalendarProvider Microsoft => providers.First(item => item.Name == "microsoft");

    public FakeCalendarProvider ICloud => providers.First(item => item.Name == "icloud");

    public FakeCalendarProvider Ics => providers.First(item => item.Name == "ics");
}
