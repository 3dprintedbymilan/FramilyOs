using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Framily.Api.Shared.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Testcontainers.PostgreSql;

namespace Framily.Api.Tests;

public abstract class AccountsTestBase : IAsyncLifetime
{
    protected const string BootstrapCode = "bootstrap-test-code";
    protected const string StrongPassword = "correct horse battery";

    private readonly PostgreSqlContainer postgres = new PostgreSqlBuilder("postgres:16-alpine").Build();

    protected ApiFactory Factory { get; private set; } = null!;

    protected virtual Dictionary<string, string?> Settings => [];

    public async Task InitializeAsync()
    {
        await postgres.StartAsync();
        Factory = new ApiFactory { ConnectionString = postgres.GetConnectionString(), Settings = Settings };
        await using var scope = Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<FramilyDbContext>().Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        await Factory.DisposeAsync();
        await postgres.DisposeAsync();
    }

    protected HttpClient NewClient() =>
        Factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true, AllowAutoRedirect = false });

    protected static string NewEmail() => $"user-{Guid.NewGuid():N}@example.test";

    protected static Task<HttpResponseMessage> Register(HttpClient client, string email, string? code, string password = StrongPassword) =>
        client.PostAsJsonAsync("/api/accounts/register", new { email, password, displayName = "Test User", inviteCode = code, locale = "en" });

    protected static Task<HttpResponseMessage> Login(HttpClient client, string email, string password = StrongPassword) =>
        client.PostAsJsonAsync("/api/accounts/login", new { email, password });

    protected async Task<(HttpClient Client, string Email)> SignedInUser()
    {
        var client = NewClient();
        var email = NewEmail();
        Assert.Equal(HttpStatusCode.Created, (await Register(client, email, BootstrapCode)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Login(client, email)).StatusCode);
        return (client, email);
    }

    protected static async Task<string> CreateInvite(HttpClient client, int maxUses = 1)
    {
        var response = await client.PostAsJsonAsync("/api/accounts/invites", new { maxUses });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return body.GetProperty("code").GetString()!;
    }

    protected static string QueryValue(string link, string name)
    {
        var query = System.Web.HttpUtility.ParseQueryString(new Uri(link).Query);
        return query[name]!;
    }
}
