using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Framily.Api.Modules.Calendar.Sync;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Framily.Api.Tests;

public abstract class CalendarSyncTestBase : CalendarTestBase
{
    protected FakeCalendarProvider Google => Factory.Calendars.Google;

    protected FakeCalendarProvider Microsoft => Factory.Calendars.Microsoft;

    protected static Dictionary<string, object?> EventBody(string title, DateTimeOffset startsAt, string? location = "Garden") => new()
    {
        ["title"] = title,
        ["description"] = "Bring food",
        ["startsAt"] = startsAt,
        ["timeZone"] = "Europe/Brussels",
        ["allDay"] = false,
        ["location"] = location,
    };

    protected static async Task<Guid> CreateEventId(TestUser user, Guid spaceId, Dictionary<string, object?> body)
    {
        var response = await user.Client.PostAsJsonAsync($"/api/spaces/{spaceId}/events", body);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"create event answered {(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.GetProperty("id").GetGuid();
    }

    protected static Task<HttpResponseMessage> Rsvp(TestUser user, Guid spaceId, Guid eventId, string status) =>
        user.Client.PutAsJsonAsync($"/api/spaces/{spaceId}/events/{eventId}/rsvp", new { status });

    protected static string State(string authorizeUrl) => QueryValue(authorizeUrl, "state");

    protected static async Task<string> StartUrl(TestUser user, string provider = "google", bool showBusy = false)
    {
        var response = await user.Client.PostAsync($"/api/calendar/connections/{provider}/start{(showBusy ? "?showBusy=true" : "")}", null);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"start answered {(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.GetProperty("authorizeUrl").GetString()!;
    }

    protected static Task<HttpResponseMessage> Callback(HttpClient client, string state, string provider = "google", string code = "good-code") =>
        client.GetAsync($"/api/calendar/connections/{provider}/callback?code={Uri.EscapeDataString(code)}&state={Uri.EscapeDataString(state)}");

    protected static void AssertRedirect(HttpResponseMessage response, string expected)
    {
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(expected, response.Headers.Location?.OriginalString);
    }

    protected async Task<Guid> Connect(TestUser user, string provider = "google", bool showBusy = false)
    {
        var state = State(await StartUrl(user, provider, showBusy));
        AssertRedirect(await Callback(user.Client, state, provider), "/profile?calendar=connected");
        return await WithDb(db => db.CalendarConnections.Where(row => row.UserId == user.Id && row.Provider == provider).Select(row => row.Id).SingleAsync());
    }

    protected Task<CalendarConnection> LoadConnection(Guid id) =>
        WithDb(db => db.CalendarConnections.AsNoTracking().SingleAsync(row => row.Id == id));

    protected async Task Sync()
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<CalendarSyncService>().SyncDueAsync(CancellationToken.None);
    }

    protected async Task SyncOne(Guid connectionId)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<CalendarSyncService>().SyncAsync(connectionId, CancellationToken.None);
    }

    protected static async Task<JsonElement> Put(TestUser user, Guid spaceId, Guid eventId, Dictionary<string, object?> body)
    {
        var response = await user.Client.PutAsJsonAsync($"/api/spaces/{spaceId}/events/{eventId}", body);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"update answered {(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    protected static async Task<JsonElement> GetEvent(TestUser user, Guid spaceId, Guid eventId) =>
        await user.Client.GetFromJsonAsync<JsonElement>($"/api/spaces/{spaceId}/events/{eventId}");

    protected FakeExternalEvent OnlyExternal(FakeCalendarProvider provider) => Assert.Single(provider.Live);

    protected static async Task<JsonElement> Connections(TestUser user)
    {
        var response = await user.Client.GetAsync("/api/calendar/connections");
        var text = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(text).RootElement.Clone();
    }
}
