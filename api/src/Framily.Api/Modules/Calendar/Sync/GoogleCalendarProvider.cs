using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Framily.Api.Modules.Calendar.Sync;

public sealed class GoogleCalendarProvider(HttpClient http, IOptions<CalendarSyncOptions> options) : ICalendarProvider
{
    private const string AuthorizeEndpoint = "https://accounts.google.com/o/oauth2/v2/auth";
    private const string TokenEndpoint = "https://oauth2.googleapis.com/token";
    private const string RevokeEndpoint = "https://oauth2.googleapis.com/revoke";
    private const string Api = "https://www.googleapis.com/calendar/v3";
    private const string AppCreatedScope = "https://www.googleapis.com/auth/calendar.app.created";
    private const string EventsScope = "https://www.googleapis.com/auth/calendar.events";
    private const string ReadOnlyScope = "https://www.googleapis.com/auth/calendar.readonly";
    private const int MaxPages = 40;

    private CalendarSyncOptions.GoogleCredentials Credentials => options.Value.Google;

    public string Name => CalendarSyncRules.Google;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(Credentials.ClientId) && !string.IsNullOrWhiteSpace(Credentials.ClientSecret);

    public bool GrantsBusy(bool requestedBusyScope) => true;

    public Uri BuildAuthorizeUrl(string state, string codeChallenge, string redirectUri, bool includeBusyScope)
    {
        var scopes = new List<string> { "openid", "email", EventsScope, ReadOnlyScope, AppCreatedScope };

        var query = new (string Key, string Value)[]
        {
            ("client_id", Credentials.ClientId ?? ""),
            ("redirect_uri", redirectUri),
            ("response_type", "code"),
            ("scope", string.Join(' ', scopes)),
            ("state", state),
            ("code_challenge", codeChallenge),
            ("code_challenge_method", "S256"),
            ("access_type", "offline"),
            ("prompt", "consent"),
        };
        return new Uri($"{AuthorizeEndpoint}?{string.Join('&', query.Select(pair => $"{pair.Key}={Uri.EscapeDataString(pair.Value)}"))}");
    }

    public async Task<ProviderTokens> ExchangeCodeAsync(string code, string codeVerifier, string redirectUri, CancellationToken cancellationToken)
    {
        var body = await ProviderHttp.SendAsync(http, ProviderHttp.Form(TokenEndpoint,
        [
            new("grant_type", "authorization_code"),
            new("code", code),
            new("code_verifier", codeVerifier),
            new("redirect_uri", redirectUri),
            new("client_id", Credentials.ClientId ?? ""),
            new("client_secret", Credentials.ClientSecret ?? ""),
        ]), cancellationToken);
        return ReadTokens(body, null);
    }

    public async Task<ProviderTokens> RefreshAsync(string refreshToken, CancellationToken cancellationToken)
    {
        var body = await ProviderHttp.SendAsync(http, ProviderHttp.Form(TokenEndpoint,
        [
            new("grant_type", "refresh_token"),
            new("refresh_token", refreshToken),
            new("client_id", Credentials.ClientId ?? ""),
            new("client_secret", Credentials.ClientSecret ?? ""),
        ]), cancellationToken);
        return ReadTokens(body, refreshToken);
    }

    private static ProviderTokens ReadTokens(JsonElement body, string? fallbackRefresh)
    {
        var access = ProviderHttp.String(body, "access_token")
            ?? throw new ProviderException(ProviderFailureKind.Rejected, "The provider returned no access token.");
        var refresh = ProviderHttp.String(body, "refresh_token") ?? fallbackRefresh;
        return new ProviderTokens(access, refresh, DateTimeOffset.UtcNow.AddSeconds(ProviderHttp.ExpiresIn(body)), EmailFromIdToken(ProviderHttp.String(body, "id_token")));
    }

