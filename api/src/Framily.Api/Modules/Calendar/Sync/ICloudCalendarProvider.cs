using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Framily.Api.Modules.Calendar.Sync;

public sealed class ICloudCalendarProvider(HttpClient http) : ICalendarProvider
{
    private static readonly Uri Root = new("https://caldav.icloud.com/");
    private static readonly XNamespace Dav = "DAV:";
    private static readonly XNamespace CalDav = "urn:ietf:params:xml:ns:caldav";
    private static readonly XNamespace CalendarServer = "http://calendarserver.org/ns/";
    private static readonly XNamespace Apple = "http://apple.com/ns/ical/";
    private const int MaxRedirects = 3;

    private (string Secret, Uri Home)? discovered;

    public string Name => CalendarSyncRules.ICloud;

    public bool IsConfigured => true;

    public bool UsesStoredSecret => true;

    public bool GrantsBusy(bool requestedBusyScope) => true;

    public static string Secret(string appleId, string appPassword) => $"{appleId}:{appPassword}";

    public static bool IsAllowedHost(Uri uri) =>
        uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps
        && (uri.Host.Equals("icloud.com", StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith(".icloud.com", StringComparison.OrdinalIgnoreCase));

    public Uri BuildAuthorizeUrl(string state, string codeChallenge, string redirectUri, bool includeBusyScope) => throw new NotSupportedException();

    public Task<ProviderTokens> ExchangeCodeAsync(string code, string codeVerifier, string redirectUri, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<ProviderTokens> RefreshAsync(string refreshToken, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task RevokeAsync(string token, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task<IReadOnlyList<BusyInterval>> FreeBusyAsync(string accessToken, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<BusyInterval>>([]);

    private sealed record DavResponse(HttpStatusCode Status, string Body, string? ETag);

    private static string AuthorizationOf(string secret) => Convert.ToBase64String(Encoding.UTF8.GetBytes(secret));

    private static ProviderException Failure(HttpStatusCode status, TimeSpan? retry)
    {
        var code = (int)status;
        var label = $"The provider answered {code}.";
        return status switch
        {
            HttpStatusCode.Unauthorized => new ProviderException(ProviderFailureKind.Unauthorized, label),
            HttpStatusCode.TooManyRequests => new ProviderException(ProviderFailureKind.RateLimited, label, retry),
            HttpStatusCode.NotFound or HttpStatusCode.Gone => new ProviderException(ProviderFailureKind.NotFound, label),
            _ when code >= 500 => new ProviderException(ProviderFailureKind.Transient, label, retry),
            _ => new ProviderException(ProviderFailureKind.Rejected, label),
        };
    }

    private async Task<DavResponse> SendAsync(
        string method, Uri url, string secret, string? body, string? depth, CancellationToken cancellationToken, bool allowNotFound = false)
    {
        for (var hop = 0; hop <= MaxRedirects; hop++)
        {
            if (!IsAllowedHost(url))
            {
                throw new ProviderException(ProviderFailureKind.Rejected, "The provider answered with an unexpected address.");
            }

            using var request = new HttpRequestMessage(new HttpMethod(method), url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", AuthorizationOf(secret));
            if (depth is not null)
            {
                request.Headers.TryAddWithoutValidation("Depth", depth);
            }

            if (body is not null)
            {
                request.Content = new StringContent(body, Encoding.UTF8, method == "PUT" ? "text/calendar" : "application/xml");
            }

            HttpResponseMessage response;
            try
            {
                response = await http.SendAsync(request, cancellationToken);
            }
            catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
            {
                throw new ProviderException(ProviderFailureKind.Transient, "The provider could not be reached.");
            }

            using (response)
            {
                if (response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect
                    && response.Headers.Location is { } location)
                {
                    url = location.IsAbsoluteUri ? location : new Uri(url, location);
                    continue;
                }

                var text = response.Content is null ? "" : await response.Content.ReadAsStringAsync(cancellationToken);
                if (response.IsSuccessStatusCode || (int)response.StatusCode == 207 || (allowNotFound && response.StatusCode == HttpStatusCode.NotFound))
                {
                    return new DavResponse(response.StatusCode, text, response.Headers.ETag?.Tag);
                }

                var retry = response.Headers.RetryAfter?.Delta;
                throw Failure(response.StatusCode, retry);
            }
        }

        throw new ProviderException(ProviderFailureKind.Rejected, "The provider redirects too often.");
    }

    private static XElement? ParseXml(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        try
        {
            using var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            return XDocument.Load(reader).Root;
        }
        catch (XmlException)
        {
            throw new ProviderException(ProviderFailureKind.Rejected, "The provider returned unreadable data.");
        }
    }

    private static Uri Resolve(Uri baseUri, string? href)
    {
        if (string.IsNullOrWhiteSpace(href) || !Uri.TryCreate(baseUri, href.Trim(), out var resolved) || !IsAllowedHost(resolved))
        {
            throw new ProviderException(ProviderFailureKind.Rejected, "The provider answered with an unexpected address.");
        }

        return resolved;
    }

    private async Task<Uri> HomeAsync(string secret, CancellationToken cancellationToken)
    {
        if (discovered is { } known && known.Secret == secret)
        {
            return known.Home;
        }

        const string principalQuery = "<?xml version=\"1.0\"?><d:propfind xmlns:d=\"DAV:\"><d:prop><d:current-user-principal/></d:prop></d:propfind>";
        var principalResponse = await SendAsync("PROPFIND", Root, secret, principalQuery, "0", cancellationToken);
        var principalHref = ParseXml(principalResponse.Body)?.Descendants(Dav + "current-user-principal").Descendants(Dav + "href").FirstOrDefault()?.Value;
        var principal = Resolve(Root, principalHref);

        const string homeQuery = "<?xml version=\"1.0\"?><d:propfind xmlns:d=\"DAV:\" xmlns:c=\"urn:ietf:params:xml:ns:caldav\"><d:prop><c:calendar-home-set/></d:prop></d:propfind>";
        var homeResponse = await SendAsync("PROPFIND", principal, secret, homeQuery, "0", cancellationToken);
        var homeHref = ParseXml(homeResponse.Body)?.Descendants(CalDav + "calendar-home-set").Descendants(Dav + "href").FirstOrDefault()?.Value;
        var home = Resolve(principal, homeHref);
        discovered = (secret, home);
        return home;
    }

    private static string Folder(string calendarId) => calendarId.EndsWith('/') ? calendarId : calendarId + "/";

    private static Uri ResourceUrl(string calendarId, string uid) => new(Folder(calendarId) + Uri.EscapeDataString(uid) + ".ics");

    private static string NormalizeETag(string? tag) => tag is null ? "" : tag.Trim().Trim('"');

    public async Task<string> VerifySecretAsync(string secret, CancellationToken cancellationToken)
    {
        await HomeAsync(secret, cancellationToken);
        var colon = secret.IndexOf(':');
        return colon > 0 ? secret[..colon] : secret;
    }

    public async Task<IReadOnlyList<ExternalCalendar>> ListCalendarsAsync(string accessToken, CancellationToken cancellationToken)
    {
        var home = await HomeAsync(accessToken, cancellationToken);
        const string query = "<?xml version=\"1.0\"?><d:propfind xmlns:d=\"DAV:\" xmlns:c=\"urn:ietf:params:xml:ns:caldav\" xmlns:a=\"http://apple.com/ns/ical/\">"
            + "<d:prop><d:displayname/><d:resourcetype/><c:supported-calendar-component-set/><a:calendar-color/><d:current-user-privilege-set/></d:prop></d:propfind>";
        var response = await SendAsync("PROPFIND", home, accessToken, query, "1", cancellationToken);
        var result = new List<ExternalCalendar>();
        var root = ParseXml(response.Body);
        if (root is null)
        {
            return result;
        }

        foreach (var item in root.Elements(Dav + "response"))
        {
            var properties = item.Descendants(Dav + "prop").FirstOrDefault();
            if (properties is null || properties.Element(Dav + "resourcetype")?.Element(CalDav + "calendar") is null)
            {
                continue;
            }

            var components = properties.Element(CalDav + "supported-calendar-component-set")?.Elements(CalDav + "comp").Select(comp => (string?)comp.Attribute("name")).ToList();
            if (components is { Count: > 0 } && !components.Contains("VEVENT"))
            {
                continue;
            }

            var privileges = properties.Element(Dav + "current-user-privilege-set")?.Descendants().Select(element => element.Name.LocalName).ToList();
            var writable = privileges is null || privileges.Count == 0 || privileges.Intersect(["all", "write", "write-content", "bind"]).Any();
            var id = Folder(Resolve(home, item.Element(Dav + "href")?.Value).AbsoluteUri);
            var color = properties.Element(Apple + "calendar-color")?.Value.Trim();
            var name = properties.Element(Dav + "displayname")?.Value.Trim();
            result.Add(new ExternalCalendar(id, string.IsNullOrEmpty(name) ? "Calendar" : name, false, writable, string.IsNullOrEmpty(color) ? null : color));
        }

        var first = result.FindIndex(calendar => calendar.Writable);
        if (first >= 0)
        {
            result[first] = result[first] with { Primary = true };
        }

        return result;
    }

    public async Task<string> EnsureCalendarAsync(string accessToken, CancellationToken cancellationToken)
    {
        var home = await HomeAsync(accessToken, cancellationToken);
        var url = new Uri(home, Guid.NewGuid().ToString("D").ToUpperInvariant() + "/");
        var body = "<?xml version=\"1.0\"?><c:mkcalendar xmlns:c=\"urn:ietf:params:xml:ns:caldav\" xmlns:d=\"DAV:\"><d:set><d:prop>"
            + $"<d:displayname>{CalendarSyncRules.ExternalCalendarName}</d:displayname>"
            + "<c:supported-calendar-component-set><c:comp name=\"VEVENT\"/></c:supported-calendar-component-set></d:prop></d:set></c:mkcalendar>";
        await SendAsync("MKCALENDAR", url, accessToken, body, null, cancellationToken);
        return url.AbsoluteUri;
    }

    public static string EventBody(OutboundEvent item, string uid, DateTimeOffset stamp)
    {
        var writer = new IcsWriter()
            .Begin("VCALENDAR")
            .Line("VERSION", "2.0")
            .Line("PRODID", "-//Framily//Calendar Sync//EN")
            .Begin("VEVENT")
            .Line("UID", uid)
            .Line("DTSTAMP", IcsWriter.Instant(stamp));
        if (item.AllDay)
        {
            writer.Line("DTSTART;VALUE=DATE", IcsWriter.Day(item.StartDay)).Line("DTEND;VALUE=DATE", IcsWriter.Day(item.EndDayExclusive));
        }
        else
        {
            writer.Line("DTSTART", IcsWriter.Instant(item.Start)).Line("DTEND", IcsWriter.Instant(item.End));
        }

        if (item.YearlyRecurrence)
        {
            writer.Line("RRULE", item.StartDay is { Month: 2, Day: 29 } ? "FREQ=YEARLY;BYMONTH=2;BYMONTHDAY=-1" : "FREQ=YEARLY");
        }

        writer.Text("SUMMARY", item.Title);
        if (!string.IsNullOrWhiteSpace(item.Description))
        {
            writer.Text("DESCRIPTION", item.Description);
        }

        if (!string.IsNullOrWhiteSpace(item.Location))
        {
            writer.Text("LOCATION", item.Location);
        }

        writer.Line("STATUS", item.Tentative ? "TENTATIVE" : "CONFIRMED").Line("TRANSP", item.Free ? "TRANSPARENT" : "OPAQUE");
        if (!string.IsNullOrWhiteSpace(item.SourceUrl))
        {
            writer.Line("URL", item.SourceUrl);
        }

        return writer.End("VEVENT").End("VCALENDAR").ToString();
    }

    public async Task<PushedEvent> UpsertEventAsync(
        string accessToken, string calendarId, string? externalId, OutboundEvent item, CancellationToken cancellationToken)
    {
        var uid = externalId ?? $"{Guid.NewGuid():N}{CalendarSyncRules.FramilyUidSuffix}";
        var response = await SendAsync("PUT", ResourceUrl(calendarId, uid), accessToken, EventBody(item, uid, DateTimeOffset.UtcNow), null, cancellationToken);
        return new PushedEvent(uid, response.ETag is null ? null : NormalizeETag(response.ETag));
    }

    public async Task DeleteEventAsync(string accessToken, string calendarId, string externalId, CancellationToken cancellationToken) =>
        await SendAsync("DELETE", ResourceUrl(calendarId, externalId), accessToken, null, null, cancellationToken, allowNotFound: true);

    public async Task DeleteCalendarAsync(string accessToken, string calendarId, CancellationToken cancellationToken) =>
        await SendAsync("DELETE", new Uri(Folder(calendarId)), accessToken, null, null, cancellationToken, allowNotFound: true);

    private async Task<string?> CtagAsync(string accessToken, string calendarId, CancellationToken cancellationToken)
    {
        const string query = "<?xml version=\"1.0\"?><d:propfind xmlns:d=\"DAV:\" xmlns:cs=\"http://calendarserver.org/ns/\"><d:prop><cs:getctag/></d:prop></d:propfind>";
        var response = await SendAsync("PROPFIND", new Uri(Folder(calendarId)), accessToken, query, "0", cancellationToken);
        return ParseXml(response.Body)?.Descendants(CalendarServer + "getctag").FirstOrDefault()?.Value.Trim();
    }

    private static string QueryBody(DateTimeOffset? from, DateTimeOffset? to)
    {
        var range = from is { } start && to is { } end
            ? $"<c:time-range start=\"{IcsWriter.Instant(start)}\" end=\"{IcsWriter.Instant(end)}\"/>"
            : "";
        return "<?xml version=\"1.0\"?><c:calendar-query xmlns:d=\"DAV:\" xmlns:c=\"urn:ietf:params:xml:ns:caldav\"><d:prop><d:getetag/><c:calendar-data/></d:prop>"
            + $"<c:filter><c:comp-filter name=\"VCALENDAR\"><c:comp-filter name=\"VEVENT\">{range}</c:comp-filter></c:comp-filter></c:filter></c:calendar-query>";
    }

    private async Task<List<(string? ETag, string Data)>> QueryAsync(string accessToken, string calendarId, DateTimeOffset? from, DateTimeOffset? to, CancellationToken cancellationToken)
    {
        var response = await SendAsync("REPORT", new Uri(Folder(calendarId)), accessToken, QueryBody(from, to), "1", cancellationToken);
        var result = new List<(string?, string)>();
        foreach (var item in ParseXml(response.Body)?.Elements(Dav + "response") ?? [])
        {
            var data = item.Descendants(CalDav + "calendar-data").FirstOrDefault()?.Value;
            if (!string.IsNullOrWhiteSpace(data))
            {
                result.Add((item.Descendants(Dav + "getetag").FirstOrDefault()?.Value, data));
            }
        }

        return result;
    }

    public async Task<InboundChanges> ListChangesAsync(string accessToken, string calendarId, string? deltaToken, CancellationToken cancellationToken)
    {
        var ctag = await CtagAsync(accessToken, calendarId, cancellationToken);
        if (ctag is not null && ctag == deltaToken)
        {
            return new InboundChanges([], ctag);
        }

        var changes = new List<InboundChange>();
        var total = 0;
        foreach (var (tag, data) in await QueryAsync(accessToken, calendarId, null, null, cancellationToken))
        {
            foreach (var item in IcsParser.Parse(data).Where(item => item.RecurrenceKey is null))
            {
                total++;
                changes.Add(new InboundChange(
                    item.Uid,
                    item.Cancelled,
                    NormalizeETag(tag),
                    item.Title,
                    item.Location,
                    item.AllDay,
                    item.AllDay ? null : item.Start,
                    item.AllDay ? null : item.End,
                    item.AllDay ? item.StartDay : null,
                    item.AllDay ? item.EndDayExclusive : null,
                    item.Modified));
            }
        }

        return new InboundChanges(changes, ctag, total < IcsParser.MaxEvents);
    }

    public async Task<IReadOnlyList<ExternalItem>> ListWindowAsync(
        string accessToken, string calendarId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken)
    {
        var result = new List<ExternalItem>();
        foreach (var (_, data) in await QueryAsync(accessToken, calendarId, from, to, cancellationToken))
        {
            foreach (var item in IcsParser.Expand(IcsParser.Parse(data), from, to))
            {
                result.Add(new ExternalItem(item.InstanceId, item.Uid, item.Title, item.Location, item.AllDay, item.Start, item.End));
                if (result.Count >= CalendarSyncRules.MaxImportedPerCalendar)
                {
                    return result;
                }
            }
        }

        return result;
    }
}
