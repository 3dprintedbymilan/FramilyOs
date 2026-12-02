using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Framily.Api.Modules.Calendar.Sync;

public sealed class MicrosoftCalendarProvider(HttpClient http, IOptions<CalendarSyncOptions> options) : ICalendarProvider
{
    private const string Graph = "https://graph.microsoft.com/v1.0";
    private const string GraphHost = "graph.microsoft.com";
    private const string Scopes = "offline_access User.Read Calendars.ReadWrite";
    private const string EventFields = "id,subject,location,start,end,isAllDay,lastModifiedDateTime,changeKey";
    private const int MaxPages = 40;

    private CalendarSyncOptions.MicrosoftCredentials Credentials => options.Value.Microsoft;

    private string Authority => $"https://login.microsoftonline.com/{Uri.EscapeDataString(string.IsNullOrWhiteSpace(Credentials.Tenant) ? "common" : Credentials.Tenant)}/oauth2/v2.0";

    public string Name => CalendarSyncRules.Microsoft;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(Credentials.ClientId) && !string.IsNullOrWhiteSpace(Credentials.ClientSecret);

    public bool GrantsBusy(bool requestedBusyScope) => true;

    public Uri BuildAuthorizeUrl(string state, string codeChallenge, string redirectUri, bool includeBusyScope)
    {
        var query = new (string Key, string Value)[]
        {
            ("client_id", Credentials.ClientId ?? ""),
            ("response_type", "code"),
            ("redirect_uri", redirectUri),
            ("response_mode", "query"),
            ("scope", Scopes),
            ("state", state),
            ("code_challenge", codeChallenge),
            ("code_challenge_method", "S256"),
            ("prompt", "select_account"),
        };
        return new Uri($"{Authority}/authorize?{string.Join('&', query.Select(pair => $"{pair.Key}={Uri.EscapeDataString(pair.Value)}"))}");
    }

    public async Task<ProviderTokens> ExchangeCodeAsync(string code, string codeVerifier, string redirectUri, CancellationToken cancellationToken)
    {
        var body = await ProviderHttp.SendAsync(http, ProviderHttp.Form($"{Authority}/token",
        [
            new("grant_type", "authorization_code"),
            new("code", code),
            new("code_verifier", codeVerifier),
            new("redirect_uri", redirectUri),
            new("scope", Scopes),
            new("client_id", Credentials.ClientId ?? ""),
            new("client_secret", Credentials.ClientSecret ?? ""),
        ]), cancellationToken);
        var tokens = ReadTokens(body, null);
        var profile = await ProviderHttp.SendAsync(
            http, ProviderHttp.Bearer(HttpMethod.Get, $"{Graph}/me?$select=mail,userPrincipalName", tokens.AccessToken), cancellationToken);
        return tokens with { AccountEmail = ProviderHttp.String(profile, "mail") ?? ProviderHttp.String(profile, "userPrincipalName") };
    }

    public async Task<ProviderTokens> RefreshAsync(string refreshToken, CancellationToken cancellationToken)
    {
        var body = await ProviderHttp.SendAsync(http, ProviderHttp.Form($"{Authority}/token",
        [
            new("grant_type", "refresh_token"),
            new("refresh_token", refreshToken),
            new("scope", Scopes),
            new("client_id", Credentials.ClientId ?? ""),
            new("client_secret", Credentials.ClientSecret ?? ""),
        ]), cancellationToken);
        return ReadTokens(body, refreshToken);
    }

    private static ProviderTokens ReadTokens(JsonElement body, string? fallbackRefresh)
    {
        var access = ProviderHttp.String(body, "access_token")
            ?? throw new ProviderException(ProviderFailureKind.Rejected, "The provider returned no access token.");
        return new ProviderTokens(
            access,
            ProviderHttp.String(body, "refresh_token") ?? fallbackRefresh,
            DateTimeOffset.UtcNow.AddSeconds(ProviderHttp.ExpiresIn(body)),
            null);
    }

    private static HttpRequestMessage Graphed(HttpMethod method, string url, string accessToken, object? body = null)
    {
        var request = ProviderHttp.Bearer(method, url, accessToken, body);
        request.Headers.TryAddWithoutValidation("Prefer", "outlook.timezone=\"UTC\"");
        return request;
    }

    public async Task<IReadOnlyList<ExternalCalendar>> ListCalendarsAsync(string accessToken, CancellationToken cancellationToken)
    {
        var result = new List<ExternalCalendar>();
        var url = $"{Graph}/me/calendars?$select=id,name,isDefaultCalendar,canEdit,hexColor&$top=100";
        for (var page = 0; page < MaxPages; page++)
        {
            var body = await ProviderHttp.SendAsync(http, Graphed(HttpMethod.Get, url, accessToken), cancellationToken);
            foreach (var item in ProviderHttp.Items(body, "value"))
            {
                if (ProviderHttp.String(item, "id") is not { } id)
                {
                    continue;
                }

                var color = ProviderHttp.String(item, "hexColor");
                result.Add(new ExternalCalendar(
                    id,
                    ProviderHttp.String(item, "name") ?? id,
                    item.TryGetProperty("isDefaultCalendar", out var primary) && primary.ValueKind == JsonValueKind.True,
                    item.TryGetProperty("canEdit", out var edit) && edit.ValueKind == JsonValueKind.True,
                    string.IsNullOrEmpty(color) ? null : color));
            }

            var next = ProviderHttp.String(body, "@odata.nextLink");
            if (next is null)
            {
                return result;
            }

            if (!IsGraphUrl(next))
            {
                throw new ProviderException(ProviderFailureKind.Rejected, "The provider returned an unexpected link.");
            }

            url = next;
        }

        throw new ProviderException(ProviderFailureKind.Transient, "The provider returned too many pages.");
    }

