using System.Net;
using System.Text;
using System.Text.Json;
using Framily.Api.Modules.Calendar.Sync;
using Microsoft.Extensions.Options;

namespace Framily.Api.Tests;

public sealed class StubHandler : HttpMessageHandler
{
    private readonly Queue<Func<HttpRequestMessage, HttpResponseMessage>> responses = new();

    public List<(HttpMethod Method, string Url, string Body, string? Authorization)> Requests { get; } = [];

    public StubHandler Reply(HttpStatusCode status, string body = "{}", Action<HttpResponseMessage>? configure = null)
    {
        responses.Enqueue(_ =>
        {
            var response = new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            configure?.Invoke(response);
            return response;
        });
        return this;
    }

    public StubHandler Fail()
    {
        responses.Enqueue(_ => throw new HttpRequestException("network down"));
        return this;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        Requests.Add((request.Method, request.RequestUri!.AbsoluteUri, body, request.Headers.Authorization?.ToString()));
        return responses.Dequeue()(request);
    }
}

public sealed class CalendarProviderTests
{
    private static readonly OutboundEvent Timed = new(
        "Barbecue", "Bring food", "Garden", false,
        new DateTimeOffset(2027, 6, 1, 17, 0, 0, TimeSpan.Zero), new DateTimeOffset(2027, 6, 1, 19, 0, 0, TimeSpan.Zero),
        new DateOnly(2027, 6, 1), new DateOnly(2027, 6, 2), true, false, false, "https://framily.test/e/1");

