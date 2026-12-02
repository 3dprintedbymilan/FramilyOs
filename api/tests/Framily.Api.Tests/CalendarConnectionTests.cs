using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Framily.Api.Modules.Calendar.Sync;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Tests;

public sealed class CalendarConnectionTests : CalendarSyncTestBase
{
    [Fact]
    public async Task Providers_without_credentials_are_listed_as_unavailable_and_cannot_be_connected()
    {
        var user = await NewUser();
        Google.IsConfigured = false;

        var list = await Connections(user);
        var providers = list.GetProperty("providers").EnumerateArray().ToDictionary(item => item.GetProperty("provider").GetString()!, item => item.GetProperty("available").GetBoolean());
        Assert.False(providers["google"]);
        Assert.True(providers["microsoft"]);
        Assert.Empty(list.GetProperty("connections").EnumerateArray());

        await AssertProblem(await user.Client.PostAsync("/api/calendar/connections/google/start", null), HttpStatusCode.NotFound, "provider_unavailable");
        await AssertProblem(await user.Client.PostAsync("/api/calendar/connections/nowhere/start", null), HttpStatusCode.NotFound, "provider_unavailable");
    }

    [Fact]
    public async Task Connecting_uses_pkce_creates_the_framily_calendar_and_stores_encrypted_tokens()
    {
        var user = await NewUser();
        var state = State(await StartUrl(user));
        AssertRedirect(await Callback(user.Client, state), "/profile?calendar=connected");

        Assert.Equal(FakeCalendarProvider.Challenge(Google.LastVerifier!), Google.LastChallenge);
        Assert.Single(Google.CalendarsCreated);
        var list = await Connections(user);
        var connection = Assert.Single(list.GetProperty("connections").EnumerateArray());
        Assert.Equal("google", connection.GetProperty("provider").GetString());
        Assert.Equal("person@example.test", connection.GetProperty("accountEmail").GetString());
        Assert.Equal("active", connection.GetProperty("status").GetString());
        Assert.True(connection.GetProperty("syncEvents").GetBoolean());
        Assert.True(connection.GetProperty("syncDates").GetBoolean());
        Assert.False(connection.GetProperty("showBusy").GetBoolean());

        var row = await WithDb(db => db.CalendarConnections.AsNoTracking().SingleAsync(item => item.UserId == user.Id));
        Assert.DoesNotContain("refresh-secret", row.RefreshTokenProtected);
        Assert.DoesNotContain("access-secret", row.AccessTokenProtected);
        Assert.Equal(Google.CalendarsCreated[0], row.ExternalCalendarId);
    }