    public async Task<IReadOnlyList<ExternalItem>> ListWindowAsync(
        string accessToken, string calendarId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken)
    {
        var result = new List<ExternalItem>();
        var url = $"{Graph}/me/calendars/{Uri.EscapeDataString(calendarId)}/calendarView?startDateTime={Uri.EscapeDataString(ProviderHttp.InstantText(from))}"
            + $"&endDateTime={Uri.EscapeDataString(ProviderHttp.InstantText(to))}&$select=id,seriesMasterId,subject,location,start,end,isAllDay,isCancelled&$top=100";
        for (var page = 0; page < MaxPages; page++)
        {
            var body = await ProviderHttp.SendAsync(http, Graphed(HttpMethod.Get, url, accessToken), cancellationToken);
            foreach (var item in ProviderHttp.Items(body, "value"))
            {
                if (ReadItem(item) is { } read)
                {
                    result.Add(read);
                }
            }

            var next = ProviderHttp.String(body, "@odata.nextLink");
            if (next is null || result.Count >= CalendarSyncRules.MaxImportedPerCalendar)
            {
                return result;
            }

            if (!IsGraphUrl(next))
            {
                throw new ProviderException(ProviderFailureKind.Rejected, "The provider returned an unexpected link.");
            }

            url = next;
        }

        throw new ProviderException(ProviderFailureKind.Transient, "The provider returned too many pages.");
    }

    public static ExternalItem? ReadItem(JsonElement item)
    {
        if (item.TryGetProperty("isCancelled", out var cancelled) && cancelled.ValueKind == JsonValueKind.True
            || ReadChange(item) is not { Deleted: false } change || change.Start is not { } start || change.End is not { } end)
        {
            return null;
        }

        return new ExternalItem(
            change.ExternalId, ProviderHttp.String(item, "seriesMasterId") ?? change.ExternalId, change.Title ?? "", change.Location, change.AllDay, start, end);
    }

    public async Task<string> EnsureCalendarAsync(string accessToken, CancellationToken cancellationToken)
    {
        var body = await ProviderHttp.SendAsync(
            http, Graphed(HttpMethod.Post, $"{Graph}/me/calendars", accessToken, new { name = CalendarSyncRules.ExternalCalendarName }), cancellationToken);
        return ProviderHttp.String(body, "id") ?? throw new ProviderException(ProviderFailureKind.Rejected, "The provider returned no calendar id.");
    }

    public static object EventBody(OutboundEvent item)
    {
        var allDayStart = item.StartDay.ToDateTime(TimeOnly.MinValue);
        var allDayEnd = item.EndDayExclusive.ToDateTime(TimeOnly.MinValue);
        return new
        {
            subject = item.Title,
            body = item.Description is null ? null : new { contentType = "text", content = item.Description },
            location = new { displayName = item.Location ?? "" },
            isAllDay = item.AllDay,
            start = new
            {
                dateTime = item.AllDay ? Local(allDayStart) : Local(item.Start.UtcDateTime),
                timeZone = "UTC",
            },
            end = new
            {
                dateTime = item.AllDay ? Local(allDayEnd) : Local(item.End.UtcDateTime),
                timeZone = "UTC",
            },
            showAs = item.Free ? "free" : item.Tentative ? "tentative" : "busy",
            recurrence = item.YearlyRecurrence
                ? new
                {
                    pattern = new { type = "absoluteYearly", interval = 1, dayOfMonth = item.StartDay.Day, month = item.StartDay.Month },
                    range = new { type = "noEnd", startDate = ProviderHttp.DayText(item.StartDay) },
                }
                : null,
        };
    }

    private static string Local(DateTime value) => value.ToString("yyyy-MM-dd'T'HH:mm:ss.0000000", CultureInfo.InvariantCulture);

    public async Task<PushedEvent> UpsertEventAsync(
        string accessToken, string calendarId, string? externalId, OutboundEvent item, CancellationToken cancellationToken)
    {
        if (externalId is not null)
        {
            try
            {
                var updated = await ProviderHttp.SendAsync(
                    http,
                    Graphed(HttpMethod.Patch, $"{Graph}/me/events/{Uri.EscapeDataString(externalId)}", accessToken, EventBody(item)),
                    cancellationToken);
                return ReadPushed(updated, externalId);
            }
            catch (ProviderException exception) when (exception.Kind is ProviderFailureKind.NotFound or ProviderFailureKind.DeltaExpired)
            {
            }
        }

        var created = await ProviderHttp.SendAsync(
            http, Graphed(HttpMethod.Post, $"{Graph}/me/calendars/{Uri.EscapeDataString(calendarId)}/events", accessToken, EventBody(item)), cancellationToken);
        return ReadPushed(created, null);
    }