    private static readonly OutboundEvent Yearly = new(
        "Anna's birthday", null, null, true,
        new DateTimeOffset(1992, 2, 29, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(1992, 3, 1, 0, 0, 0, TimeSpan.Zero),
        new DateOnly(1992, 2, 29), new DateOnly(1992, 3, 1), false, true, true, null);

    private static IOptions<CalendarSyncOptions> Settings() => Options.Create(new CalendarSyncOptions
    {
        Google = { ClientId = "google-client", ClientSecret = "google-shh" },
        Microsoft = { ClientId = "ms-client", ClientSecret = "ms-shh", Tenant = "contoso" },
    });

    private static GoogleCalendarProvider Google(StubHandler handler) => new(new HttpClient(handler), Settings());

    private static MicrosoftCalendarProvider Microsoft(StubHandler handler) => new(new HttpClient(handler), Settings());

    private static string IdToken(string email)
    {
        var payload = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{{\"email\":\"{email}\"}}")).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return $"header.{payload}.signature";
    }

    [Fact]
    public void Providers_are_only_configured_with_both_a_client_id_and_a_secret()
    {
        Assert.True(Google(new StubHandler()).IsConfigured);
        var empty = Options.Create(new CalendarSyncOptions { Google = { ClientId = "x" } });
        Assert.False(new GoogleCalendarProvider(new HttpClient(), empty).IsConfigured);
        Assert.False(new MicrosoftCalendarProvider(new HttpClient(), empty).IsConfigured);
    }

    [Fact]
    public void Google_authorize_url_uses_pkce_offline_access_and_only_asks_for_busy_when_needed()
    {
        var plain = Google(new StubHandler()).BuildAuthorizeUrl("st", "ch", "https://framily.test/cb", false).AbsoluteUri;
        var busy = Google(new StubHandler()).BuildAuthorizeUrl("st", "ch", "https://framily.test/cb", true).AbsoluteUri;

        Assert.StartsWith("https://accounts.google.com/o/oauth2/v2/auth?", plain);
        Assert.Contains("code_challenge=ch", plain);
        Assert.Contains("code_challenge_method=S256", plain);
        Assert.Contains("access_type=offline", plain);
        Assert.Contains("state=st", plain);
        Assert.Contains("calendar.app.created", plain);
        Assert.Contains("calendar.events", plain);
        Assert.Contains("calendar.readonly", plain);
        Assert.DoesNotContain("freebusy", busy);
        Assert.DoesNotContain("google-shh", plain);
    }

    [Fact]
    public void Microsoft_authorize_url_uses_the_tenant_and_least_privilege_scopes()
    {
        var url = Microsoft(new StubHandler()).BuildAuthorizeUrl("st", "ch", "https://framily.test/cb", false).AbsoluteUri;

        Assert.StartsWith("https://login.microsoftonline.com/contoso/oauth2/v2.0/authorize?", url);
        Assert.Contains("offline_access%20User.Read%20Calendars.ReadWrite", url);
        Assert.Contains("code_challenge_method=S256", url);
        Assert.DoesNotContain("ms-shh", url);
    }

    [Fact]
    public async Task Google_code_exchange_sends_the_verifier_and_reads_the_email_from_the_id_token()
    {
        var handler = new StubHandler().Reply(HttpStatusCode.OK, $"{{\"access_token\":\"a\",\"refresh_token\":\"r\",\"expires_in\":120,\"id_token\":\"{IdToken("anna@example.test")}\"}}");

        var tokens = await Google(handler).ExchangeCodeAsync("the-code", "the-verifier", "https://framily.test/cb", CancellationToken.None);

        Assert.Equal("a", tokens.AccessToken);
        Assert.Equal("r", tokens.RefreshToken);
        Assert.Equal("anna@example.test", tokens.AccountEmail);
        Assert.True(tokens.ExpiresAt < DateTimeOffset.UtcNow.AddMinutes(3));
        var request = Assert.Single(handler.Requests);
        Assert.Equal("https://oauth2.googleapis.com/token", request.Url);
        Assert.Contains("code_verifier=the-verifier", request.Body);
        Assert.Contains("grant_type=authorization_code", request.Body);
        Assert.Contains("client_secret=google-shh", request.Body);
    }

    [Fact]
    public async Task Microsoft_code_exchange_reads_the_account_email_from_graph()
    {
        var handler = new StubHandler()
            .Reply(HttpStatusCode.OK, "{\"access_token\":\"a\",\"refresh_token\":\"r\",\"expires_in\":3600}")
            .Reply(HttpStatusCode.OK, "{\"mail\":null,\"userPrincipalName\":\"anna@contoso.test\"}");

        var tokens = await Microsoft(handler).ExchangeCodeAsync("c", "v", "https://framily.test/cb", CancellationToken.None);

        Assert.Equal("anna@contoso.test", tokens.AccountEmail);
        Assert.Equal("https://login.microsoftonline.com/contoso/oauth2/v2.0/token", handler.Requests[0].Url);
        Assert.Equal("Bearer a", handler.Requests[1].Authorization);
    }

    [Theory]
    [InlineData("google")]
    [InlineData("microsoft")]
    public async Task An_invalid_grant_on_refresh_means_the_user_must_reconnect_and_never_echoes_secrets(string provider)
    {
        var handler = new StubHandler().Reply(HttpStatusCode.BadRequest, "{\"error\":\"invalid_grant\",\"error_description\":\"Token has been revoked refresh-secret\"}");
        ICalendarProvider client = provider == "google" ? Google(handler) : Microsoft(handler);

        var failure = await Assert.ThrowsAsync<ProviderException>(() => client.RefreshAsync("refresh-secret", CancellationToken.None));

        Assert.Equal(ProviderFailureKind.Unauthorized, failure.Kind);
        Assert.DoesNotContain("secret", failure.Message);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, ProviderFailureKind.Unauthorized)]
    [InlineData(HttpStatusCode.TooManyRequests, ProviderFailureKind.RateLimited)]
    [InlineData(HttpStatusCode.InternalServerError, ProviderFailureKind.Transient)]
    [InlineData(HttpStatusCode.BadGateway, ProviderFailureKind.Transient)]
    [InlineData(HttpStatusCode.BadRequest, ProviderFailureKind.Rejected)]
    [InlineData(HttpStatusCode.Gone, ProviderFailureKind.DeltaExpired)]
    public async Task Http_statuses_are_mapped_to_failure_kinds(HttpStatusCode status, ProviderFailureKind expected)
    {
        var handler = new StubHandler().Reply(status, "{\"error\":{\"code\":400,\"message\":\"private message\"}}", response => response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(30)));