    [Fact]
    public async Task Tokens_and_secrets_never_appear_in_any_response()
    {
        var user = await NewUser();
        var startText = await (await user.Client.PostAsync("/api/calendar/connections/google/start", null)).Content.ReadAsStringAsync();
        var state = State(JsonDocument.Parse(startText).RootElement.GetProperty("authorizeUrl").GetString()!);
        var callback = await Callback(user.Client, state);
        var listText = await (await user.Client.GetAsync("/api/calendar/connections")).Content.ReadAsStringAsync();
        var exportText = await (await user.Client.GetAsync("/api/accounts/me/export")).Content.ReadAsStringAsync();

        foreach (var text in new[] { startText, listText, exportText, callback.Headers.Location!.OriginalString })
        {
            Assert.DoesNotContain("secret", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("refreshToken", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("accessToken", text, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Contains("person@example.test", exportText);
    }

    [Fact]
    public async Task A_state_works_once_only()
    {
        var user = await NewUser();
        var state = State(await StartUrl(user));
        AssertRedirect(await Callback(user.Client, state), "/profile?calendar=connected");
        AssertRedirect(await Callback(user.Client, state), "/profile?calendar=error");
        Assert.Single((await Connections(user)).GetProperty("connections").EnumerateArray());
    }

    [Fact]
    public async Task A_state_is_bound_to_the_user_who_started_it()
    {
        var user = await NewUser();
        var other = await NewUser();
        var state = State(await StartUrl(user));

        AssertRedirect(await Callback(other.Client, state), "/profile?calendar=error");
        AssertRedirect(await Callback(NewClient(), state), "/profile?calendar=error");
        Assert.Empty((await Connections(other)).GetProperty("connections").EnumerateArray());
        AssertRedirect(await Callback(user.Client, state), "/profile?calendar=connected");
    }

    [Fact]
    public async Task A_state_is_bound_to_the_provider_and_expires_after_ten_minutes()
    {
        var user = await NewUser();
        var state = State(await StartUrl(user));
        AssertRedirect(await Callback(user.Client, state, "microsoft"), "/profile?calendar=error");

        Factory.Clock.Offset = TimeSpan.FromMinutes(11);
        AssertRedirect(await Callback(user.Client, state), "/profile?calendar=error");
        Assert.Empty((await Connections(user)).GetProperty("connections").EnumerateArray());
    }

    [Fact]
    public async Task Unknown_states_provider_errors_and_rejected_codes_only_redirect_with_an_error()
    {
        var user = await NewUser();
        AssertRedirect(await Callback(user.Client, "unknown-state"), "/profile?calendar=error");
        AssertRedirect(await user.Client.GetAsync("/api/calendar/connections/google/callback"), "/profile?calendar=error");
        AssertRedirect(await user.Client.GetAsync("/api/calendar/connections/nowhere/callback?code=x&state=y"), "/profile?calendar=error");

        var state = State(await StartUrl(user));
        AssertRedirect(await user.Client.GetAsync($"/api/calendar/connections/google/callback?error=access_denied&state={Uri.EscapeDataString(state)}"), "/profile?calendar=error");
        AssertRedirect(await Callback(user.Client, state, code: "wrong-code"), "/profile?calendar=error");
        Assert.Empty((await Connections(user)).GetProperty("connections").EnumerateArray());
    }

    [Fact]
    public async Task Reconnecting_the_same_account_keeps_one_connection_and_one_calendar()
    {
        var user = await NewUser();
        var first = await Connect(user);
        var second = await Connect(user);

        Assert.Equal(first, second);
        Assert.Single(Google.CalendarsCreated);
        Assert.Single((await Connections(user)).GetProperty("connections").EnumerateArray());
    }

    [Fact]
    public async Task Connections_are_private_to_their_owner()
    {
        var user = await NewUser();
        var other = await NewUser();
        var id = await Connect(user);

        Assert.Empty((await Connections(other)).GetProperty("connections").EnumerateArray());
        await AssertProblem(await other.Client.PutAsJsonAsync($"/api/calendar/connections/{id}", new { syncEvents = false }), HttpStatusCode.NotFound, "not_found");
        await AssertProblem(await other.Client.DeleteAsync($"/api/calendar/connections/{id}"), HttpStatusCode.NotFound, "not_found");
        await AssertProblem(await other.Client.PostAsync($"/api/calendar/connections/{id}/sync", null), HttpStatusCode.NotFound, "not_found");
        Assert.True((await LoadConnection(id)).SyncEvents);
    }

    [Fact]
    public async Task Preferences_can_be_changed_and_show_busy_needs_the_busy_permission()
    {
        var user = await NewUser();
        var id = await Connect(user);

        var changed = await user.Client.PutAsJsonAsync($"/api/calendar/connections/{id}", new { syncEvents = false, syncDates = false });
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        var body = await Body(changed);
        Assert.False(body.GetProperty("syncEvents").GetBoolean());
        Assert.False(body.GetProperty("syncDates").GetBoolean());

        await AssertProblem(await user.Client.PutAsJsonAsync($"/api/calendar/connections/{id}", new { showBusy = true }), HttpStatusCode.Conflict, "busy_scope_missing");
        Assert.False((await LoadConnection(id)).ShowBusy);

        var withBusy = await Connect(user, showBusy: true);
        Assert.Equal(id, withBusy);
        Assert.True(Google.LastBusyScope);
        Assert.True((await LoadConnection(id)).ShowBusy);
        Assert.Equal(HttpStatusCode.OK, (await user.Client.PutAsJsonAsync($"/api/calendar/connections/{id}", new { showBusy = false })).StatusCode);
    }

    [Fact]
    public async Task Disconnecting_removes_the_external_copy_the_tokens_and_the_mapping()
    {
        var (owner, _, member, _, spaceId) = await CalendarSpace();
        await SetProfile(member, "1990-05-17");
        await CreateDate(owner, spaceId);
        var id = await Connect(owner);
        await Sync();
        Assert.NotEmpty(Google.Live);
        var calendarId = (await LoadConnection(id)).ExternalCalendarId;

        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.DeleteAsync($"/api/calendar/connections/{id}")).StatusCode);

        Assert.Equal([calendarId], Google.CalendarsDeleted);
        Assert.Empty(Google.Live);
        Assert.Equal(["refresh-secret-1"], Google.Revoked);
        Assert.Equal(0, await WithDb(db => db.CalendarConnections.CountAsync()));
        Assert.Equal(0, await WithDb(db => db.CalendarSyncMaps.CountAsync()));
        Assert.True(await WithDb(db => db.AuditEntries.AnyAsync(entry => entry.Action == "calendar.connection.removed" && entry.ActorUserId == owner.Id)));
        Assert.Empty((await Connections(owner)).GetProperty("connections").EnumerateArray());
    }

    [Fact]
    public async Task Disconnecting_still_removes_the_connection_when_the_provider_is_unreachable()
    {
        var user = await NewUser();
        var id = await Connect(user);
        Google.RefreshFails = true;
        await WithDb(async db =>
        {
            var row = await db.CalendarConnections.SingleAsync();
            row.AccessTokenExpiresAt = DateTimeOffset.UtcNow.AddDays(-1);
            return await db.SaveChangesAsync();
        });

        Assert.Equal(HttpStatusCode.NoContent, (await user.Client.DeleteAsync($"/api/calendar/connections/{id}")).StatusCode);
        Assert.Equal(0, await WithDb(db => db.CalendarConnections.CountAsync()));
    }

    [Fact]
    public async Task Deleting_the_account_removes_the_connections_and_the_external_copies()
    {
        var user = await NewUser();
        await Connect(user);
        await Connect(user, "microsoft");

        await DeleteAccount(user);

        Assert.Equal(0, await WithDb(db => db.CalendarConnections.CountAsync()));
        Assert.Single(Google.CalendarsDeleted);
        Assert.Single(Microsoft.CalendarsDeleted);
    }

    [Fact]
    public async Task The_busy_endpoint_is_empty_without_a_connection_that_shows_busy_times()
    {
        var user = await NewUser();
        var start = DateTimeOffset.UtcNow.AddDays(1);
        Microsoft.Busy.Add(new BusyInterval(start, start.AddHours(1)));

        Assert.Empty(await BusyItems(user, start.AddHours(-1), start.AddHours(3)));
        await Connect(user, "microsoft");
        Assert.Empty(await BusyItems(user, start.AddHours(-1), start.AddHours(3)));
    }

    [Fact]
    public async Task The_busy_endpoint_returns_free_busy_intervals_without_titles()
    {
        var user = await NewUser();
        var other = await NewUser();
        var id = await Connect(user, "microsoft");
        Assert.Equal(HttpStatusCode.OK, (await user.Client.PutAsJsonAsync($"/api/calendar/connections/{id}", new { showBusy = true })).StatusCode);
        var start = DateTimeOffset.UtcNow.AddDays(1);
        Microsoft.Busy.Add(new BusyInterval(start, start.AddHours(1)));
        Microsoft.Busy.Add(new BusyInterval(start.AddDays(10), start.AddDays(10).AddHours(1)));

        var items = await BusyItems(user, start.AddHours(-1), start.AddHours(3));

        var item = Assert.Single(items);
        Assert.Equal(["end", "start"], item.EnumerateObject().Select(property => property.Name).Order().ToArray());
        Assert.Empty(await BusyItems(other, start.AddHours(-1), start.AddHours(3)));
    }

    [Fact]
    public async Task The_busy_endpoint_validates_its_range_and_accepts_plain_dates()
    {
        var user = await NewUser();
        foreach (var query in new[] { "from=nope", "to=nope", "from=2026-01-02&to=2026-01-01", "from=2026-01-01&to=2026-12-31" })
        {
            var response = await user.Client.GetAsync($"/api/me/calendar/busy?{query}");
            await AssertProblem(response, HttpStatusCode.BadRequest, "validation_failed");
        }

        Assert.Equal(HttpStatusCode.OK, (await user.Client.GetAsync("/api/me/calendar/busy")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await user.Client.GetAsync("/api/me/calendar/busy?from=2026-01-01&to=2026-01-02")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await user.Client.GetAsync("/api/me/calendar/busy?from=2026-12-05T18:00:00.000Z&to=2026-12-05T20:00:00.000Z")).StatusCode);
    }

    [Fact]
    public async Task The_state_is_stored_only_as_a_hash()
    {
        var user = await NewUser();
        var state = State(await StartUrl(user));
        var row = await WithDb(db => db.CalendarOAuthStates.AsNoTracking().SingleAsync());

        Assert.NotEqual(state, row.StateHash);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(state))), row.StateHash);
        Assert.Null(row.UsedAt);
    }

    private static async Task<List<JsonElement>> BusyItems(TestUser user, DateTimeOffset from, DateTimeOffset to)
    {
        var response = await user.Client.GetAsync($"/api/me/calendar/busy?from={Uri.EscapeDataString(from.ToString("O"))}&to={Uri.EscapeDataString(to.ToString("O"))}");
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"busy answered {(int)response.StatusCode}: {text}");
        Assert.Contains("no-store", response.Headers.CacheControl?.ToString());
        return JsonDocument.Parse(text).RootElement.GetProperty("items").EnumerateArray().Select(item => item.Clone()).ToList();
    }
}

public sealed class CalendarSyncRateLimitTests : CalendarSyncTestBase
{
    protected override Dictionary<string, string?> Settings => new() { ["CalendarSync:SyncNowPerMinute"] = "1" };

    [Fact]
    public async Task Sync_now_is_limited_to_one_request_per_minute_per_user()
    {
        var user = await NewUser();
        var other = await NewUser();
        var id = await Connect(user);
        var otherId = await Connect(other);

        Assert.Equal(HttpStatusCode.Accepted, (await user.Client.PostAsync($"/api/calendar/connections/{id}/sync", null)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await user.Client.PostAsync($"/api/calendar/connections/{id}/sync", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await other.Client.PostAsync($"/api/calendar/connections/{otherId}/sync", null)).StatusCode);
    }
}
