using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Framily.Api.Modules.Notifications;
using Framily.Api.Shared.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Framily.Api.Tests;

public abstract class PushTestBase : NotificationsTestBase
{
    protected static readonly TestVapid Vapid = TestVapid.Generate();

    protected override Dictionary<string, string?> Settings => Vapid.Settings;

    protected const string PrefsUrl = "/api/me/notification-preferences";

    protected const string DevicesUrl = "/api/me/push-subscriptions";

    protected static async Task<JsonElement> Prefs(TestUser user)
    {
        var response = await user.Client.GetAsync(PrefsUrl);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await Body(response);
    }

    protected static Task<HttpResponseMessage> PutPrefs(TestUser user, object body) => user.Client.PutAsJsonAsync(PrefsUrl, body);

    protected static async Task<JsonElement> Channel(TestUser user, string category) => (await Prefs(user)).GetProperty("categories").GetProperty(category);

    protected static Task<HttpResponseMessage> RegisterDevice(TestUser user, string endpoint, TestBrowserKeys keys, string? label = "Phone") =>
        user.Client.PostAsJsonAsync(DevicesUrl, new { endpoint, keys = new { p256dh = keys.P256dh, auth = keys.Auth }, label });

    protected static async Task<Guid> AddDevice(TestUser user, string? endpoint = null, string? label = "Phone")
    {
        using var keys = new TestBrowserKeys();
        var response = await RegisterDevice(user, endpoint ?? $"https://push.example.test/{Guid.NewGuid():N}", keys, label);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await Body(response)).GetProperty("id").GetGuid();
    }

    protected async Task Notify(IEnumerable<Guid> users, string type, Guid? spaceId = null)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<INotifier>()
            .NotifyAsync(users, type, new { eventId = Guid.NewGuid(), title = "Barbecue", spaceName = "Test space", description = "Pizza", question = "Where?" }, spaceId);
    }

    protected async Task<Notification?> Delivered(Guid userId, string type, Guid? spaceId = null)
    {
        await Notify([userId], type, spaceId);
        return (await Rows(type, userId)).LastOrDefault();
    }

    protected async Task<int> RunDelivery()
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<PushDeliveryService>().SendPendingAsync(CancellationToken.None);
    }
}

public sealed class NotificationPreferencesTests : PushTestBase
{
    [Fact]
    public async Task The_defaults_have_every_category_with_in_app_on_and_push_off_until_a_device_exists()
    {
        var user = await NewUser();

        var prefs = await Prefs(user);

        var categories = prefs.GetProperty("categories");
        Assert.Equal(["events", "social", "money", "polls", "lists", "memories", "dates", "couple", "trips", "system"], categories.EnumerateObject().Select(property => property.Name).ToArray());
        foreach (var category in categories.EnumerateObject())
        {
            Assert.True(category.Value.GetProperty("inApp").GetBoolean());
            Assert.False(category.Value.GetProperty("push").GetBoolean());
        }

        Assert.True(categories.GetProperty("events").GetProperty("email").GetBoolean());
        Assert.False(categories.GetProperty("money").GetProperty("email").GetBoolean());
        Assert.Empty(prefs.GetProperty("mutedSpaceIds").EnumerateArray());
        Assert.False(prefs.GetProperty("quietHours").GetProperty("enabled").GetBoolean());
        Assert.Equal("22:00", prefs.GetProperty("quietHours").GetProperty("start").GetString());
        Assert.Equal("07:00", prefs.GetProperty("quietHours").GetProperty("end").GetString());
        Assert.True(prefs.GetProperty("pushAvailable").GetBoolean());
    }

    [Fact]
    public async Task The_email_defaults_follow_the_old_profile_setting()
    {
        var user = await NewUser();

        Assert.Equal(HttpStatusCode.OK, (await user.Client.PutAsJsonAsync("/api/accounts/me", new { emailNotifications = false })).StatusCode);

        foreach (var category in new[] { "events", "social", "memories", "dates" })
        {
            Assert.False((await Channel(user, category)).GetProperty("email").GetBoolean());
        }
    }

    [Fact]
    public async Task The_old_profile_setting_switches_every_email_switch_once_preferences_were_saved()
    {
        var user = await NewUser();
        await PutPrefs(user, new { categories = new { polls = new { inApp = false } } });

        await user.Client.PutAsJsonAsync("/api/accounts/me", new { emailNotifications = false });

        var prefs = await Prefs(user);
        foreach (var category in new[] { "events", "social", "memories", "dates" })
        {
            Assert.False(prefs.GetProperty("categories").GetProperty(category).GetProperty("email").GetBoolean());
        }

        Assert.False(prefs.GetProperty("categories").GetProperty("polls").GetProperty("inApp").GetBoolean());
        await user.Client.PutAsJsonAsync("/api/accounts/me", new { emailNotifications = true });
        Assert.True((await Channel(user, "events")).GetProperty("email").GetBoolean());
        Assert.True((await user.Client.GetFromJsonAsync<JsonElement>("/api/accounts/me")).GetProperty("emailNotifications").GetBoolean());
    }