    private static PushedEvent ReadPushed(JsonElement body, string? fallbackId) =>
        new(ProviderHttp.String(body, "id") ?? fallbackId ?? throw new ProviderException(ProviderFailureKind.Rejected, "The provider returned no event id."),
            ProviderHttp.String(body, "changeKey"));

    public async Task DeleteEventAsync(string accessToken, string calendarId, string externalId, CancellationToken cancellationToken)
    {
        try
        {
            await ProviderHttp.SendAsync(
                http, Graphed(HttpMethod.Delete, $"{Graph}/me/events/{Uri.EscapeDataString(externalId)}", accessToken), cancellationToken);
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
                http, Graphed(HttpMethod.Delete, $"{Graph}/me/calendars/{Uri.EscapeDataString(calendarId)}", accessToken), cancellationToken);
        }
        catch (ProviderException exception) when (exception.Kind is ProviderFailureKind.NotFound or ProviderFailureKind.DeltaExpired)
        {
        }
    }

    private static bool IsGraphUrl(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.Host == GraphHost;

    public async Task<InboundChanges> ListChangesAsync(string accessToken, string calendarId, string? deltaToken, CancellationToken cancellationToken)
    {
        var url = IsGraphUrl(deltaToken)
            ? deltaToken!
            : $"{Graph}/me/calendars/{Uri.EscapeDataString(calendarId)}/events/delta?$select={EventFields}";
        var changes = new List<InboundChange>();
        for (var page = 0; page < MaxPages; page++)
        {
            var body = await ProviderHttp.SendAsync(http, Graphed(HttpMethod.Get, url, accessToken), cancellationToken);
            changes.AddRange(ProviderHttp.Items(body, "value").Select(ReadChange).OfType<InboundChange>());
            var next = ProviderHttp.String(body, "@odata.nextLink");
            if (next is null)
            {
                return new InboundChanges(changes, ProviderHttp.String(body, "@odata.deltaLink"));
            }

            if (!IsGraphUrl(next))
            {
                throw new ProviderException(ProviderFailureKind.Rejected, "The provider returned an unexpected link.");
            }

            url = next;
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

        if (item.TryGetProperty("@removed", out _))
        {
            return new InboundChange(id, true, null, null, null, false, null, null, null, null, null);
        }

        var allDay = item.TryGetProperty("isAllDay", out var flag) && flag.ValueKind == JsonValueKind.True;
        var start = ProviderHttp.Child(item, "start") is { } s ? ProviderHttp.Instant(ProviderHttp.String(s, "dateTime")) : null;
        var end = ProviderHttp.Child(item, "end") is { } e ? ProviderHttp.Instant(ProviderHttp.String(e, "dateTime")) : null;
        var location = ProviderHttp.Child(item, "location") is { } l ? ProviderHttp.String(l, "displayName") : null;
        return new InboundChange(
            id,
            false,
            ProviderHttp.String(item, "changeKey"),
            ProviderHttp.String(item, "subject"),
            string.IsNullOrWhiteSpace(location) ? null : location,
            allDay,
            start,
            end,
            allDay && start is { } startInstant ? DateOnly.FromDateTime(startInstant.UtcDateTime) : null,
            allDay && end is { } endInstant ? DateOnly.FromDateTime(endInstant.UtcDateTime) : null,
            ProviderHttp.Instant(ProviderHttp.String(item, "lastModifiedDateTime")));
    }

    public async Task<IReadOnlyList<BusyInterval>> FreeBusyAsync(
        string accessToken, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken)
    {
        var url = $"{Graph}/me/calendarView?startDateTime={Uri.EscapeDataString(ProviderHttp.InstantText(from))}&endDateTime={Uri.EscapeDataString(ProviderHttp.InstantText(to))}&$select=start,end,showAs&$top=100";
        var result = new List<BusyInterval>();
        for (var page = 0; page < MaxPages; page++)
        {
            var body = await ProviderHttp.SendAsync(http, Graphed(HttpMethod.Get, url, accessToken), cancellationToken);
            foreach (var item in ProviderHttp.Items(body, "value"))
            {
                if (ProviderHttp.String(item, "showAs") == "free")
                {
                    continue;
                }

                var start = ProviderHttp.Child(item, "start") is { } s ? ProviderHttp.Instant(ProviderHttp.String(s, "dateTime")) : null;
                var end = ProviderHttp.Child(item, "end") is { } e ? ProviderHttp.Instant(ProviderHttp.String(e, "dateTime")) : null;
                if (start is not null && end is not null)
                {
                    result.Add(new BusyInterval(start.Value, end.Value));
                }
            }

            var next = ProviderHttp.String(body, "@odata.nextLink");
            if (next is null || !IsGraphUrl(next))
            {
                break;
            }

            url = next;
        }

        return result;
    }

    public Task RevokeAsync(string token, CancellationToken cancellationToken) => Task.CompletedTask;
}