        var failure = await Assert.ThrowsAsync<ProviderException>(() => Google(handler).ListChangesAsync("token", "cal", null, CancellationToken.None));

        Assert.Equal(expected, failure.Kind);
        Assert.DoesNotContain("private message", failure.Message);
        if (expected == ProviderFailureKind.RateLimited)
        {
            Assert.Equal(TimeSpan.FromSeconds(30), failure.RetryAfter);
        }
    }

    [Fact]
    public async Task A_google_rate_limit_reported_as_403_is_treated_as_rate_limited()
    {
        var handler = new StubHandler().Reply(HttpStatusCode.Forbidden, "{\"error\":{\"errors\":[{\"reason\":\"userRateLimitExceeded\"}]}}");

        var failure = await Assert.ThrowsAsync<ProviderException>(() => Google(handler).FreeBusyAsync("t", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(1), CancellationToken.None));

        Assert.Equal(ProviderFailureKind.RateLimited, failure.Kind);
    }

    [Fact]
    public async Task A_network_failure_is_transient()
    {
        var failure = await Assert.ThrowsAsync<ProviderException>(() => Google(new StubHandler().Fail()).EnsureCalendarAsync("t", CancellationToken.None));

        Assert.Equal(ProviderFailureKind.Transient, failure.Kind);
    }

    [Fact]
    public async Task Google_creates_the_calendar_and_upserts_events_with_the_expected_body()
    {
        var handler = new StubHandler()
            .Reply(HttpStatusCode.OK, "{\"id\":\"cal@group\"}")
            .Reply(HttpStatusCode.OK, "{\"id\":\"ev1\",\"etag\":\"\\\"e1\\\"\"}")
            .Reply(HttpStatusCode.OK, "{\"id\":\"ev1\",\"etag\":\"\\\"e2\\\"\"}")
            .Reply(HttpStatusCode.NotFound)
            .Reply(HttpStatusCode.OK, "{\"id\":\"ev2\",\"etag\":\"\\\"e3\\\"\"}");
        var provider = Google(handler);

        Assert.Equal("cal@group", await provider.EnsureCalendarAsync("tok", CancellationToken.None));
        var created = await provider.UpsertEventAsync("tok", "cal@group", null, Timed, CancellationToken.None);
        var updated = await provider.UpsertEventAsync("tok", "cal@group", created.ExternalId, Timed, CancellationToken.None);
        var recreated = await provider.UpsertEventAsync("tok", "cal@group", "gone", Timed, CancellationToken.None);

        Assert.Equal("{\"summary\":\"Framily\"}", handler.Requests[0].Body);
        Assert.Equal(HttpMethod.Post, handler.Requests[1].Method);
        Assert.Equal("https://www.googleapis.com/calendar/v3/calendars/cal%40group/events", handler.Requests[1].Url);
        Assert.Equal(HttpMethod.Put, handler.Requests[2].Method);
        Assert.EndsWith("/events/ev1", handler.Requests[2].Url);
        Assert.Equal("Bearer tok", handler.Requests[1].Authorization);
        using var body = JsonDocument.Parse(handler.Requests[1].Body);
        var root = body.RootElement;
        Assert.Equal("Barbecue", root.GetProperty("summary").GetString());
        Assert.Equal("Garden", root.GetProperty("location").GetString());
        Assert.Equal("tentative", root.GetProperty("status").GetString());
        Assert.Equal("opaque", root.GetProperty("transparency").GetString());
        Assert.Equal("2027-06-01T17:00:00Z", root.GetProperty("start").GetProperty("dateTime").GetString());
        Assert.Equal("UTC", root.GetProperty("start").GetProperty("timeZone").GetString());
        Assert.Equal("\"e2\"", updated.ETag);
        Assert.Equal("ev2", recreated.ExternalId);
        Assert.Equal(HttpMethod.Post, handler.Requests[4].Method);
    }

    [Fact]
    public void Google_all_day_birthdays_use_dates_free_time_and_a_yearly_rule_that_survives_leap_days()
    {
        using var body = JsonDocument.Parse(JsonSerializer.Serialize(GoogleCalendarProvider.EventBody(Yearly), ProviderHttp.Json));
        var root = body.RootElement;

        Assert.Equal("1992-02-29", root.GetProperty("start").GetProperty("date").GetString());
        Assert.Equal("1992-03-01", root.GetProperty("end").GetProperty("date").GetString());
        Assert.Equal("transparent", root.GetProperty("transparency").GetString());
        Assert.Equal("RRULE:FREQ=YEARLY;BYMONTH=2;BYMONTHDAY=-1", root.GetProperty("recurrence")[0].GetString());
        Assert.False(root.TryGetProperty("location", out _));
        Assert.False(root.TryGetProperty("description", out _));
    }

    [Fact]
    public async Task Google_delta_listing_follows_pages_and_maps_changes_and_deletions()
    {
        var handler = new StubHandler()
            .Reply(HttpStatusCode.OK, "{\"nextPageToken\":\"p2\",\"items\":[{\"id\":\"a\",\"etag\":\"\\\"1\\\"\",\"summary\":\"Title\",\"location\":\"Here\",\"updated\":\"2027-01-01T10:00:00.000Z\",\"start\":{\"dateTime\":\"2027-06-01T19:00:00+02:00\"},\"end\":{\"dateTime\":\"2027-06-01T21:00:00+02:00\"}}]}")
            .Reply(HttpStatusCode.OK, "{\"nextSyncToken\":\"next\",\"items\":[{\"id\":\"b\",\"status\":\"cancelled\"},{\"id\":\"c\",\"etag\":\"\\\"3\\\"\",\"summary\":\"Day\",\"start\":{\"date\":\"2027-07-01\"},\"end\":{\"date\":\"2027-07-02\"}}]}");

        var result = await Google(handler).ListChangesAsync("tok", "cal", "old", CancellationToken.None);

        Assert.Equal("next", result.NextToken);
        Assert.Equal(3, result.Changes.Count);
        var first = result.Changes[0];
        Assert.Equal("Title", first.Title);
        Assert.Equal("Here", first.Location);
        Assert.Equal(new DateTimeOffset(2027, 6, 1, 17, 0, 0, TimeSpan.Zero), first.Start);
        Assert.False(first.AllDay);
        Assert.True(result.Changes[1].Deleted);
        Assert.True(result.Changes[2].AllDay);
        Assert.Equal(new DateOnly(2027, 7, 1), result.Changes[2].StartDay);
        Assert.Contains("syncToken=old", handler.Requests[0].Url);
        Assert.Contains("pageToken=p2", handler.Requests[1].Url);
    }

    [Fact]
    public async Task Google_free_busy_returns_only_intervals()
    {
        var handler = new StubHandler().Reply(HttpStatusCode.OK, "{\"calendars\":{\"primary\":{\"busy\":[{\"start\":\"2027-06-01T10:00:00Z\",\"end\":\"2027-06-01T11:00:00Z\"}]}}}");

        var busy = await Google(handler).FreeBusyAsync("tok", new DateTimeOffset(2027, 6, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2027, 6, 2, 0, 0, 0, TimeSpan.Zero), CancellationToken.None);

        var item = Assert.Single(busy);
        Assert.Equal(new DateTimeOffset(2027, 6, 1, 10, 0, 0, TimeSpan.Zero), item.Start);
        Assert.Contains("\"primary\"", handler.Requests[0].Body);
    }

    [Fact]
    public async Task Google_deleting_a_missing_event_is_fine_and_revoking_posts_the_token()
    {
        var handler = new StubHandler().Reply(HttpStatusCode.NotFound).Reply(HttpStatusCode.Gone).Reply(HttpStatusCode.OK);
        var provider = Google(handler);

        await provider.DeleteEventAsync("tok", "cal", "ev", CancellationToken.None);
        await provider.DeleteCalendarAsync("tok", "cal", CancellationToken.None);
        await provider.RevokeAsync("refresh-token", CancellationToken.None);

        Assert.Equal("https://oauth2.googleapis.com/revoke", handler.Requests[2].Url);
        Assert.Contains("token=refresh-token", handler.Requests[2].Body);
    }

    [Fact]
    public async Task Microsoft_upserts_events_in_utc_and_maps_the_show_as_state()
    {
        var handler = new StubHandler()
            .Reply(HttpStatusCode.OK, "{\"id\":\"cal1\"}")
            .Reply(HttpStatusCode.OK, "{\"id\":\"ev1\",\"changeKey\":\"k1\"}")
            .Reply(HttpStatusCode.OK, "{\"id\":\"ev1\",\"changeKey\":\"k2\"}")
            .Reply(HttpStatusCode.NotFound)
            .Reply(HttpStatusCode.OK, "{\"id\":\"ev9\",\"changeKey\":\"k9\"}");
        var provider = Microsoft(handler);

        Assert.Equal("cal1", await provider.EnsureCalendarAsync("tok", CancellationToken.None));
        var created = await provider.UpsertEventAsync("tok", "cal1", null, Timed, CancellationToken.None);
        var updated = await provider.UpsertEventAsync("tok", "cal1", created.ExternalId, Yearly, CancellationToken.None);
        var recreated = await provider.UpsertEventAsync("tok", "cal1", "gone", Timed, CancellationToken.None);

        Assert.Equal("https://graph.microsoft.com/v1.0/me/calendars/cal1/events", handler.Requests[1].Url);
        using var body = JsonDocument.Parse(handler.Requests[1].Body);
        var root = body.RootElement;
        Assert.Equal("tentative", root.GetProperty("showAs").GetString());
        Assert.Equal("UTC", root.GetProperty("start").GetProperty("timeZone").GetString());
        Assert.Equal("2027-06-01T17:00:00.0000000", root.GetProperty("start").GetProperty("dateTime").GetString());
        Assert.Equal("Garden", root.GetProperty("location").GetProperty("displayName").GetString());
        Assert.Equal("k2", updated.ETag);
        Assert.Equal(HttpMethod.Patch, handler.Requests[2].Method);
        using var yearly = JsonDocument.Parse(handler.Requests[2].Body);
        Assert.Equal("free", yearly.RootElement.GetProperty("showAs").GetString());
        Assert.True(yearly.RootElement.GetProperty("isAllDay").GetBoolean());
        Assert.Equal("absoluteYearly", yearly.RootElement.GetProperty("recurrence").GetProperty("pattern").GetProperty("type").GetString());
        Assert.Equal("ev9", recreated.ExternalId);
    }

    [Fact]
    public async Task Microsoft_delta_follows_links_maps_removals_and_returns_the_delta_link()
    {
        var handler = new StubHandler()
            .Reply(HttpStatusCode.OK, "{\"@odata.nextLink\":\"https://graph.microsoft.com/v1.0/next\",\"value\":[{\"id\":\"a\",\"changeKey\":\"k\",\"subject\":\"Title\",\"isAllDay\":false,\"location\":{\"displayName\":\"Here\"},\"start\":{\"dateTime\":\"2027-06-01T17:00:00.0000000\",\"timeZone\":\"UTC\"},\"end\":{\"dateTime\":\"2027-06-01T18:00:00.0000000\",\"timeZone\":\"UTC\"},\"lastModifiedDateTime\":\"2027-01-01T10:00:00Z\"}]}")
            .Reply(HttpStatusCode.OK, "{\"@odata.deltaLink\":\"https://graph.microsoft.com/v1.0/delta?token=t\",\"value\":[{\"id\":\"b\",\"@removed\":{\"reason\":\"deleted\"}},{\"id\":\"c\",\"changeKey\":\"k3\",\"subject\":\"Day\",\"isAllDay\":true,\"start\":{\"dateTime\":\"2027-07-01T00:00:00.0000000\"},\"end\":{\"dateTime\":\"2027-07-02T00:00:00.0000000\"}}]}");

        var result = await Microsoft(handler).ListChangesAsync("tok", "cal1", null, CancellationToken.None);

        Assert.Equal("https://graph.microsoft.com/v1.0/delta?token=t", result.NextToken);
        Assert.Equal("Title", result.Changes[0].Title);
        Assert.Equal("Here", result.Changes[0].Location);
        Assert.Equal(new DateTimeOffset(2027, 6, 1, 17, 0, 0, TimeSpan.Zero), result.Changes[0].Start);
        Assert.True(result.Changes[1].Deleted);
        Assert.Equal(new DateOnly(2027, 7, 1), result.Changes[2].StartDay);
        Assert.Equal(new DateOnly(2027, 7, 2), result.Changes[2].EndDayExclusive);
        Assert.Contains("/me/calendars/cal1/events/delta", handler.Requests[0].Url);
    }

    [Fact]
    public async Task Microsoft_never_follows_links_to_other_hosts()
    {
        var handler = new StubHandler().Reply(HttpStatusCode.OK, "{\"@odata.nextLink\":\"https://evil.example/steal\",\"value\":[]}");

        var failure = await Assert.ThrowsAsync<ProviderException>(() => Microsoft(handler).ListChangesAsync("tok", "cal1", null, CancellationToken.None));

        Assert.Equal(ProviderFailureKind.Rejected, failure.Kind);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Microsoft_ignores_a_stored_delta_token_that_points_to_another_host()
    {
        var handler = new StubHandler().Reply(HttpStatusCode.OK, "{\"@odata.deltaLink\":\"https://graph.microsoft.com/v1.0/delta?token=t\",\"value\":[]}");

        await Microsoft(handler).ListChangesAsync("tok", "cal1", "https://evil.example/x", CancellationToken.None);

        Assert.StartsWith("https://graph.microsoft.com/", handler.Requests[0].Url);
    }

    [Fact]
    public async Task Microsoft_free_busy_skips_free_items()
    {
        var handler = new StubHandler().Reply(HttpStatusCode.OK, "{\"value\":[{\"showAs\":\"busy\",\"start\":{\"dateTime\":\"2027-06-01T10:00:00.0000000\"},\"end\":{\"dateTime\":\"2027-06-01T11:00:00.0000000\"}},{\"showAs\":\"free\",\"start\":{\"dateTime\":\"2027-06-01T12:00:00.0000000\"},\"end\":{\"dateTime\":\"2027-06-01T13:00:00.0000000\"}}]}");

        var busy = await Microsoft(handler).FreeBusyAsync("tok", new DateTimeOffset(2027, 6, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2027, 6, 2, 0, 0, 0, TimeSpan.Zero), CancellationToken.None);

        var item = Assert.Single(busy);
        Assert.Equal(new DateTimeOffset(2027, 6, 1, 10, 0, 0, TimeSpan.Zero), item.Start);
    }

    [Fact]
    public void The_sync_hash_changes_with_every_pushed_field()
    {
        var baseline = CalendarSyncPlanner.Hash(Timed);

        Assert.Equal(baseline, CalendarSyncPlanner.Hash(Timed with { }));
        Assert.NotEqual(baseline, CalendarSyncPlanner.Hash(Timed with { Title = "Other" }));
        Assert.NotEqual(baseline, CalendarSyncPlanner.Hash(Timed with { Location = null }));
        Assert.NotEqual(baseline, CalendarSyncPlanner.Hash(Timed with { Tentative = false }));
        Assert.NotEqual(baseline, CalendarSyncPlanner.Hash(Timed with { End = Timed.End.AddHours(1) }));
    }
}
