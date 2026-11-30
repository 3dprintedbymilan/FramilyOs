using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Framily.Api.Shared.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Framily.Api.Tests;

public sealed record TestUser(HttpClient Client, string Email, Guid Id);

public abstract class SpacesTestBase : AccountsTestBase
{
    protected async Task<TestUser> NewUser()
    {
        var (client, email) = await SignedInUser();
        var profile = await client.GetFromJsonAsync<JsonElement>("/api/accounts/me");
        return new TestUser(client, email, profile.GetProperty("id").GetGuid());
    }

    protected static async Task<JsonElement> Body(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>();

    protected static async Task<string?> ErrorCode(HttpResponseMessage response)
    {
        var body = await Body(response);
        return body.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    protected static async Task<Guid> CreateSpace(TestUser owner, string type = "Friends", string name = "Test space")
    {
        var response = await owner.Client.PostAsJsonAsync("/api/spaces", new { name, type });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await Body(response)).GetProperty("id").GetGuid();
    }

    protected static async Task<(Guid Id, string Code)> CreateSpaceInvite(TestUser admin, Guid spaceId, int maxUses = 1, int expiresInDays = 7)
    {
        var response = await admin.Client.PostAsJsonAsync($"/api/spaces/{spaceId}/invites", new { maxUses, expiresInDays });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await Body(response);
        return (body.GetProperty("id").GetGuid(), body.GetProperty("code").GetString()!);
    }

    protected static Task<HttpResponseMessage> JoinWith(TestUser user, string code) =>
        user.Client.PostAsync($"/api/spaces/invites/{code}/join", null);

    protected static async Task JoinSpace(TestUser owner, Guid spaceId, TestUser user, string role = "Member")
    {
        var (_, code) = await CreateSpaceInvite(owner, spaceId);
        Assert.Equal(HttpStatusCode.OK, (await JoinWith(user, code)).StatusCode);
        if (role != "Member")
        {
            var response = await owner.Client.PutAsJsonAsync($"/api/spaces/{spaceId}/members/{user.Id}/role", new { role });
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }
    }

    protected static async Task<string?> RoleOf(TestUser asker, Guid spaceId, Guid userId)
    {
        var members = await asker.Client.GetFromJsonAsync<JsonElement>($"/api/spaces/{spaceId}/members");
        return members.EnumerateArray()
            .Where(member => member.GetProperty("userId").GetGuid() == userId)
            .Select(member => member.GetProperty("role").GetString())
            .FirstOrDefault();
    }

    protected async Task<T> WithDb<T>(Func<FramilyDbContext, Task<T>> action)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<FramilyDbContext>());
    }

    protected Task<bool> AuditContains(string action, Guid spaceId) =>
        WithDb(db => db.AuditEntries.AnyAsync(entry => entry.Action == action && entry.SpaceId == spaceId));
}