    private static string? EmailFromIdToken(string? idToken)
    {
        var parts = idToken?.Split('.');
        if (parts is not { Length: 3 })
        {
            return null;
        }

        try
        {
            var payload = parts[1].Replace('-', '+').Replace('_', '/');
            payload = payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '=');
            using var document = JsonDocument.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(payload)));
            return ProviderHttp.String(document.RootElement, "email");
        }
        catch (Exception exception) when (exception is FormatException or JsonException)
        {
            return null;
        }
    }

    public async Task<IReadOnlyList<ExternalCalendar>> ListCalendarsAsync(string accessToken, CancellationToken cancellationToken)
    {
        var result = new List<ExternalCalendar>();
        string? pageToken = null;
        for (var page = 0; page < MaxPages; page++)
        {
            var url = $"{Api}/users/me/calendarList?maxResults=250&minAccessRole=reader{(pageToken is null ? "" : "&pageToken=" + Uri.EscapeDataString(pageToken))}";
            var body = await ProviderHttp.SendAsync(http, ProviderHttp.Bearer(HttpMethod.Get, url, accessToken), cancellationToken);
            foreach (var item in ProviderHttp.Items(body, "items"))
            {
                if (ProviderHttp.String(item, "id") is not { } id)
                {
                    continue;
                }

                var role = ProviderHttp.String(item, "accessRole");
                result.Add(new ExternalCalendar(
                    id,
                    ProviderHttp.String(item, "summaryOverride") ?? ProviderHttp.String(item, "summary") ?? id,
                    item.TryGetProperty("primary", out var primary) && primary.ValueKind == JsonValueKind.True,
                    role is "owner" or "writer",
                    ProviderHttp.String(item, "backgroundColor")));
            }

            pageToken = ProviderHttp.String(body, "nextPageToken");
            if (pageToken is null)
            {
                return result;
            }
        }

        throw new ProviderException(ProviderFailureKind.Transient, "The provider returned too many pages.");
    }

    public async Task<IReadOnlyList<ExternalItem>> ListWindowAsync(
        string accessToken, string calendarId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken)
    {
        var result = new List<ExternalItem>();
        string? pageToken = null;
        for (var page = 0; page < MaxPages; page++)
        {
            var query = new StringBuilder("singleEvents=true&maxResults=250&timeMin=")
                .Append(Uri.EscapeDataString(ProviderHttp.InstantText(from)))
                .Append("&timeMax=").Append(Uri.EscapeDataString(ProviderHttp.InstantText(to)));
            if (pageToken is not null)
            {
                query.Append("&pageToken=").Append(Uri.EscapeDataString(pageToken));
            }

            var body = await ProviderHttp.SendAsync(
                http,
                ProviderHttp.Bearer(HttpMethod.Get, $"{Api}/calendars/{Uri.EscapeDataString(calendarId)}/events?{query}", accessToken),
                cancellationToken);
            foreach (var item in ProviderHttp.Items(body, "items"))
            {
                if (ReadItem(item) is { } read)
                {
                    result.Add(read);
                }
            }

            pageToken = ProviderHttp.String(body, "nextPageToken");
            if (pageToken is null || result.Count >= CalendarSyncRules.MaxImportedPerCalendar)
            {
                return result;
            }
        }

        throw new ProviderException(ProviderFailureKind.Transient, "The provider returned too many pages.");
    }

    public static ExternalItem? ReadItem(JsonElement item)
    {
        if (ProviderHttp.String(item, "status") == "cancelled" || ReadChange(item) is not { Deleted: false } change)
        {
            return null;
        }

        foreach (var attendee in ProviderHttp.Items(item, "attendees"))
        {
            if (attendee.TryGetProperty("self", out var self) && self.ValueKind == JsonValueKind.True
                && ProviderHttp.String(attendee, "responseStatus") == "declined")
            {
                return null;
            }
        }

        var series = ProviderHttp.String(item, "recurringEventId") ?? change.ExternalId;
        var title = change.Title ?? "";
        if (change.AllDay)
        {
            if (change.StartDay is not { } first || change.EndDayExclusive is not { } last)
            {
                return null;
            }

            return new ExternalItem(change.ExternalId, series, title, change.Location, true,
                new DateTimeOffset(first.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero), new DateTimeOffset(last.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero));
        }

        return change.Start is { } start && change.End is { } end ? new ExternalItem(change.ExternalId, series, title, change.Location, false, start, end) : null;
    }

    public async Task<string> EnsureCalendarAsync(string accessToken, CancellationToken cancellationToken)
    {
        var body = await ProviderHttp.SendAsync(
            http,
            ProviderHttp.Bearer(HttpMethod.Post, $"{Api}/calendars", accessToken, new { summary = CalendarSyncRules.ExternalCalendarName }),
            cancellationToken);
        return ProviderHttp.String(body, "id") ?? throw new ProviderException(ProviderFailureKind.Rejected, "The provider returned no calendar id.");
    }

    public static object EventBody(OutboundEvent item)
    {
        object start;
        object end;
        if (item.AllDay)
        {
            start = new { date = ProviderHttp.DayText(item.StartDay) };
            end = new { date = ProviderHttp.DayText(item.EndDayExclusive) };
        }
        else
        {
            start = new { dateTime = ProviderHttp.InstantText(item.Start), timeZone = "UTC" };
            end = new { dateTime = ProviderHttp.InstantText(item.End), timeZone = "UTC" };
        }

        return new
        {
            summary = item.Title,
            description = item.Description,
            location = item.Location,
            start,
            end,
            status = item.Tentative ? "tentative" : "confirmed",
            transparency = item.Free ? "transparent" : "opaque",
            recurrence = item.YearlyRecurrence ? new[] { YearlyRule(item.StartDay) } : null,
            source = item.SourceUrl is null ? null : new { title = CalendarSyncRules.ExternalCalendarName, url = item.SourceUrl },
        };
    }

    private static string YearlyRule(DateOnly original) =>
        original is { Month: 2, Day: 29 } ? "RRULE:FREQ=YEARLY;BYMONTH=2;BYMONTHDAY=-1" : "RRULE:FREQ=YEARLY";

    public async Task<PushedEvent> UpsertEventAsync(
        string accessToken, string calendarId, string? externalId, OutboundEvent item, CancellationToken cancellationToken)
    {
        var calendar = Uri.EscapeDataString(calendarId);
        if (externalId is not null)
        {
            try
            {
                var updated = await ProviderHttp.SendAsync(
                    http,
                    ProviderHttp.Bearer(HttpMethod.Put, $"{Api}/calendars/{calendar}/events/{Uri.EscapeDataString(externalId)}", accessToken, EventBody(item)),
                    cancellationToken);
                return ReadPushed(updated);
            }
            catch (ProviderException exception) when (exception.Kind is ProviderFailureKind.NotFound or ProviderFailureKind.DeltaExpired)
            {
            }
        }

        var created = await ProviderHttp.SendAsync(
            http, ProviderHttp.Bearer(HttpMethod.Post, $"{Api}/calendars/{calendar}/events", accessToken, EventBody(item)), cancellationToken);
        return ReadPushed(created);
    }

    private static PushedEvent ReadPushed(JsonElement body) =>
        new(ProviderHttp.String(body, "id") ?? throw new ProviderException(ProviderFailureKind.Rejected, "The provider returned no event id."),
            ProviderHttp.String(body, "etag"));

    public async Task DeleteEventAsync(string accessToken, string calendarId, string externalId, CancellationToken cancellationToken)
    {
        try
        {
            await ProviderHttp.SendAsync(
                http,
                ProviderHttp.Bearer(HttpMethod.Delete, $"{Api}/calendars/{Uri.EscapeDataString(calendarId)}/events/{Uri.EscapeDataString(externalId)}", accessToken),
                cancellationToken);
        }
        catch (ProviderException exception) when (exception.Kind is ProviderFailureKind.NotFound or ProviderFailureKind.DeltaExpired)
        {
        }
    }

    public async Task DeleteCalendarAsync(string accessToken, string calendarId, CancellationToken cancellationToken)
    {
        try
        {
            await ProviderHttp.SendAsync(
                http, ProviderHttp.Bearer(HttpMethod.Delete, $"{Api}/calendars/{Uri.EscapeDataString(calendarId)}", accessToken), cancellationToken);
        }
        catch (ProviderException exception) when (exception.Kind is ProviderFailureKind.NotFound or ProviderFailureKind.DeltaExpired)
        {
        }
    }

    public async Task<InboundChanges> ListChangesAsync(string accessToken, string calendarId, string? deltaToken, CancellationToken cancellationToken)
    {
        var changes = new List<InboundChange>();
        string? pageToken = null;
        for (var page = 0; page < MaxPages; page++)
        {
            var query = new StringBuilder("showDeleted=true&singleEvents=false&maxResults=250");
            if (deltaToken is not null)
            {
                query.Append("&syncToken=").Append(Uri.EscapeDataString(deltaToken));
            }

            if (pageToken is not null)
            {
                query.Append("&pageToken=").Append(Uri.EscapeDataString(pageToken));
            }

            JsonElement body;
            try
            {
                body = await ProviderHttp.SendAsync(
                    http,
                    ProviderHttp.Bearer(HttpMethod.Get, $"{Api}/calendars/{Uri.EscapeDataString(calendarId)}/events?{query}", accessToken),
                    cancellationToken);
            }
            catch (ProviderException exception) when (exception.Kind == ProviderFailureKind.DeltaExpired)
            {
                throw new ProviderException(ProviderFailureKind.DeltaExpired, exception.Message);
            }

            changes.AddRange(ProviderHttp.Items(body, "items").Select(ReadChange).OfType<InboundChange>());
            pageToken = ProviderHttp.String(body, "nextPageToken");
            if (pageToken is null)
            {
                return new InboundChanges(changes, ProviderHttp.String(body, "nextSyncToken"));
            }
        }

        throw new ProviderException(ProviderFailureKind.Transient, "The provider returned too many pages.");
    }

    public static InboundChange? ReadChange(JsonElement item)
    {
        var id = ProviderHttp.String(item, "id");
        if (id is null)
        {
            return null;
        }

        var etag = ProviderHttp.String(item, "etag");
        if (ProviderHttp.String(item, "status") == "cancelled")
        {
            return new InboundChange(id, true, etag, null, null, false, null, null, null, null, null);
        }

        var start = ProviderHttp.Child(item, "start");
        var end = ProviderHttp.Child(item, "end");
        var startDay = start is { } s ? ProviderHttp.Day(ProviderHttp.String(s, "date")) : null;
        var endDay = end is { } e ? ProviderHttp.Day(ProviderHttp.String(e, "date")) : null;
        return new InboundChange(
            id,
            false,
            etag,
            ProviderHttp.String(item, "summary"),
            ProviderHttp.String(item, "location"),
            startDay is not null,
            start is { } s2 ? ProviderHttp.Instant(ProviderHttp.String(s2, "dateTime")) : null,
            end is { } e2 ? ProviderHttp.Instant(ProviderHttp.String(e2, "dateTime")) : null,
            startDay,
            endDay,
            ProviderHttp.Instant(ProviderHttp.String(item, "updated")));
    }

    public async Task<IReadOnlyList<BusyInterval>> FreeBusyAsync(
        string accessToken, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken)
    {
        var body = await ProviderHttp.SendAsync(
            http,
            ProviderHttp.Bearer(HttpMethod.Post, $"{Api}/freeBusy", accessToken, new
            {
                timeMin = ProviderHttp.InstantText(from),
                timeMax = ProviderHttp.InstantText(to),
                items = new[] { new { id = "primary" } },
            }),
            cancellationToken);
        var result = new List<BusyInterval>();
        if (ProviderHttp.Child(body, "calendars") is { } calendars && ProviderHttp.Child(calendars, "primary") is { } primary)
        {
            foreach (var busy in ProviderHttp.Items(primary, "busy"))
            {
                if (ProviderHttp.Instant(ProviderHttp.String(busy, "start")) is { } start && ProviderHttp.Instant(ProviderHttp.String(busy, "end")) is { } end)
                {
                    result.Add(new BusyInterval(start, end));
                }
            }
        }

        return result;
    }

    public async Task RevokeAsync(string token, CancellationToken cancellationToken)
    {
        await ProviderHttp.SendAsync(http, ProviderHttp.Form(RevokeEndpoint, [new("token", token)]), cancellationToken);
    }
}
