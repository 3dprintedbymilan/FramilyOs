using System.Net;
using System.Text;
using Framily.Api.Modules.Calendar.Sync;

namespace Framily.Api.Tests;

public sealed class IcsLinkSafetyTests
{
    private const string Calendar = "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nEND:VCALENDAR\r\n";

    private sealed class ScriptedHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            return Task.FromResult(respond(request));
        }
    }

    private sealed class StallingHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(TimeSpan.FromMinutes(5), cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }

    private static HttpResponseMessage Redirect(string to) =>
        new(HttpStatusCode.Found) { Headers = { Location = new Uri(to, UriKind.RelativeOrAbsolute) } };

    private static HttpResponseMessage Ok(string body = Calendar) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "text/calendar") };

    [Theory]
    [InlineData("0.0.0.0")]
    [InlineData("10.1.2.3")]
    [InlineData("100.64.0.1")]
    [InlineData("127.0.0.1")]
    [InlineData("127.255.255.254")]
    [InlineData("169.254.169.254")]
    [InlineData("172.16.0.1")]
    [InlineData("172.31.255.255")]
    [InlineData("192.168.1.1")]
    [InlineData("198.18.0.1")]
    [InlineData("224.0.0.1")]
    [InlineData("255.255.255.255")]
    [InlineData("::")]
    [InlineData("::1")]
    [InlineData("fc00::1")]
    [InlineData("fd00:ec2::254")]
    [InlineData("fe80::1")]
    [InlineData("ff02::1")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("::ffff:169.254.169.254")]
    [InlineData("64:ff9b::a00:1")]
    [InlineData("2002:7f00:1::1")]
    [InlineData("2001:db8::1")]
    public void Private_loopback_link_local_and_metadata_addresses_are_blocked(string address) =>
        Assert.True(PublicNetworkGuard.IsBlocked(IPAddress.Parse(address)));

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("1.1.1.1")]
    [InlineData("172.15.0.1")]
    [InlineData("172.32.0.1")]
    [InlineData("100.63.255.255")]
    [InlineData("2606:4700:4700::1111")]
    [InlineData("::ffff:8.8.8.8")]
    public void Public_addresses_are_allowed(string address) =>
        Assert.False(PublicNetworkGuard.IsBlocked(IPAddress.Parse(address)));

    [Theory]
    [InlineData("https://example.com/cal.ics", true)]
    [InlineData("webcal://example.com/cal.ics", true)]
    [InlineData("webcals://example.com/cal.ics", true)]
    [InlineData("http://example.com/cal.ics", false)]
    [InlineData("ftp://example.com/cal.ics", false)]
    [InlineData("file:///etc/passwd", false)]
    [InlineData("https://user:pass@example.com/cal.ics", false)]
    [InlineData("https://example.com:8443/cal.ics", false)]
    [InlineData("https://localhost/cal.ics", false)]
    [InlineData("https://calendar.localhost/cal.ics", false)]
    [InlineData("https://127.0.0.1/cal.ics", false)]
    [InlineData("https://[::1]/cal.ics", false)]
    [InlineData("https://169.254.169.254/latest/meta-data", false)]
    [InlineData("https://[::ffff:10.0.0.1]/cal.ics", false)]
    [InlineData("", false)]
    [InlineData("not a url", false)]
    public void Only_public_https_links_are_accepted(string input, bool accepted) =>
        Assert.Equal(accepted, IcsLinkFetcher.Normalize(input) is not null);

    [Fact]
    public void A_webcal_link_is_converted_to_https() =>
        Assert.Equal("https://example.com/cal.ics", IcsLinkFetcher.Normalize("webcal://example.com/cal.ics")!.AbsoluteUri);

    [Fact]
    public async Task A_redirect_to_a_private_address_is_refused_without_a_second_request()
    {
        var handler = new ScriptedHandler(request => Redirect("https://169.254.169.254/latest/meta-data"));
        var fetcher = new IcsLinkFetcher(new HttpClient(handler));

        var failure = await Assert.ThrowsAsync<ProviderException>(() => fetcher.FetchAsync(new Uri("https://example.com/a.ics"), CancellationToken.None));

        Assert.Equal(ProviderFailureKind.Rejected, failure.Kind);
        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData("http://example.com/plain.ics")]
    [InlineData("https://localhost/a.ics")]
    [InlineData("https://[::1]/a.ics")]
    public async Task A_redirect_to_http_or_loopback_is_refused(string target)
    {
        var handler = new ScriptedHandler(request => Redirect(target));
        var fetcher = new IcsLinkFetcher(new HttpClient(handler));

        await Assert.ThrowsAsync<ProviderException>(() => fetcher.FetchAsync(new Uri("https://example.com/a.ics"), CancellationToken.None));

        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task At_most_three_redirects_are_followed_and_relative_ones_work()
    {
        var hops = 0;
        var handler = new ScriptedHandler(request => ++hops <= 3 ? Redirect("/next" + hops) : Ok());
        var fetcher = new IcsLinkFetcher(new HttpClient(handler));
        Assert.Contains("BEGIN:VCALENDAR", await fetcher.FetchAsync(new Uri("https://example.com/a.ics"), CancellationToken.None));
        Assert.Equal(4, handler.Requests.Count);
        Assert.Equal("https://example.com/next3", handler.Requests[3].AbsoluteUri);

        var endless = new ScriptedHandler(request => Redirect("/again"));
        var failure = await Assert.ThrowsAsync<ProviderException>(() => new IcsLinkFetcher(new HttpClient(endless)).FetchAsync(new Uri("https://example.com/a.ics"), CancellationToken.None));
        Assert.Equal(ProviderFailureKind.Rejected, failure.Kind);
        Assert.Equal(IcsLinkFetcher.MaxRedirects + 1, endless.Requests.Count);
    }

    [Fact]
    public async Task A_body_over_five_megabytes_is_refused_even_without_a_content_length()
    {
        var big = Calendar + new string('x', IcsLinkFetcher.MaxBytes);
        var handler = new ScriptedHandler(request => new HttpResponseMessage(HttpStatusCode.OK) { Content = new PushStreamLikeContent(big) });
        var fetcher = new IcsLinkFetcher(new HttpClient(handler));

        var failure = await Assert.ThrowsAsync<ProviderException>(() => fetcher.FetchAsync(new Uri("https://example.com/a.ics"), CancellationToken.None));

        Assert.Equal(ProviderFailureKind.Rejected, failure.Kind);
    }

    private sealed class PushStreamLikeContent(string text) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => stream.WriteAsync(Encoding.UTF8.GetBytes(text)).AsTask();

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    [Fact]
    public async Task Something_that_is_not_a_calendar_is_refused()
    {
        var fetcher = new IcsLinkFetcher(new HttpClient(new ScriptedHandler(request => Ok("<html>nope</html>"))));

        await Assert.ThrowsAsync<ProviderException>(() => fetcher.FetchAsync(new Uri("https://example.com/a.ics"), CancellationToken.None));
    }

    [Fact]
    public async Task A_server_error_is_transient_and_a_missing_file_is_rejected()
    {
        var down = new IcsLinkFetcher(new HttpClient(new ScriptedHandler(request => new HttpResponseMessage(HttpStatusCode.BadGateway))));
        Assert.Equal(ProviderFailureKind.Transient, (await Assert.ThrowsAsync<ProviderException>(() => down.FetchAsync(new Uri("https://example.com/a.ics"), CancellationToken.None))).Kind);

        var missing = new IcsLinkFetcher(new HttpClient(new ScriptedHandler(request => new HttpResponseMessage(HttpStatusCode.NotFound))));
        Assert.Equal(ProviderFailureKind.Rejected, (await Assert.ThrowsAsync<ProviderException>(() => missing.FetchAsync(new Uri("https://example.com/a.ics"), CancellationToken.None))).Kind);
    }

    [Fact]
    public async Task A_stalled_server_times_out_within_the_limit()
    {
        var fetcher = new IcsLinkFetcher(new HttpClient(new StallingHandler()) { Timeout = System.Threading.Timeout.InfiniteTimeSpan });
        var started = DateTimeOffset.UtcNow;

        var failure = await Assert.ThrowsAsync<ProviderException>(() => fetcher.FetchAsync(new Uri("https://example.com/a.ics"), CancellationToken.None));

        Assert.Equal(ProviderFailureKind.Transient, failure.Kind);
        Assert.True(DateTimeOffset.UtcNow - started < TimeSpan.FromSeconds(20));
    }

    [Fact]
    public async Task Errors_never_contain_the_link()
    {
        var fetcher = new IcsLinkFetcher(new HttpClient(new ScriptedHandler(request => new HttpResponseMessage(HttpStatusCode.Forbidden))));

        var failure = await Assert.ThrowsAsync<ProviderException>(() => fetcher.FetchAsync(new Uri("https://example.com/secret-token-123/a.ics"), CancellationToken.None));

        Assert.DoesNotContain("secret-token-123", failure.Message);
    }

    [Theory]
    [InlineData("localhost")]
    [InlineData("127.0.0.1")]
    [InlineData("169.254.169.254")]
    public async Task The_connection_itself_refuses_blocked_addresses_so_dns_tricks_cannot_bypass_the_url_check(string host)
    {
        using var client = new HttpClient(PublicNetworkGuard.CreateHandler()) { Timeout = TimeSpan.FromSeconds(5) };

        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync($"https://{host}/a.ics"));
    }

    [Fact]
    public async Task A_hostname_that_resolves_to_a_private_address_is_refused_at_connect_time()
    {
        using var client = new HttpClient(new SocketsHttpHandler
        {
            ConnectCallback = (context, token) => PublicNetworkGuard.ConnectAsync(context, token, (_, _) => Task.FromResult(new[] { IPAddress.Parse("10.0.0.5") })),
        });

        var failure = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("https://rebind.example.com/a.ics"));

        Assert.Contains("not allowed", failure.Message);
    }

    [Fact]
    public async Task A_hostname_with_one_private_answer_among_public_ones_is_refused()
    {
        using var client = new HttpClient(new SocketsHttpHandler
        {
            ConnectCallback = (context, token) => PublicNetworkGuard.ConnectAsync(context, token, (_, _) => Task.FromResult(new[] { IPAddress.Parse("8.8.8.8"), IPAddress.Parse("192.168.0.1") })),
        });

        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("https://mixed.example.com/a.ics"));
    }
}
