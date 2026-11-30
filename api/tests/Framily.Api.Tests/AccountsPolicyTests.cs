using System.Net;
using System.Net.Http.Json;

namespace Framily.Api.Tests;

public sealed class EmailConfirmationTests : AccountsTestBase
{
    protected override Dictionary<string, string?> Settings => new() { ["Accounts:RequireConfirmedEmail"] = "true" };

    [Fact]
    public async Task Unconfirmed_users_cannot_sign_in_until_they_use_the_emailed_link()
    {
        var client = NewClient();
        var email = NewEmail();
        Assert.Equal(HttpStatusCode.Created, (await Register(client, email, BootstrapCode)).StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden, (await Login(client, email)).StatusCode);

        var link = Factory.Emails.LastLink(email, "confirmation");
        var confirm = new { userId = QueryValue(link, "userId"), token = QueryValue(link, "token") };
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync("/api/accounts/email/confirm", confirm)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Login(client, email)).StatusCode);
    }

    [Fact]
    public async Task Tampered_confirmation_tokens_are_rejected()
    {
        var client = NewClient();
        var email = NewEmail();
        await Register(client, email, BootstrapCode);
        var link = Factory.Emails.LastLink(email, "confirmation");

        var response = await client.PostAsJsonAsync("/api/accounts/email/confirm", new { userId = QueryValue(link, "userId"), token = "tampered" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Confirmation_can_be_resent()
    {
        var client = NewClient();
        var email = NewEmail();
        await Register(client, email, BootstrapCode);
        var before = Factory.Emails.Sent.Count;

        var response = await client.PostAsJsonAsync("/api/accounts/email/resend", new { email });

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.True(Factory.Emails.Sent.Count > before);
    }
}

public sealed class OpenRegistrationTests : AccountsTestBase
{
    protected override Dictionary<string, string?> Settings => new() { ["Accounts:Mode"] = "Open" };

    [Fact]
    public async Task Open_mode_allows_registration_without_an_invitation()
    {
        var response = await Register(NewClient(), NewEmail(), null);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }
}

public sealed class RateLimitTests : AccountsTestBase
{
    protected override Dictionary<string, string?> Settings => new() { ["Accounts:AuthRequestsPerMinute"] = "3" };

    [Fact]
    public async Task Auth_endpoints_are_rate_limited_per_client()
    {
        var client = NewClient();
        var statuses = new List<HttpStatusCode>();
        for (var attempt = 0; attempt < 5; attempt++)
        {
            statuses.Add((await Login(client, NewEmail())).StatusCode);
        }

        Assert.Contains(HttpStatusCode.TooManyRequests, statuses);
    }
}