    [Fact]
    public async Task Turning_all_email_categories_off_clears_the_profile_flag_and_one_on_sets_it()
    {
        var user = await NewUser();

        await PutPrefs(user, new { categories = new { events = new { email = false }, social = new { email = false }, memories = new { email = false }, dates = new { email = false } } });
        Assert.False((await user.Client.GetFromJsonAsync<JsonElement>("/api/accounts/me")).GetProperty("emailNotifications").GetBoolean());

        await PutPrefs(user, new { categories = new { dates = new { email = true } } });
        Assert.True((await user.Client.GetFromJsonAsync<JsonElement>("/api/accounts/me")).GetProperty("emailNotifications").GetBoolean());
    }

    [Fact]
    public async Task A_partial_update_keeps_everything_else_and_the_response_is_the_new_state()
    {
        var user = await NewUser();
        var space = await CreateSpace(user);

        var response = await PutPrefs(user, new
        {
            categories = new { money = new { inApp = false, email = true } },
            mutedSpaceIds = new[] { space },
            quietHours = new { enabled = true, start = "23:30", end = "6:15", timeZone = "Europe/Brussels" },
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await Body(response);
        Assert.False(body.GetProperty("categories").GetProperty("money").GetProperty("inApp").GetBoolean());
        Assert.True(body.GetProperty("categories").GetProperty("money").GetProperty("email").GetBoolean());
        Assert.True(body.GetProperty("categories").GetProperty("events").GetProperty("inApp").GetBoolean());
        Assert.Equal(space, body.GetProperty("mutedSpaceIds")[0].GetGuid());
        Assert.Equal("06:15", body.GetProperty("quietHours").GetProperty("end").GetString());
        Assert.Equal("Europe/Brussels", body.GetProperty("quietHours").GetProperty("timeZone").GetString());

        await PutPrefs(user, new { categories = new { polls = new { push = true } } });
        var again = await Prefs(user);
        Assert.False(again.GetProperty("categories").GetProperty("money").GetProperty("inApp").GetBoolean());
        Assert.True(again.GetProperty("categories").GetProperty("polls").GetProperty("push").GetBoolean());
        Assert.Equal(space, again.GetProperty("mutedSpaceIds")[0].GetGuid());
        Assert.True(again.GetProperty("quietHours").GetProperty("enabled").GetBoolean());
    }

    [Fact]
    public async Task Unmuting_with_an_empty_list_works()
    {
        var user = await NewUser();
        var space = await CreateSpace(user);
        await PutPrefs(user, new { mutedSpaceIds = new[] { space } });

        await PutPrefs(user, new { mutedSpaceIds = Array.Empty<Guid>() });

        Assert.Empty((await Prefs(user)).GetProperty("mutedSpaceIds").EnumerateArray());
    }

    [Fact]
    public async Task A_space_the_user_left_disappears_from_the_muted_list()
    {
        var owner = await NewUser();
        var member = await NewUser();
        var space = await CreateSpace(owner);
        await JoinSpace(owner, space, member);
        await PutPrefs(member, new { mutedSpaceIds = new[] { space } });
        Assert.Single((await Prefs(member)).GetProperty("mutedSpaceIds").EnumerateArray());

        Assert.True((await member.Client.PostAsync($"/api/spaces/{space}/leave", null)).IsSuccessStatusCode);

        Assert.Empty((await Prefs(member)).GetProperty("mutedSpaceIds").EnumerateArray());
    }

    [Theory]
    [InlineData("{\"categories\":{\"bogus\":{\"inApp\":true}}}")]
    [InlineData("{\"categories\":{\"system\":{\"inApp\":false}}}")]
    [InlineData("{\"mutedSpaceIds\":[\"00000000-0000-0000-0000-000000000001\"]}")]
    [InlineData("{\"mutedSpaceIds\":[\"not-a-guid\"]}")]
    [InlineData("{\"categories\":{\"events\":{\"inApp\":\"yes\"}}}")]
    [InlineData("{\"quietHours\":{\"enabled\":true,\"start\":\"25:00\",\"end\":\"07:00\",\"timeZone\":\"UTC\"}}")]
    [InlineData("{\"quietHours\":{\"enabled\":true,\"start\":\"22:00\",\"end\":\"7am\",\"timeZone\":\"UTC\"}}")]
    [InlineData("{\"quietHours\":{\"enabled\":true,\"start\":\"22:00\",\"end\":\"07:00\",\"timeZone\":\"Mars/Olympus\"}}")]
    [InlineData("{\"quietHours\":{\"enabled\":true,\"start\":\"08:00\",\"end\":\"08:00\",\"timeZone\":\"UTC\"}}")]
    [InlineData("{\"quietHours\":{\"enabled\":false,\"start\":\"\",\"end\":\"\",\"timeZone\":\"UTC\"}}")]
    public async Task Invalid_updates_are_rejected_and_change_nothing(string body)
    {
        var user = await NewUser();

        var response = await user.Client.PutAsync(PrefsUrl, new StringContent(body, System.Text.Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.False((await Prefs(user)).GetProperty("quietHours").GetProperty("enabled").GetBoolean());
        Assert.True((await Channel(user, "system")).GetProperty("inApp").GetBoolean());
    }

    [Fact]
    public async Task Someone_elses_space_cannot_be_muted()
    {
        var owner = await NewUser();
        var outsider = await NewUser();
        var space = await CreateSpace(owner);

        var response = await PutPrefs(outsider, new { mutedSpaceIds = new[] { space } });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Preferences_are_per_user()
    {
        var first = await NewUser();
        var second = await NewUser();

        await PutPrefs(first, new { categories = new { events = new { inApp = false } } });

        Assert.True((await Channel(second, "events")).GetProperty("inApp").GetBoolean());
    }

    [Fact]
    public async Task The_endpoints_need_a_session()
    {
        var anonymous = NewClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(PrefsUrl)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(DevicesUrl)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/push/public-key")).StatusCode);
    }

    [Theory]
    [InlineData("event.invited", "events")]
    [InlineData("event.reminder", "events")]
    [InlineData("feed.comment", "social")]
    [InlineData("space.member_joined", "social")]
    [InlineData("expense.added", "money")]
    [InlineData("settlement.recorded", "money")]
    [InlineData("poll.created", "polls")]
    [InlineData("list.item_assigned", "lists")]
    [InlineData("memory.removal_requested", "memories")]
    [InlineData("birthday.upcoming", "dates")]
    [InlineData("date.upcoming", "dates")]
    public async Task Turning_in_app_off_for_a_category_stops_the_notification_row(string type, string category)
    {
        var user = await NewUser();
        var control = await NewUser();
        await PutPrefs(user, new { categories = new Dictionary<string, object> { [category] = new { inApp = false, email = false, push = false } } });

        await Notify([user.Id, control.Id], type);

        Assert.Empty(await Rows(type, user.Id));
        Assert.Single(await Rows(type, control.Id));
    }

    [Fact]
    public async Task System_notifications_always_arrive_in_app()
    {
        var user = await NewUser();
        await PutPrefs(user, new { categories = new { system = new { email = false, push = false } } });

        var row = await Delivered(user.Id, "calendar.reauth_needed");

        Assert.NotNull(row);
        Assert.False(row.InAppHidden);
    }

    [Fact]
    public async Task A_muted_space_gets_no_notification_but_other_spaces_do()
    {
        var user = await NewUser();
        var muted = await CreateSpace(user, name: "Muted");
        var open = await CreateSpace(user, name: "Open");
        await PutPrefs(user, new { mutedSpaceIds = new[] { muted } });

        await Notify([user.Id], "event.invited", muted);
        await Notify([user.Id], "event.invited", open);
        await Notify([user.Id], "calendar.reauth_needed", muted);

        Assert.Equal(open, Assert.Single(await Rows("event.invited", user.Id)).SpaceId);
        Assert.Single(await Rows("calendar.reauth_needed", user.Id));
    }

    [Fact]
    public async Task Email_off_keeps_the_in_app_row_but_never_queues_an_email()
    {
        var user = await NewUser();
        await PutPrefs(user, new { categories = new { events = new { email = false } } });

        var row = await Delivered(user.Id, "event.invited");

        Assert.NotNull(row);
        Assert.False(row.InAppHidden);
        Assert.True(row.EmailSuppressed);
        Assert.False(row.PushRequested);
    }

    [Fact]
    public async Task Email_on_queues_an_email_for_eligible_types_only()
    {
        var user = await NewUser();
        await PutPrefs(user, new { categories = new { social = new { email = true }, money = new { email = true } } });

        var joined = await Delivered(user.Id, "space.member_joined");
        var comment = await Delivered(user.Id, "feed.comment");
        var expense = await Delivered(user.Id, "expense.added");

        Assert.False(joined!.EmailSuppressed);
        Assert.True(comment!.EmailSuppressed);
        Assert.True(expense!.EmailSuppressed);
    }

    [Fact]
    public async Task In_app_off_with_email_on_still_emails_but_hides_the_row_from_the_notification_center()
    {
        var user = await NewUser();
        await PutPrefs(user, new { categories = new { events = new { inApp = false, email = true } } });

        var row = await Delivered(user.Id, "event.invited");

        Assert.NotNull(row);
        Assert.True(row.InAppHidden);
        Assert.False(row.EmailSuppressed);
        Assert.Empty((await ListPage(user)).GetProperty("items").EnumerateArray());
        Assert.Equal(0, await UnreadCount(user));
        Assert.Equal(HttpStatusCode.NotFound, (await user.Client.PostAsync($"/api/notifications/{row.Id}/read", null)).StatusCode);
    }

    [Fact]
    public async Task Everything_off_stores_nothing()
    {
        var user = await NewUser();
        await PutPrefs(user, new { categories = new { events = new { inApp = false, email = false, push = false } } });

        Assert.Null(await Delivered(user.Id, "event.invited"));
    }

    [Fact]
    public async Task Quiet_hours_defer_the_email_and_drop_the_push_but_keep_the_in_app_row()
    {
        var user = await NewUser();
        await AddDevice(user);
        var now = DateTimeOffset.UtcNow;
        await PutPrefs(user, new
        {
            quietHours = new { enabled = true, start = now.AddHours(-1).ToString("HH:mm"), end = now.AddHours(1).ToString("HH:mm"), timeZone = "UTC" },
        });

        var row = await Delivered(user.Id, "event.invited");

        Assert.NotNull(row);
        Assert.False(row.InAppHidden);
        Assert.False(row.PushRequested);
        Assert.False(row.EmailSuppressed);
        Assert.NotNull(row.EmailNotBefore);
        Assert.True(row.EmailNotBefore > now);
        Assert.True(row.EmailNotBefore <= now.AddHours(2));
    }

    [Fact]
    public async Task Outside_quiet_hours_push_is_requested_for_a_user_with_a_device()
    {
        var user = await NewUser();
        await AddDevice(user);
        var now = DateTimeOffset.UtcNow;
        await PutPrefs(user, new
        {
            quietHours = new { enabled = true, start = now.AddHours(3).ToString("HH:mm"), end = now.AddHours(5).ToString("HH:mm"), timeZone = "UTC" },
        });

        var row = await Delivered(user.Id, "event.invited");

        Assert.True(row!.PushRequested);
        Assert.Null(row.EmailNotBefore);
    }

    [Fact]
    public async Task Push_is_only_requested_when_a_device_is_registered_and_the_category_allows_it()
    {
        var user = await NewUser();

        var withoutDevice = await Delivered(user.Id, "event.invited");
        await AddDevice(user);
        var withDevice = await Delivered(user.Id, "event.updated");
        await PutPrefs(user, new { categories = new { events = new { push = false } } });
        var categoryOff = await Delivered(user.Id, "event.cancelled");

        Assert.False(withoutDevice!.PushRequested);
        Assert.True(withDevice!.PushRequested);
        Assert.False(categoryOff!.PushRequested);
    }

    [Fact]
    public async Task Registering_the_first_device_turns_push_on_for_saved_preferences()
    {
        var user = await NewUser();
        await PutPrefs(user, new { categories = new { polls = new { inApp = false } } });
        Assert.False((await Channel(user, "events")).GetProperty("push").GetBoolean());

        await AddDevice(user);

        var prefs = await Prefs(user);
        Assert.True(prefs.GetProperty("categories").GetProperty("events").GetProperty("push").GetBoolean());
        Assert.False(prefs.GetProperty("categories").GetProperty("polls").GetProperty("inApp").GetBoolean());
    }

    [Fact]
    public async Task A_second_device_does_not_override_a_choice_to_turn_push_off()
    {
        var user = await NewUser();
        await AddDevice(user);
        await PutPrefs(user, new { categories = new { events = new { push = false } } });

        await AddDevice(user);

        Assert.False((await Channel(user, "events")).GetProperty("push").GetBoolean());
    }

    [Fact]
    public async Task Without_saved_preferences_push_defaults_to_on_once_a_device_exists()
    {
        var user = await NewUser();

        await AddDevice(user);

        Assert.True((await Channel(user, "events")).GetProperty("push").GetBoolean());
    }

    [Fact]
    public async Task The_export_lists_preferences_and_devices_without_keys_and_deleting_the_account_removes_them()
    {
        var user = await NewUser();
        await AddDevice(user, label: "My phone");
        await PutPrefs(user, new { categories = new { polls = new { inApp = false } } });

        var export = await (await user.Client.GetAsync("/api/accounts/me/export")).Content.ReadAsStringAsync();

        Assert.Contains("My phone", export);
        Assert.DoesNotContain("p256dh", export, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("push.example.test", export);

        var deleted = await user.Client.SendAsync(new HttpRequestMessage(HttpMethod.Delete, "/api/accounts/me") { Content = JsonContent.Create(new { password = StrongPassword }) });
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(0, await WithDb(db => db.PushSubscriptions.CountAsync(row => row.UserId == user.Id)));
        Assert.Equal(0, await WithDb(db => db.NotificationPreferences.CountAsync(row => row.UserId == user.Id)));
    }
}

public sealed class PushSubscriptionTests : PushTestBase
{
    [Fact]
    public async Task The_public_key_is_the_configured_vapid_key()
    {
        var user = await NewUser();

        var body = await Body(await user.Client.GetAsync("/api/push/public-key"));

        Assert.Equal(Vapid.PublicKey, body.GetProperty("publicKey").GetString());
    }

    [Fact]
    public async Task Registering_a_device_answers_201_without_any_keys_and_lists_it()
    {
        var user = await NewUser();
        using var keys = new TestBrowserKeys();
        var endpoint = $"https://push.example.test/{Guid.NewGuid():N}";

        var response = await RegisterDevice(user, endpoint, keys, "  Pixel  ");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain(keys.P256dh, created);
        Assert.DoesNotContain(keys.Auth, created);
        Assert.DoesNotContain(endpoint, created);
        var item = JsonDocument.Parse(created).RootElement;
        Assert.Equal("Pixel", item.GetProperty("label").GetString());
        Assert.Equal(JsonValueKind.Null, item.GetProperty("lastSuccessAt").ValueKind);

        var listText = await (await user.Client.GetAsync(DevicesUrl)).Content.ReadAsStringAsync();
        Assert.DoesNotContain(keys.P256dh, listText);
        Assert.DoesNotContain(keys.Auth, listText);
        Assert.DoesNotContain(endpoint, listText);
        var list = JsonDocument.Parse(listText).RootElement;
        Assert.Equal(item.GetProperty("id").GetGuid(), Assert.Single(list.EnumerateArray()).GetProperty("id").GetGuid());
        Assert.Equal(["id", "label", "createdAt", "lastSuccessAt"], list[0].EnumerateObject().Select(property => property.Name).ToArray());
    }

    [Fact]
    public async Task The_keys_are_encrypted_at_rest()
    {
        var user = await NewUser();
        using var keys = new TestBrowserKeys();
        await RegisterDevice(user, "https://push.example.test/secret", keys);

        var row = await WithDb(db => db.PushSubscriptions.AsNoTracking().SingleAsync(subscription => subscription.UserId == user.Id));

        Assert.DoesNotContain(keys.P256dh, row.P256dhProtected);
        Assert.DoesNotContain(keys.Auth, row.AuthProtected);
    }

    [Fact]
    public async Task Registering_the_same_endpoint_again_updates_the_device()
    {
        var user = await NewUser();
        var endpoint = $"https://push.example.test/{Guid.NewGuid():N}";
        var first = await AddDevice(user, endpoint, "Old");

        using var rotated = new TestBrowserKeys();
        var again = await RegisterDevice(user, endpoint, rotated, "New");

        Assert.Equal(HttpStatusCode.Created, again.StatusCode);
        Assert.Equal(first, (await Body(again)).GetProperty("id").GetGuid());
        var list = await user.Client.GetFromJsonAsync<JsonElement>(DevicesUrl);
        Assert.Equal("New", Assert.Single(list.EnumerateArray()).GetProperty("label").GetString());
    }

    [Fact]
    public async Task A_browser_that_signs_in_as_someone_else_moves_the_device_to_that_user()
    {
        var first = await NewUser();
        var second = await NewUser();
        var endpoint = $"https://push.example.test/{Guid.NewGuid():N}";
        await AddDevice(first, endpoint);

        await AddDevice(second, endpoint);

        Assert.Empty((await first.Client.GetFromJsonAsync<JsonElement>(DevicesUrl)).EnumerateArray());
        Assert.Single((await second.Client.GetFromJsonAsync<JsonElement>(DevicesUrl)).EnumerateArray());
    }

    [Fact]
    public async Task A_user_has_at_most_ten_devices()
    {
        var user = await NewUser();
        for (var index = 0; index < 10; index++)
        {
            await AddDevice(user);
        }

        using var keys = new TestBrowserKeys();
        var response = await RegisterDevice(user, "https://push.example.test/eleven", keys);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("push_limit", await ErrorCode(response));
        Assert.Equal(10, (await user.Client.GetFromJsonAsync<JsonElement>(DevicesUrl)).GetArrayLength());
    }

    [Theory]
    [InlineData("http://push.example.test/a")]
    [InlineData("https://localhost/a")]
    [InlineData("https://127.0.0.1/a")]
    [InlineData("https://10.0.0.5/a")]
    [InlineData("https://192.168.1.1/a")]
    [InlineData("https://169.254.169.254/latest")]
    [InlineData("https://[::1]/a")]
    [InlineData("https://push.example.test:8443/a")]
    [InlineData("https://user:pass@push.example.test/a")]
    [InlineData("ftp://push.example.test/a")]
    [InlineData("not a url")]
    [InlineData("")]
    public async Task Endpoints_that_are_not_public_https_push_services_are_rejected(string endpoint)
    {
        var user = await NewUser();
        using var keys = new TestBrowserKeys();

        var response = await RegisterDevice(user, endpoint, keys);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty((await user.Client.GetFromJsonAsync<JsonElement>(DevicesUrl)).EnumerateArray());
    }

    [Fact]
    public async Task Overlong_endpoints_labels_and_bad_keys_are_rejected()
    {
        var user = await NewUser();
        using var keys = new TestBrowserKeys();

        Assert.Equal(HttpStatusCode.BadRequest, (await RegisterDevice(user, "https://push.example.test/" + new string('a', 1000), keys)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await RegisterDevice(user, "https://push.example.test/ok", keys, new string('l', 81))).StatusCode);
        var badKeys = await user.Client.PostAsJsonAsync(DevicesUrl, new { endpoint = "https://push.example.test/ok", keys = new { p256dh = "abc", auth = "def" } });
        Assert.Equal(HttpStatusCode.BadRequest, badKeys.StatusCode);
        var noKeys = await user.Client.PostAsJsonAsync(DevicesUrl, new { endpoint = "https://push.example.test/ok" });
        Assert.Equal(HttpStatusCode.BadRequest, noKeys.StatusCode);
    }

    [Fact]
    public async Task Removing_a_device_deletes_it_and_only_the_owner_can()
    {
        var owner = await NewUser();
        var other = await NewUser();
        var id = await AddDevice(owner);

        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.DeleteAsync($"{DevicesUrl}/{id}")).StatusCode);
        Assert.Single((await owner.Client.GetFromJsonAsync<JsonElement>(DevicesUrl)).EnumerateArray());

        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.DeleteAsync($"{DevicesUrl}/{id}")).StatusCode);
        Assert.Empty((await owner.Client.GetFromJsonAsync<JsonElement>(DevicesUrl)).EnumerateArray());
        Assert.Equal(HttpStatusCode.NotFound, (await owner.Client.DeleteAsync($"{DevicesUrl}/{id}")).StatusCode);
    }

    [Fact]
    public async Task The_test_push_is_sent_with_the_registered_keys_and_a_localised_payload()
    {
        var user = await NewUser();
        await user.Client.PutAsJsonAsync("/api/accounts/me", new { locale = "nl" });
        using var keys = new TestBrowserKeys();
        var endpoint = $"https://push.example.test/{Guid.NewGuid():N}";
        var id = (await Body(await RegisterDevice(user, endpoint, keys))).GetProperty("id").GetGuid();

        var response = await user.Client.PostAsync($"{DevicesUrl}/{id}/test", null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var (target, payload) = Assert.Single(Factory.Pushes.Sent, sent => sent.Target.Endpoint == endpoint);
        Assert.Equal(keys.P256dh, target.P256dh);
        Assert.Equal(keys.Auth, target.Auth);
        var json = JsonDocument.Parse(payload).RootElement;
        Assert.Equal("Framily", json.GetProperty("title").GetString());
        Assert.Contains("testmelding", json.GetProperty("body").GetString());
        Assert.NotEqual(JsonValueKind.Null, (await user.Client.GetFromJsonAsync<JsonElement>(DevicesUrl))[0].GetProperty("lastSuccessAt").ValueKind);
    }

    [Fact]
    public async Task The_test_push_removes_a_device_the_push_service_no_longer_knows()
    {
        var user = await NewUser();
        var endpoint = $"https://push.example.test/{Guid.NewGuid():N}";
        var id = await AddDevice(user, endpoint);
        Factory.Pushes.Outcome = target => target.Endpoint == endpoint ? PushOutcome.Gone : PushOutcome.Delivered;

        var response = await user.Client.PostAsync($"{DevicesUrl}/{id}/test", null);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("push_subscription_gone", await ErrorCode(response));
        Assert.Empty((await user.Client.GetFromJsonAsync<JsonElement>(DevicesUrl)).EnumerateArray());
    }

    [Fact]
    public async Task A_failing_push_service_answers_502_and_counts_a_failure()
    {
        var user = await NewUser();
        var endpoint = $"https://push.example.test/{Guid.NewGuid():N}";
        var id = await AddDevice(user, endpoint);
        Factory.Pushes.Outcome = target => target.Endpoint == endpoint ? PushOutcome.Retry : PushOutcome.Delivered;

        var response = await user.Client.PostAsync($"{DevicesUrl}/{id}/test", null);

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Equal("push_failed", await ErrorCode(response));
        Assert.Equal(1, (await WithDb(db => db.PushSubscriptions.AsNoTracking().SingleAsync(subscription => subscription.Id == id))).FailureCount);
    }

    [Fact]
    public async Task Another_users_device_cannot_be_tested()
    {
        var owner = await NewUser();
        var other = await NewUser();
        var id = await AddDevice(owner);

        var response = await other.Client.PostAsync($"{DevicesUrl}/{id}/test", null);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Empty(Factory.Pushes.Sent);
    }
}

public sealed class PushTestRateLimitTests : PushTestBase
{
    protected override Dictionary<string, string?> Settings => new(Vapid.Settings) { ["Push:TestsPerMinute"] = "3" };

    [Fact]
    public async Task The_test_push_is_limited_to_three_a_minute()
    {
        var user = await NewUser();
        var id = await AddDevice(user);

        for (var index = 0; index < 3; index++)
        {
            Assert.Equal(HttpStatusCode.OK, (await user.Client.PostAsync($"{DevicesUrl}/{id}/test", null)).StatusCode);
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, (await user.Client.PostAsync($"{DevicesUrl}/{id}/test", null)).StatusCode);
        var other = await NewUser();
        var otherId = await AddDevice(other);
        Assert.Equal(HttpStatusCode.OK, (await other.Client.PostAsync($"{DevicesUrl}/{otherId}/test", null)).StatusCode);
    }
}

public sealed class PushUnavailableTests : NotificationsTestBase
{
    [Fact]
    public async Task Without_vapid_keys_push_is_inert()
    {
        var user = await NewUser();
        using var keys = new TestBrowserKeys();

        var prefs = await Body(await user.Client.GetAsync("/api/me/notification-preferences"));
        var publicKey = await user.Client.GetAsync("/api/push/public-key");
        var register = await user.Client.PostAsJsonAsync("/api/me/push-subscriptions", new { endpoint = "https://push.example.test/a", keys = new { p256dh = keys.P256dh, auth = keys.Auth } });

        Assert.False(prefs.GetProperty("pushAvailable").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound, publicKey.StatusCode);
        Assert.Equal("push_unavailable", await ErrorCode(publicKey));
        Assert.Equal(HttpStatusCode.Conflict, register.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await user.Client.GetAsync("/api/me/push-subscriptions")).StatusCode);
    }

}

public sealed class PushDeliveryTests : PushTestBase
{
    [Fact]
    public async Task A_pending_push_is_delivered_to_every_device_with_the_notification_text()
    {
        var user = await NewUser();
        var space = await CreateSpace(user, name: "Barbecue club");
        var first = $"https://push.example.test/{Guid.NewGuid():N}";
        var second = $"https://push.example.test/{Guid.NewGuid():N}";
        await AddDevice(user, first);
        await AddDevice(user, second);
        var row = await Delivered(user.Id, "event.invited", space);
        Assert.True(row!.PushRequested);

        Assert.Equal(1, await RunDelivery());

        var sent = Factory.Pushes.Sent.Where(item => item.Target.Endpoint == first || item.Target.Endpoint == second).ToList();
        Assert.Equal(2, sent.Count);
        var payload = JsonDocument.Parse(sent[0].Payload).RootElement;
        Assert.Contains("Barbecue", payload.GetProperty("title").GetString());
        Assert.StartsWith($"/spaces/{space}", payload.GetProperty("url").GetString());
        Assert.Equal(row.Id.ToString(), payload.GetProperty("tag").GetString());
        Assert.Equal("event.invited", payload.GetProperty("type").GetString());
        Assert.NotNull((await Row(row.Id)).PushSentAt);
        Assert.All(await WithDb(db => db.PushSubscriptions.AsNoTracking().Where(subscription => subscription.UserId == user.Id).ToListAsync()), subscription => Assert.NotNull(subscription.LastSuccessAt));
        Assert.Equal(0, await RunDelivery());
    }

    [Fact]
    public async Task The_payload_is_localised_with_the_user_locale()
    {
        var user = await NewUser();
        await user.Client.PutAsJsonAsync("/api/accounts/me", new { locale = "nl" });
        var space = await CreateSpace(user);
        await AddDevice(user);
        await Delivered(user.Id, "event.invited", space);

        await RunDelivery();

        var payload = JsonDocument.Parse(Factory.Pushes.Sent.Last().Payload).RootElement;
        Assert.StartsWith("Nieuw evenement", payload.GetProperty("title").GetString());
    }

    [Fact]
    public async Task A_device_the_push_service_reports_gone_is_removed_and_the_others_still_get_the_push()
    {
        var user = await NewUser();
        var dead = $"https://push.example.test/{Guid.NewGuid():N}";
        var alive = $"https://push.example.test/{Guid.NewGuid():N}";
        await AddDevice(user, dead);
        await AddDevice(user, alive);
        Factory.Pushes.Outcome = target => target.Endpoint == dead ? PushOutcome.Gone : PushOutcome.Delivered;
        var row = await Delivered(user.Id, "poll.created");

        await RunDelivery();

        var remaining = await user.Client.GetFromJsonAsync<JsonElement>(DevicesUrl);
        Assert.Single(remaining.EnumerateArray());
        Assert.NotNull((await Row(row!.Id)).PushSentAt);
    }

    [Fact]
    public async Task A_failing_push_service_is_retried_with_backoff_at_most_three_times_without_touching_other_users()
    {
        var failing = await NewUser();
        var healthy = await NewUser();
        var failingEndpoint = $"https://push.example.test/{Guid.NewGuid():N}";
        var healthyEndpoint = $"https://push.example.test/{Guid.NewGuid():N}";
        await AddDevice(failing, failingEndpoint);
        await AddDevice(healthy, healthyEndpoint);
        Factory.Pushes.Outcome = target => target.Endpoint == failingEndpoint ? PushOutcome.Retry : PushOutcome.Delivered;
        var failedRow = await Delivered(failing.Id, "poll.created");
        var healthyRow = await Delivered(healthy.Id, "poll.created");

        await RunDelivery();
        Assert.NotNull((await Row(healthyRow!.Id)).PushSentAt);
        var afterFirst = await Row(failedRow!.Id);
        Assert.Null(afterFirst.PushSentAt);
        Assert.Equal(1, afterFirst.PushAttempts);

        await RunDelivery();
        Assert.Equal(1, (await Row(failedRow.Id)).PushAttempts);

        for (var step = 0; step < 4; step++)
        {
            Factory.Clock.Offset += TimeSpan.FromMinutes(5);
            await RunDelivery();
        }

        var final = await Row(failedRow.Id);
        Assert.Equal(3, final.PushAttempts);
        Assert.Null(final.PushSentAt);
        Assert.False(final.PushRequested);
        Assert.Equal(3, Factory.Pushes.Sent.Count(item => item.Target.Endpoint == failingEndpoint));
        Assert.Equal(3, (await WithDb(db => db.PushSubscriptions.AsNoTracking().SingleAsync(subscription => subscription.UserId == failing.Id))).FailureCount);
    }

    [Fact]
    public async Task A_push_older_than_an_hour_is_never_sent()
    {
        var user = await NewUser();
        await AddDevice(user);
        await Delivered(user.Id, "poll.created");
        Factory.Clock.Offset = TimeSpan.FromHours(2);

        Assert.Equal(0, await RunDelivery());
        Assert.Empty(Factory.Pushes.Sent);
    }

    [Fact]
    public async Task A_member_who_left_the_space_gets_no_push_for_it()
    {
        var owner = await NewUser();
        var member = await NewUser();
        var space = await CreateSpace(owner);
        await JoinSpace(owner, space, member);
        await AddDevice(member);
        await Delivered(member.Id, "event.invited", space);
        await member.Client.PostAsync($"/api/spaces/{space}/leave", null);

        Assert.Equal(0, await RunDelivery());
        Assert.Empty(Factory.Pushes.Sent);
    }

    [Fact]
    public async Task A_user_without_devices_at_send_time_is_skipped_quietly()
    {
        var user = await NewUser();
        var id = await AddDevice(user);
        var row = await Delivered(user.Id, "poll.created");
        await user.Client.DeleteAsync($"{DevicesUrl}/{id}");

        Assert.Equal(0, await RunDelivery());

        Assert.False((await Row(row!.Id)).PushRequested);
        Assert.Empty(Factory.Pushes.Sent);
    }
}
