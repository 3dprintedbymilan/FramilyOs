using System.Net;
using System.Text;
using Framily.Api.Modules.Calendar.Sync;
using Microsoft.Extensions.Options;

namespace Framily.Api.Tests;

public sealed class ICloudProviderTests
{
    private sealed record Seen(string Method, string Url, string? Authorization, string? Body);

    private sealed class DavHandler(Func<HttpRequestMessage, string?, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<Seen> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add(new Seen(request.Method.Method, request.RequestUri!.AbsoluteUri, request.Headers.Authorization?.ToString(), body));
            return respond(request, body);
        }
    }

    private static HttpResponseMessage Multi(string xml) =>
        new((HttpStatusCode)207) { Content = new StringContent(xml, Encoding.UTF8, "application/xml") };

    private const string Secret = "me@icloud.com:abcd-efgh-ijkl-mnop";

    private static HttpResponseMessage Discovery(HttpRequestMessage request) => request.RequestUri!.AbsolutePath switch
    {
        "/" => Multi("<d:multistatus xmlns:d=\"DAV:\"><d:response><d:propstat><d:prop><d:current-user-principal><d:href>/123/principal/</d:href></d:current-user-principal></d:prop></d:propstat></d:response></d:multistatus>"),
        "/123/principal/" => Multi("<d:multistatus xmlns:d=\"DAV:\" xmlns:c=\"urn:ietf:params:xml:ns:caldav\"><d:response><d:propstat><d:prop><c:calendar-home-set><d:href>https://p12-caldav.icloud.com/123/calendars/</d:href></c:calendar-home-set></d:prop></d:propstat></d:response></d:multistatus>"),
        _ => new HttpResponseMessage(HttpStatusCode.NotFound),
    };

    [Fact]
    public async Task Discovery_and_the_calendar_list_use_basic_auth_and_skip_task_lists_and_read_only_calendars()
    {
        var handler = new DavHandler((request, body) => request.RequestUri!.AbsolutePath == "/123/calendars/"
            ? Multi("""
                <d:multistatus xmlns:d="DAV:" xmlns:c="urn:ietf:params:xml:ns:caldav" xmlns:a="http://apple.com/ns/ical/">
                 <d:response><d:href>/123/calendars/home/</d:href><d:propstat><d:prop><d:displayname>Home</d:displayname>
                  <d:resourcetype><d:collection/><c:calendar/></d:resourcetype>
                  <c:supported-calendar-component-set><c:comp name="VEVENT"/></c:supported-calendar-component-set>
                  <a:calendar-color>#FF0000FF</a:calendar-color>
                  <d:current-user-privilege-set><d:privilege><d:all/></d:privilege></d:current-user-privilege-set></d:prop></d:propstat></d:response>
                 <d:response><d:href>/123/calendars/reminders/</d:href><d:propstat><d:prop><d:displayname>Reminders</d:displayname>
                  <d:resourcetype><d:collection/><c:calendar/></d:resourcetype>
                  <c:supported-calendar-component-set><c:comp name="VTODO"/></c:supported-calendar-component-set></d:prop></d:propstat></d:response>
                 <d:response><d:href>/123/calendars/shared/</d:href><d:propstat><d:prop><d:displayname>Family</d:displayname>
                  <d:resourcetype><d:collection/><c:calendar/></d:resourcetype>
                  <c:supported-calendar-component-set><c:comp name="VEVENT"/></c:supported-calendar-component-set>
                  <d:current-user-privilege-set><d:privilege><d:read/></d:privilege></d:current-user-privilege-set></d:prop></d:propstat></d:response>
                 <d:response><d:href>/123/calendars/inbox/</d:href><d:propstat><d:prop><d:resourcetype><d:collection/></d:resourcetype></d:prop></d:propstat></d:response>
                </d:multistatus>
                """)
            : Discovery(request));
        var provider = new ICloudCalendarProvider(new HttpClient(handler));

        var calendars = await provider.ListCalendarsAsync(Secret, CancellationToken.None);

        Assert.Equal(2, calendars.Count);
        var home = calendars[0];
        Assert.Equal("https://p12-caldav.icloud.com/123/calendars/home/", home.Id);
        Assert.Equal("Home", home.Name);
        Assert.True(home.Writable);
        Assert.True(home.Primary);
        Assert.Equal("#FF0000FF", home.Color);
        Assert.False(calendars[1].Writable);
        Assert.All(handler.Requests, seen => Assert.Equal("Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(Secret)), seen.Authorization));
    }

    [Fact]
    public async Task A_wrong_password_is_unauthorized_and_a_foreign_host_is_never_contacted()
    {
        var wrong = new ICloudCalendarProvider(new HttpClient(new DavHandler((request, body) => new HttpResponseMessage(HttpStatusCode.Unauthorized))));
        Assert.Equal(ProviderFailureKind.Unauthorized, (await Assert.ThrowsAsync<ProviderException>(() => wrong.VerifySecretAsync(Secret, CancellationToken.None))).Kind);

        var evil = new DavHandler((request, body) => request.RequestUri!.AbsolutePath == "/"
            ? Multi("<d:multistatus xmlns:d=\"DAV:\"><d:response><d:propstat><d:prop><d:current-user-principal><d:href>https://evil.example.com/p/</d:href></d:current-user-principal></d:prop></d:propstat></d:response></d:multistatus>")
            : new HttpResponseMessage(HttpStatusCode.OK));
        await Assert.ThrowsAsync<ProviderException>(() => new ICloudCalendarProvider(new HttpClient(evil)).VerifySecretAsync(Secret, CancellationToken.None));
        Assert.DoesNotContain(evil.Requests, seen => seen.Url.Contains("evil.example.com"));

        var redirect = new DavHandler((request, body) => new HttpResponseMessage(HttpStatusCode.Redirect) { Headers = { Location = new Uri("https://evil.example.com/steal") } });
        await Assert.ThrowsAsync<ProviderException>(() => new ICloudCalendarProvider(new HttpClient(redirect)).VerifySecretAsync(Secret, CancellationToken.None));
        Assert.DoesNotContain(redirect.Requests, seen => seen.Url.Contains("evil.example.com"));
    }

    [Fact]
    public async Task Events_are_written_and_deleted_by_uid_with_put_and_delete()
    {
        var handler = new DavHandler((request, body) => request.Method.Method == "PUT"
            ? new HttpResponseMessage(HttpStatusCode.Created) { Headers = { ETag = new System.Net.Http.Headers.EntityTagHeaderValue("\"tag-1\"") } }
            : new HttpResponseMessage(request.Method.Method == "DELETE" ? HttpStatusCode.NoContent : HttpStatusCode.NotFound));
        var provider = new ICloudCalendarProvider(new HttpClient(handler));
        var start = new DateTimeOffset(2026, 7, 4, 18, 0, 0, TimeSpan.Zero);
        var item = new OutboundEvent("Barbecue, again", "Bring food", "Garden", false, start, start.AddHours(2), DateOnly.FromDateTime(start.UtcDateTime), DateOnly.FromDateTime(start.UtcDateTime).AddDays(1), true, false, false, "https://framily.test/e");

        var pushed = await provider.UpsertEventAsync(Secret, "https://p12-caldav.icloud.com/123/calendars/home/", null, item, CancellationToken.None);

        Assert.EndsWith(CalendarSyncRules.FramilyUidSuffix, pushed.ExternalId);
        Assert.Equal("tag-1", pushed.ETag);
        var put = Assert.Single(handler.Requests);
        Assert.Equal("PUT", put.Method);
        Assert.Equal($"https://p12-caldav.icloud.com/123/calendars/home/{Uri.EscapeDataString(pushed.ExternalId)}.ics", put.Url);
        Assert.Contains("SUMMARY:Barbecue\\, again", put.Body);
        Assert.Contains("DTSTART:20260704T180000Z", put.Body);
        Assert.Contains($"UID:{pushed.ExternalId}", put.Body);
        Assert.Contains("STATUS:TENTATIVE", put.Body);

        await provider.DeleteEventAsync(Secret, "https://p12-caldav.icloud.com/123/calendars/home/", pushed.ExternalId, CancellationToken.None);
        Assert.Equal("DELETE", handler.Requests[1].Method);
        Assert.Equal(put.Url, handler.Requests[1].Url);
        await provider.DeleteEventAsync(Secret, "https://p12-caldav.icloud.com/123/calendars/home/", "gone@framily", CancellationToken.None);
    }

    [Fact]
    public void Yearly_all_day_items_are_written_with_a_recurrence_rule()
    {
        var day = new DateOnly(2000, 2, 29);
        var item = new OutboundEvent("Birthday", null, null, true, new DateTimeOffset(2000, 2, 29, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2000, 3, 1, 0, 0, 0, TimeSpan.Zero), day, day.AddDays(1), false, true, true, null);

        var text = ICloudCalendarProvider.EventBody(item, "x@framily", DateTimeOffset.UnixEpoch);

        Assert.Contains("DTSTART;VALUE=DATE:20000229", text);
        Assert.Contains("RRULE:FREQ=YEARLY;BYMONTH=2;BYMONTHDAY=-1", text);
        Assert.Contains("TRANSP:TRANSPARENT", text);
    }

    [Fact]
    public async Task The_import_window_expands_recurring_events_and_the_change_check_uses_the_ctag()
    {
        const string data = "BEGIN:VCALENDAR\r\nBEGIN:VEVENT\r\nUID:w@x\r\nDTSTART:20260105T080000Z\r\nDTEND:20260105T090000Z\r\nRRULE:FREQ=WEEKLY;COUNT=3\r\nSUMMARY:Gym\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n";
        var handler = new DavHandler((request, body) => request.Method.Method switch
        {
            "REPORT" => Multi($"<d:multistatus xmlns:d=\"DAV:\" xmlns:c=\"urn:ietf:params:xml:ns:caldav\"><d:response><d:propstat><d:prop><d:getetag>\"e1\"</d:getetag><c:calendar-data>{data}</c:calendar-data></d:prop></d:propstat></d:response></d:multistatus>"),
            "PROPFIND" => Multi("<d:multistatus xmlns:d=\"DAV:\" xmlns:cs=\"http://calendarserver.org/ns/\"><d:response><d:propstat><d:prop><cs:getctag>ctag-7</cs:getctag></d:prop></d:propstat></d:response></d:multistatus>"),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound),
        });
        var provider = new ICloudCalendarProvider(new HttpClient(handler));
        var calendar = "https://p12-caldav.icloud.com/123/calendars/home/";

        var window = await provider.ListWindowAsync(Secret, calendar, new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 1, 20, 0, 0, 0, TimeSpan.Zero), CancellationToken.None);
        Assert.Equal(3, window.Count);
        Assert.All(window, item => Assert.Equal("w@x", item.SeriesId));
        Assert.Contains("time-range", handler.Requests.Single(seen => seen.Method == "REPORT").Body);

        var first = await provider.ListChangesAsync(Secret, calendar, null, CancellationToken.None);
        Assert.Equal("ctag-7", first.NextToken);
        Assert.True(first.Complete);
        var change = Assert.Single(first.Changes);
        Assert.Equal("w@x", change.ExternalId);
        Assert.Equal("e1", change.ETag);

        var unchanged = await provider.ListChangesAsync(Secret, calendar, "ctag-7", CancellationToken.None);
        Assert.Empty(unchanged.Changes);
        Assert.False(unchanged.Complete);
    }

    [Fact]
    public void The_google_authorize_url_asks_for_the_existing_calendar_scopes()
    {
        var provider = new GoogleCalendarProvider(new HttpClient(), Options.Create(new CalendarSyncOptions { Google = { ClientId = "id", ClientSecret = "secret" } }));

        var url = provider.BuildAuthorizeUrl("state", "challenge", "https://x.test/cb", false).AbsoluteUri;

        Assert.Contains(Uri.EscapeDataString("https://www.googleapis.com/auth/calendar.events"), url);
        Assert.Contains(Uri.EscapeDataString("https://www.googleapis.com/auth/calendar.readonly"), url);
        Assert.DoesNotContain("freebusy", url);
    }
}
