using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Framily.Api.Modules.Accounts;
using Framily.Api.Shared.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Framily.Api.Tests;

public sealed class AccountsApiTests : AccountsTestBase
{
    [Fact]
    public async Task Registration_without_an_invitation_is_rejected()
    {
        var response = await Register(NewClient(), NewEmail(), null);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("inviteCode", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Registration_with_a_random_code_is_rejected()
    {
        var response = await Register(NewClient(), NewEmail(), "not-a-real-code");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Bootstrap_code_registers_a_user_who_can_sign_in_and_read_the_profile()
    {
        var (client, email) = await SignedInUser();

        var profile = await client.GetFromJsonAsync<JsonElement>("/api/accounts/me");

        Assert.Equal(email, profile.GetProperty("email").GetString());
        Assert.Equal("Test User", profile.GetProperty("displayName").GetString());
    }

    [Fact]
    public async Task Profile_requires_authentication()
    {
        var response = await NewClient().GetAsync("/api/accounts/me");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Logout_ends_the_session()
    {
        var (client, _) = await SignedInUser();

        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/api/accounts/logout", null)).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/accounts/me")).StatusCode);
    }

    [Fact]
    public async Task Weak_passwords_and_bad_emails_are_rejected()
    {
        var client = NewClient();

        Assert.Equal(HttpStatusCode.BadRequest, (await Register(client, NewEmail(), BootstrapCode, "short")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Register(client, "not-an-email", BootstrapCode)).StatusCode);
    }

    [Fact]
    public async Task Duplicate_email_is_rejected_without_consuming_the_invitation()
    {
        var (inviter, email) = await SignedInUser();
        var code = await CreateInvite(inviter);

        var duplicate = await Register(NewClient(), email, code);
        var valid = await Register(NewClient(), NewEmail(), code);

        Assert.Equal(HttpStatusCode.BadRequest, duplicate.StatusCode);
        Assert.Equal(HttpStatusCode.Created, valid.StatusCode);
    }

    [Fact]
    public async Task Wrong_password_is_unauthorized_and_five_failures_lock_the_account()
    {
        var (_, email) = await SignedInUser();
        var client = NewClient();

        for (var attempt = 0; attempt < 4; attempt++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await Login(client, email, "wrong password!!")).StatusCode);
        }

        Assert.Equal(HttpStatusCode.Locked, (await Login(client, email, "wrong password!!")).StatusCode);
        Assert.Equal(HttpStatusCode.Locked, (await Login(client, email)).StatusCode);
    }

    [Fact]
    public async Task Unknown_user_gets_the_same_error_as_a_wrong_password()
    {
        var response = await Login(NewClient(), NewEmail());

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Signed_in_user_can_invite_a_friend_and_the_invitation_is_single_use()
    {
        var (inviter, _) = await SignedInUser();
        var code = await CreateInvite(inviter);

        var first = await Register(NewClient(), NewEmail(), code);
        var second = await Register(NewClient(), NewEmail(), code);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, second.StatusCode);
    }

    [Fact]
    public async Task Revoked_invitations_cannot_be_used()
    {
        var (inviter, _) = await SignedInUser();
        var code = await CreateInvite(inviter);
        var invites = await inviter.GetFromJsonAsync<JsonElement>("/api/accounts/invites");
        var id = invites[0].GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.NoContent, (await inviter.DeleteAsync($"/api/accounts/invites/{id}")).StatusCode);

        Assert.Equal(HttpStatusCode.BadRequest, (await Register(NewClient(), NewEmail(), code)).StatusCode);
    }

    [Fact]
    public async Task Expired_invitations_cannot_be_used()
    {
        var (inviter, _) = await SignedInUser();
        var code = await CreateInvite(inviter);
        await using (var scope = Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FramilyDbContext>();
            var hash = InviteService.Hash(code);
            await db.RegistrationInvites.Where(invite => invite.CodeHash == hash)
                .ExecuteUpdateAsync(setters => setters.SetProperty(invite => invite.ExpiresAt, DateTimeOffset.UtcNow.AddDays(-1)));
        }

        Assert.Equal(HttpStatusCode.BadRequest, (await Register(NewClient(), NewEmail(), code)).StatusCode);
    }

    [Fact]
    public async Task Parallel_registrations_cannot_overspend_a_single_use_invitation()
    {
        var (inviter, _) = await SignedInUser();
        var code = await CreateInvite(inviter);

        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Register(NewClient(), NewEmail(), code)));

        Assert.Equal(1, results.Count(result => result.StatusCode == HttpStatusCode.Created));
    }

    [Fact]
    public async Task Password_reset_replaces_the_password_and_the_link_works_once()
    {
        var (_, email) = await SignedInUser();
        var client = NewClient();

        Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsJsonAsync("/api/accounts/password/forgot", new { email })).StatusCode);
        var link = Factory.Emails.LastLink(email, "reset");
        var token = QueryValue(link, "token");
        var reset = new { email, token, newPassword = "a brand new passphrase" };

        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync("/api/accounts/password/reset", reset)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Login(client, email)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Login(client, email, "a brand new passphrase")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/accounts/password/reset", reset)).StatusCode);
    }

    [Fact]
    public async Task Forgot_password_does_not_reveal_whether_an_account_exists()
    {
        var response = await NewClient().PostAsJsonAsync("/api/accounts/password/forgot", new { email = NewEmail() });

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
    }

    [Fact]
    public async Task Garbage_reset_token_is_rejected()
    {
        var (_, email) = await SignedInUser();

        var response = await NewClient().PostAsJsonAsync("/api/accounts/password/reset", new { email, token = "garbage", newPassword = "another long passphrase" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Profile_can_be_updated_and_invalid_values_are_rejected()
    {
        var (client, _) = await SignedInUser();

        var ok = await client.PutAsJsonAsync("/api/accounts/me", new { displayName = "Jamie", birthday = "1994-05-12", locale = "nl", theme = "dark" });
        var profile = await client.GetFromJsonAsync<JsonElement>("/api/accounts/me");

        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal("Jamie", profile.GetProperty("displayName").GetString());
        Assert.Equal("nl", profile.GetProperty("locale").GetString());
        Assert.Equal("dark", profile.GetProperty("theme").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync("/api/accounts/me", new { displayName = "", locale = "en" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync("/api/accounts/me", new { displayName = "Jamie", locale = "fr" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync("/api/accounts/me", new { displayName = "Jamie", birthday = "2999-01-01" })).StatusCode);
    }

    [Fact]
    public async Task Avatar_uploads_only_accept_small_images_for_the_owner()
    {
        var (client, _) = await SignedInUser();

        var ok = await client.PostAsJsonAsync("/api/accounts/me/avatar/upload-url", new { contentType = "image/png", sizeBytes = 1024 });
        var badType = await client.PostAsJsonAsync("/api/accounts/me/avatar/upload-url", new { contentType = "video/mp4", sizeBytes = 1024 });
        var tooBig = await client.PostAsJsonAsync("/api/accounts/me/avatar/upload-url", new { contentType = "image/png", sizeBytes = 6 * 1024 * 1024 });
        var foreignKey = await client.PutAsJsonAsync("/api/accounts/me/avatar", new { key = $"avatars/{Guid.NewGuid()}/x" });

        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, badType.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, tooBig.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, foreignKey.StatusCode);
    }

    [Fact]
    public async Task Export_returns_the_profile_as_a_download()
    {
        var (client, email) = await SignedInUser();

        var response = await client.GetAsync("/api/accounts/me/export");
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("attachment", response.Content.Headers.ContentDisposition?.ToString());
        Assert.Equal(email, body.GetProperty("profile").GetProperty("email").GetString());
    }

    [Fact]
    public async Task Deleting_the_account_needs_the_password_and_removes_the_user()
    {
        var (client, email) = await SignedInUser();

        var wrong = await client.SendAsync(new HttpRequestMessage(HttpMethod.Delete, "/api/accounts/me") { Content = JsonContent.Create(new { password = "nope nope nope" }) });
        Assert.Equal(HttpStatusCode.Forbidden, wrong.StatusCode);

        var deleted = await client.SendAsync(new HttpRequestMessage(HttpMethod.Delete, "/api/accounts/me") { Content = JsonContent.Create(new { password = StrongPassword }) });
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/accounts/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Login(NewClient(), email)).StatusCode);
    }

    [Fact]
    public async Task Sessions_of_a_deleted_account_stop_working_on_other_devices()
    {
        var (client, email) = await SignedInUser();
        var otherDevice = NewClient();
        Assert.Equal(HttpStatusCode.NoContent, (await Login(otherDevice, email)).StatusCode);

        await client.SendAsync(new HttpRequestMessage(HttpMethod.Delete, "/api/accounts/me") { Content = JsonContent.Create(new { password = StrongPassword }) });

        Assert.Equal(HttpStatusCode.Unauthorized, (await otherDevice.GetAsync("/api/accounts/me")).StatusCode);
    }
}
