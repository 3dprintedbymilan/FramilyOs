using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Framily.Api.Modules.Calendar.Sync;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Tests;

public sealed class CalendarExistingTests : CalendarSyncTestBase
{
    private static DateTimeOffset Soon => new(DateTimeOffset.UtcNow.AddDays(3).UtcDateTime.Date, TimeSpan.Zero);

    private static ExternalItem Item(string id, string title, DateTimeOffset start, string? series = null, bool allDay = false) =>
        new(id, series ?? id, title, "Office", allDay, start, allDay ? start.AddDays(1) : start.AddHours(1));

    private async Task<Guid> ConnectWithCalendars(TestUser user)
    {
        Google.Calendars.Add(new ExternalCalendar("primary-cal", "Personal", true, true, "#112233"));
        Google.Calendars.Add(new ExternalCalendar("work-cal", "Work", false, true, null));
        Google.Calendars.Add(new ExternalCalendar("holidays-cal", "Holidays", false, false, null));
        return await Connect(user);
    }

    private static Task<HttpResponseMessage> Update(TestUser user, Guid id, object body) =>
        user.Client.PutAsJsonAsync($"/api/calendar/connections/{id}", body);

    [Fact]
    public async Task The_calendar_list_names_writable_primary_and_dedicated_calendars_and_is_private()
    {
        var user = await NewUser();
        var stranger = await NewUser();
        var id = await ConnectWithCalendars(user);

        var response = await user.Client.GetAsync($"/api/calendar/connections/{id}/calendars");
        var items = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("items").EnumerateArray().ToList();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(3, items.Count);
        Assert.DoesNotContain(items, item => item.GetProperty("name").GetString() == "Framily");
        var personal = items.Single(item => item.GetProperty("id").GetString() == "primary-cal");
        Assert.True(personal.GetProperty("primary").GetBoolean());
        Assert.Equal("#112233", personal.GetProperty("color").GetString());
        Assert.False(items.Single(item => item.GetProperty("id").GetString() == "holidays-cal").GetProperty("writable").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.Client.GetAsync($"/api/calendar/connections/{id}/calendars")).StatusCode);
    }

    [Fact]
    public async Task The_target_defaults_to_the_dedicated_calendar_and_only_writable_calendars_can_be_chosen()
    {
        var user = await NewUser();
        var id = await ConnectWithCalendars(user);
        var connection = await LoadConnection(id);
        Assert.Equal(connection.DedicatedCalendarId, connection.ExternalCalendarId);
        Assert.False(connection.ImportEvents);
        Assert.Empty(connection.ImportCalendarIds);

        await AssertProblem(await Update(user, id, new { targetCalendarId = "holidays-cal" }), HttpStatusCode.BadRequest, "calendar_not_writable", "targetCalendarId");
        await AssertProblem(await Update(user, id, new { targetCalendarId = "nowhere" }), HttpStatusCode.BadRequest, "calendar_not_writable", "targetCalendarId");
        Assert.Equal(connection.DedicatedCalendarId, (await LoadConnection(id)).ExternalCalendarId);

        Assert.Equal(HttpStatusCode.OK, (await Update(user, id, new { targetCalendarId = "primary-cal" })).StatusCode);
        Assert.Equal("primary-cal", (await LoadConnection(id)).ExternalCalendarId);
        Assert.Equal(HttpStatusCode.OK, (await Update(user, id, new { targetCalendarId = "" })).StatusCode);
        Assert.Equal(connection.DedicatedCalendarId, (await LoadConnection(id)).ExternalCalendarId);
    }

    [Fact]
    public async Task An_explicit_null_target_means_the_dedicated_calendar_and_an_absent_one_changes_nothing()
    {
        var user = await NewUser();
        var id = await ConnectWithCalendars(user);
        await Update(user, id, new { targetCalendarId = "primary-cal" });
        var view = JsonDocument.Parse(await (await Update(user, id, new { showBusy = false })).Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("primary-cal", view.GetProperty("targetCalendarId").GetString());

        var reset = JsonDocument.Parse(await (await user.Client.PutAsync($"/api/calendar/connections/{id}", JsonContent.Create(new Dictionary<string, object?> { ["targetCalendarId"] = null }))).Content.ReadAsStringAsync()).RootElement;

        Assert.Equal(JsonValueKind.Null, reset.GetProperty("targetCalendarId").ValueKind);
        var connection = await LoadConnection(id);
        Assert.Equal(connection.DedicatedCalendarId, connection.ExternalCalendarId);
    }

    [Fact]
    public async Task Changing_the_target_moves_our_copies_and_never_touches_other_events()
    {
        var (owner, _, _, _, spaceId) = await CalendarSpace();
        var eventId = await CreateEventId(owner, spaceId, EventBody("Barbecue", DateTimeOffset.UtcNow.AddDays(5)));
        Assert.Equal(HttpStatusCode.OK, (await Rsvp(owner, spaceId, eventId, "Going")).StatusCode);
        var id = await ConnectWithCalendars(owner);
        await Sync();
        var original = OnlyExternal(Google);
        var dedicated = (await LoadConnection(id)).DedicatedCalendarId;
        Assert.Equal(dedicated, original.CalendarId);

        Assert.Equal(HttpStatusCode.OK, (await Update(owner, id, new { targetCalendarId = "primary-cal" })).StatusCode);
        await Sync();

        Assert.True(original.Deleted);
        var moved = OnlyExternal(Google);
        Assert.Equal("primary-cal", moved.CalendarId);
        Assert.Equal("Barbecue", moved.Item.Title);
        var maps = await WithDb(db => db.CalendarSyncMaps.AsNoTracking().ToListAsync());
        Assert.All(maps, map => Assert.Equal("primary-cal", map.CalendarId));
        Assert.Single(maps);

        var upserts = Google.UpsertCount;
        await Sync();
        Assert.Equal(upserts, Google.UpsertCount);

        Assert.Equal(HttpStatusCode.OK, (await Update(owner, id, new { targetCalendarId = "" })).StatusCode);
        await Sync();
        Assert.True(moved.Deleted);
        Assert.Equal(dedicated, OnlyExternal(Google).CalendarId);
    }

    [Fact]
    public async Task Disconnecting_removes_only_our_copies_from_an_existing_target_calendar()
    {
        var (owner, _, _, _, spaceId) = await CalendarSpace();
        var eventId = await CreateEventId(owner, spaceId, EventBody("Barbecue", DateTimeOffset.UtcNow.AddDays(5)));
        Assert.Equal(HttpStatusCode.OK, (await Rsvp(owner, spaceId, eventId, "Going")).StatusCode);
        var id = await ConnectWithCalendars(owner);
        Assert.Equal(HttpStatusCode.OK, (await Update(owner, id, new { targetCalendarId = "primary-cal" })).StatusCode);
        await Sync();
        var copy = OnlyExternal(Google);

        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.DeleteAsync($"/api/calendar/connections/{id}")).StatusCode);

        Assert.True(copy.Deleted);
        Assert.DoesNotContain("primary-cal", Google.CalendarsDeleted);
        Assert.Single(Google.CalendarsDeleted);
    }

    [Fact]
    public async Task Imported_events_are_private_window_limited_and_shown_only_to_their_owner()
    {
        var (owner, admin, _, _, spaceId) = await CalendarSpace();
        var id = await ConnectWithCalendars(owner);
        Google.Window["work-cal"] =
        [
            Item("e1", "Dentist", Soon.AddHours(9)),
            Item("e2", "Day off", Soon.AddDays(1), allDay: true),
        ];
        Google.Window["primary-cal"] = [Item("e3", "Secret therapy", Soon.AddHours(12))];

        Assert.Equal(HttpStatusCode.OK, (await Update(owner, id, new { importEvents = true, importCalendarIds = new[] { "work-cal" } })).StatusCode);
        await Sync();

        var window = $"from={Soon:yyyy-MM-dd}&to={Soon.AddDays(5):yyyy-MM-dd}";
        var mine = OfType(await CalendarItems(owner, $"/api/me/calendar?{window}"), "external");
        Assert.Equal(2, mine.Count);
        var dentist = mine.Single(item => item.GetProperty("title").GetString() == "Dentist");
        Assert.Equal(id, dentist.GetProperty("connectionId").GetGuid());
        Assert.Equal("Work", dentist.GetProperty("calendarName").GetString());
        Assert.Equal("Office", dentist.GetProperty("location").GetString());
        Assert.False(dentist.GetProperty("allDay").GetBoolean());
        Assert.Contains("T09:00:00", dentist.GetProperty("start").GetString());
        var dayOff = mine.Single(item => item.GetProperty("title").GetString() == "Day off");
        Assert.True(dayOff.GetProperty("allDay").GetBoolean());
        Assert.Equal($"{Soon.AddDays(1):yyyy-MM-dd}", dayOff.GetProperty("start").GetString());
        Assert.Equal($"{Soon.AddDays(2):yyyy-MM-dd}", dayOff.GetProperty("end").GetString());
        Assert.DoesNotContain(mine, item => item.GetProperty("title").GetString() == "Secret therapy");

        Assert.Empty(OfType(await CalendarItems(owner, $"/api/me/calendar?{window}&external=false"), "external"));
        Assert.Empty(OfType(await CalendarItems(admin, $"/api/me/calendar?{window}"), "external"));
        Assert.Empty(OfType(await CalendarItems(admin, $"/api/spaces/{spaceId}/calendar?{window}"), "external"));
        Assert.Empty(OfType(await CalendarItems(owner, $"/api/spaces/{spaceId}/calendar?{window}"), "external"));
        Assert.Empty(OfType(await CalendarItems(owner, $"/api/me/calendar?from={Soon.AddDays(40):yyyy-MM-dd}&to={Soon.AddDays(45):yyyy-MM-dd}"), "external"));
    }

    [Fact]
    public async Task Imported_events_never_reach_the_ics_feed_the_export_of_others_or_notifications()
    {
        var (owner, admin, _, _, _) = await CalendarSpace();
        var id = await ConnectWithCalendars(owner);
        Google.Window["work-cal"] = [Item("e1", "Dentist appointment", Soon.AddHours(9))];
        Assert.Equal(HttpStatusCode.OK, (await Update(owner, id, new { importEvents = true, importCalendarIds = new[] { "work-cal" } })).StatusCode);
        await Sync();
        Assert.Single(await WithDb(db => db.ExternalEvents.ToListAsync()));

        var feed = await FeedText(await CreateFeed(owner));
        Assert.DoesNotContain("Dentist", feed);
        var adminExport = await (await admin.Client.GetAsync("/api/accounts/me/export")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("Dentist", adminExport);
        var ownerExport = await (await owner.Client.GetAsync("/api/accounts/me/export")).Content.ReadAsStringAsync();
        Assert.Contains("Dentist appointment", ownerExport);
        Assert.DoesNotContain("secret", ownerExport, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(await WithDb(db => db.Notifications.Select(row => row.PayloadJson).ToListAsync()), payload => payload.Contains("Dentist"));
    }

    [Fact]
    public async Task Deselecting_a_calendar_or_turning_import_off_removes_its_events_immediately()
    {
        var user = await NewUser();
        var id = await ConnectWithCalendars(user);
        Google.Window["work-cal"] = [Item("e1", "Dentist", Soon.AddHours(9))];
        Google.Window["primary-cal"] = [Item("e2", "Lunch", Soon.AddHours(12))];
        await Update(user, id, new { importEvents = true, importCalendarIds = new[] { "work-cal", "primary-cal" } });
        await Sync();
        Assert.Equal(2, await WithDb(db => db.ExternalEvents.CountAsync()));

        await Update(user, id, new { importCalendarIds = new[] { "primary-cal" } });
        Assert.Equal(["Lunch"], await WithDb(db => db.ExternalEvents.Select(row => row.Title).ToListAsync()));

        await Update(user, id, new { importEvents = false });
        Assert.Equal(0, await WithDb(db => db.ExternalEvents.CountAsync()));
    }

    [Fact]
    public async Task Removed_or_changed_external_events_are_pruned_and_updated_on_the_next_import()
    {
        var user = await NewUser();
        var id = await ConnectWithCalendars(user);
        Google.Window["work-cal"] = [Item("e1", "Dentist", Soon.AddHours(9)), Item("e2", "Lunch", Soon.AddHours(12))];
        await Update(user, id, new { importEvents = true, importCalendarIds = new[] { "work-cal" } });
        await Sync();

        Google.Window["work-cal"] = [Item("e1", "Dentist (moved)", Soon.AddHours(10))];
        await Update(user, id, new { importCalendarIds = new[] { "work-cal" } });
        await Sync();

        var rows = await WithDb(db => db.ExternalEvents.AsNoTracking().ToListAsync());
        var row = Assert.Single(rows);
        Assert.Equal("Dentist (moved)", row.Title);
        Assert.Equal(Soon.AddHours(10), row.StartsAt);
    }

    [Fact]
    public async Task Imports_are_throttled_between_syncs_and_the_pull_is_not_repeated_needlessly()
    {
        var user = await NewUser();
        var id = await ConnectWithCalendars(user);
        Google.Window["work-cal"] = [Item("e1", "Dentist", Soon.AddHours(9))];
        await Update(user, id, new { importEvents = true, importCalendarIds = new[] { "work-cal" } });
        await Sync();
        var windows = Google.Calls.Count(call => call == "window");

        await Sync();
        await Sync();

        Assert.Equal(windows, Google.Calls.Count(call => call == "window"));
    }

    [Fact]
    public async Task Events_we_pushed_ourselves_are_not_imported_again_even_from_the_target_calendar()
    {
        var (owner, _, _, _, spaceId) = await CalendarSpace();
        var eventId = await CreateEventId(owner, spaceId, EventBody("Barbecue", DateTimeOffset.UtcNow.AddDays(5)));
        Assert.Equal(HttpStatusCode.OK, (await Rsvp(owner, spaceId, eventId, "Going")).StatusCode);
        var id = await ConnectWithCalendars(owner);
        Assert.Equal(HttpStatusCode.OK, (await Update(owner, id, new { targetCalendarId = "primary-cal" })).StatusCode);
        await Sync();
        var pushed = OnlyExternal(Google);
        Google.Window["primary-cal"] =
        [
            Item(pushed.Id + "_instance", "Barbecue", DateTimeOffset.UtcNow.AddDays(5), series: pushed.Id),
            Item("own-1", "My own meeting", DateTimeOffset.UtcNow.AddDays(6)),
            Item("old", "Foreign copy", DateTimeOffset.UtcNow.AddDays(6), series: "abc@framily"),
        ];

        await Update(owner, id, new { importEvents = true, importCalendarIds = new[] { "primary-cal" } });
        await Sync();

        Assert.Equal(["My own meeting"], await WithDb(db => db.ExternalEvents.Select(row => row.Title).ToListAsync()));
        Assert.False(OnlyExternal(Google).Deleted);
    }

    [Fact]
    public async Task Imported_events_are_busy_times_but_all_day_items_and_pushed_items_are_not()
    {
        var user = await NewUser();
        Google.Calendars.Add(new ExternalCalendar("work-cal", "Work", false, true, null));
        var id = await Connect(user, showBusy: true);
        Google.Window["work-cal"] = [Item("e1", "Dentist", Soon.AddHours(9)), Item("e2", "Holiday", Soon, allDay: true)];
        await Update(user, id, new { importEvents = true, importCalendarIds = new[] { "work-cal" } });
        await Sync();

        var response = await user.Client.GetAsync($"/api/me/calendar/busy?from={Soon:yyyy-MM-dd}&to={Soon.AddDays(1):yyyy-MM-dd}");
        var items = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("items").EnumerateArray().ToList();

        var busy = Assert.Single(items);
        Assert.Contains("T09:00:00", busy.GetProperty("start").GetString());
    }

    [Fact]
    public async Task The_target_cannot_be_changed_while_the_connection_needs_reauth()
    {
        var user = await NewUser();
        var id = await ConnectWithCalendars(user);
        await WithDb(async db =>
        {
            await db.CalendarConnections.Where(row => row.Id == id).ExecuteUpdateAsync(set => set.SetProperty(row => row.Status, "needs_reauth"));
            return 0;
        });

        await AssertProblem(await Update(user, id, new { targetCalendarId = "primary-cal" }), HttpStatusCode.Conflict, "reauth_required");
        await AssertProblem(await user.Client.GetAsync($"/api/calendar/connections/{id}/calendars"), HttpStatusCode.Conflict, "reauth_required");
    }

    [Fact]
    public async Task Provider_listing_failures_surface_as_reauth_or_bad_gateway()
    {
        var user = await NewUser();
        var id = await ConnectWithCalendars(user);
        Google.Fault = new ProviderException(ProviderFailureKind.Transient, "down");
        await AssertProblem(await user.Client.GetAsync($"/api/calendar/connections/{id}/calendars"), HttpStatusCode.BadGateway, "provider_unreachable");

        Google.Fault = new ProviderException(ProviderFailureKind.Unauthorized, "expired");
        await AssertProblem(await user.Client.GetAsync($"/api/calendar/connections/{id}/calendars"), HttpStatusCode.Conflict, "reauth_required");
        Assert.Equal("needs_reauth", (await LoadConnection(id)).Status);
    }

    [Fact]
    public async Task Deleting_a_connection_or_the_account_removes_imported_events()
    {
        var (owner, _, _, _, _) = await CalendarSpace();
        var id = await ConnectWithCalendars(owner);
        Google.Window["work-cal"] = [Item("e1", "Dentist", Soon.AddHours(9))];
        await Update(owner, id, new { importEvents = true, importCalendarIds = new[] { "work-cal" } });
        await Sync();
        Assert.Equal(1, await WithDb(db => db.ExternalEvents.CountAsync()));

        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.DeleteAsync($"/api/calendar/connections/{id}")).StatusCode);
        Assert.Equal(0, await WithDb(db => db.ExternalEvents.CountAsync()));

        var again = await ConnectWithCalendars(owner);
        await Update(owner, again, new { importEvents = true, importCalendarIds = new[] { "work-cal" } });
        await Sync();
        Assert.Equal(1, await WithDb(db => db.ExternalEvents.CountAsync()));
        await DeleteAccount(owner);
        Assert.Equal(0, await WithDb(db => db.ExternalEvents.CountAsync()));
    }

    [Fact]
    public async Task Unknown_calendars_in_the_import_list_are_refused()
    {
        var user = await NewUser();
        var id = await ConnectWithCalendars(user);

        await AssertProblem(await Update(user, id, new { importCalendarIds = new[] { "nowhere" } }), HttpStatusCode.BadRequest, "unknown_calendar", "importCalendarIds");
        await AssertProblem(await Update(user, id, new { importCalendarIds = Enumerable.Range(0, 51).Select(number => "c" + number).ToArray() }), HttpStatusCode.BadRequest, "invalid_calendars");
        Assert.Empty((await LoadConnection(id)).ImportCalendarIds);
    }

    [Fact]
    public async Task Reconnecting_the_same_account_keeps_the_chosen_target_and_imports()
    {
        var user = await NewUser();
        var id = await ConnectWithCalendars(user);
        await Update(user, id, new { targetCalendarId = "primary-cal", importEvents = true, importCalendarIds = new[] { "work-cal" } });

        Assert.Equal(id, await Connect(user));

        var connection = await LoadConnection(id);
        Assert.Equal("primary-cal", connection.ExternalCalendarId);
        Assert.Equal(["work-cal"], connection.ImportCalendarIds);
        Assert.NotEqual("primary-cal", connection.DedicatedCalendarId);
    }

    [Fact]
    public async Task Icloud_connects_with_an_app_password_that_is_stored_encrypted_and_never_returned()
    {
        var user = await NewUser();
        Factory.Calendars.ICloud.VerifyLabel = "me@icloud.com";
        var providers = (await Connections(user)).GetProperty("providers").EnumerateArray().ToDictionary(item => item.GetProperty("provider").GetString()!, item => item);
        Assert.True(providers["icloud"].GetProperty("available").GetBoolean());
        Assert.Equal("password", providers["icloud"].GetProperty("auth").GetString());
        Assert.Equal("link", providers["ics"].GetProperty("auth").GetString());

        var response = await user.Client.PostAsJsonAsync("/api/calendar/connections/icloud", new { appleId = "me@icloud.com", appPassword = "abcd-efgh-ijkl-mnop" });
        var text = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.DoesNotContain("abcd-efgh", text);
        Assert.Equal("me@icloud.com:abcd-efgh-ijkl-mnop", Assert.Single(Factory.Calendars.ICloud.VerifiedSecrets));
        var row = await WithDb(db => db.CalendarConnections.AsNoTracking().SingleAsync(item => item.UserId == user.Id));
        Assert.Equal("icloud", row.Provider);
        Assert.DoesNotContain("abcd-efgh", row.RefreshTokenProtected);
        Assert.Equal(Factory.Calendars.ICloud.CalendarsCreated.Single(), row.ExternalCalendarId);
        Assert.Equal(row.ExternalCalendarId, row.DedicatedCalendarId);
        var list = await (await user.Client.GetAsync("/api/calendar/connections")).Content.ReadAsStringAsync();
        var export = await (await user.Client.GetAsync("/api/accounts/me/export")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("abcd-efgh", list);
        Assert.DoesNotContain("abcd-efgh", export);
        Assert.Contains("me@icloud.com", list);
    }

    [Fact]
    public async Task Icloud_pushes_events_through_the_same_sync_model()
    {
        var (owner, _, _, _, spaceId) = await CalendarSpace();
        var eventId = await CreateEventId(owner, spaceId, EventBody("Barbecue", DateTimeOffset.UtcNow.AddDays(5)));
        Assert.Equal(HttpStatusCode.OK, (await Rsvp(owner, spaceId, eventId, "Going")).StatusCode);

        Assert.Equal(HttpStatusCode.Created, (await owner.Client.PostAsJsonAsync("/api/calendar/connections/icloud", new { appleId = "me@icloud.com", appPassword = "abcd-efgh-ijkl-mnop" })).StatusCode);
        await Sync();

        Assert.Equal("Barbecue", OnlyExternal(Factory.Calendars.ICloud).Item.Title);
    }

    [Fact]
    public async Task Icloud_rejects_bad_input_wrong_passwords_and_outages_without_echoing_the_password()
    {
        var user = await NewUser();
        var client = user.Client;
        await AssertProblem(await client.PostAsJsonAsync("/api/calendar/connections/icloud", new { appleId = "", appPassword = "abcd-efgh-ijkl-mnop" }), HttpStatusCode.BadRequest, "validation_failed", "appleId");
        await AssertProblem(await client.PostAsJsonAsync("/api/calendar/connections/icloud", new { appleId = "me@icloud.com", appPassword = "short" }), HttpStatusCode.BadRequest, "validation_failed", "appPassword");
        Assert.Empty(Factory.Calendars.ICloud.VerifiedSecrets);

        Factory.Calendars.ICloud.VerifyFault = new ProviderException(ProviderFailureKind.Unauthorized, "401");
        var wrong = await client.PostAsJsonAsync("/api/calendar/connections/icloud", new { appleId = "me@icloud.com", appPassword = "wrong-wrong-wrong" });
        await AssertProblem(wrong, HttpStatusCode.BadRequest, "invalid_credentials", "appPassword");
        Assert.DoesNotContain("wrong-wrong", await wrong.Content.ReadAsStringAsync());

        Factory.Calendars.ICloud.VerifyFault = new ProviderException(ProviderFailureKind.Transient, "down");
        await AssertProblem(await client.PostAsJsonAsync("/api/calendar/connections/icloud", new { appleId = "me@icloud.com", appPassword = "abcd-efgh-ijkl-mnop" }), HttpStatusCode.BadGateway, "provider_unreachable");
        Assert.Empty((await Connections(user)).GetProperty("connections").EnumerateArray());
    }

    [Fact]
    public async Task Reconnecting_icloud_replaces_the_password_without_a_second_connection()
    {
        var user = await NewUser();
        await user.Client.PostAsJsonAsync("/api/calendar/connections/icloud", new { appleId = "me@icloud.com", appPassword = "abcd-efgh-ijkl-mnop" });
        var first = await WithDb(db => db.CalendarConnections.AsNoTracking().SingleAsync());
        await WithDb(async db =>
        {
            await db.CalendarConnections.ExecuteUpdateAsync(set => set.SetProperty(row => row.Status, "needs_reauth"));
            return 0;
        });

        await user.Client.PostAsJsonAsync("/api/calendar/connections/icloud", new { appleId = "me@icloud.com", appPassword = "wxyz-wxyz-wxyz-wxyz" });

        var second = await WithDb(db => db.CalendarConnections.AsNoTracking().SingleAsync());
        Assert.Equal(first.Id, second.Id);
        Assert.Equal("active", second.Status);
        Assert.NotEqual(first.RefreshTokenProtected, second.RefreshTokenProtected);
        Assert.Single(Factory.Calendars.ICloud.CalendarsCreated);
    }

    [Theory]
    [InlineData("http://example.com/a.ics")]
    [InlineData("https://127.0.0.1/a.ics")]
    [InlineData("https://169.254.169.254/latest/meta-data/")]
    [InlineData("https://localhost/a.ics")]
    [InlineData("file:///etc/passwd")]
    [InlineData("not a link")]
    [InlineData("")]
    public async Task Calendar_links_that_are_not_public_https_are_refused_before_any_fetch(string url)
    {
        var user = await NewUser();

        await AssertProblem(await user.Client.PostAsJsonAsync("/api/calendar/connections/ics", new { url, name = "Link" }), HttpStatusCode.BadRequest, "invalid_url", "url");

        Assert.Empty(Factory.Calendars.Ics.VerifiedSecrets);
        Assert.Empty((await Connections(user)).GetProperty("connections").EnumerateArray());
    }

    [Fact]
    public async Task A_calendar_link_is_read_only_imports_its_events_and_keeps_the_url_encrypted()
    {
        var user = await NewUser();
        var response = await user.Client.PostAsJsonAsync("/api/calendar/connections/ics", new { url = "webcal://example.com/private-token-123/cal.ics", name = "Football club" });
        var text = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.DoesNotContain("private-token-123", text);
        var view = JsonDocument.Parse(text).RootElement;
        Assert.Equal("ics", view.GetProperty("provider").GetString());
        Assert.Equal("Football club", view.GetProperty("name").GetString());
        Assert.False(view.GetProperty("writable").GetBoolean());
        Assert.True(view.GetProperty("importEvents").GetBoolean());
        var id = view.GetProperty("id").GetGuid();
        Assert.Equal("https://example.com/private-token-123/cal.ics", Assert.Single(Factory.Calendars.Ics.VerifiedSecrets));
        var row = await LoadConnection(id);
        Assert.DoesNotContain("private-token-123", row.RefreshTokenProtected);

        Factory.Calendars.Ics.Window["ics"] = [Item("m1", "Match day", Soon.AddHours(15))];
        await Sync();

        var window = $"from={Soon:yyyy-MM-dd}&to={Soon.AddDays(2):yyyy-MM-dd}";
        var item = Assert.Single(OfType(await CalendarItems(user, $"/api/me/calendar?{window}"), "external"));
        Assert.Equal("Football club", item.GetProperty("calendarName").GetString());
        Assert.Equal("Match day", item.GetProperty("title").GetString());
        Assert.Empty(Factory.Calendars.Ics.Events);

        await AssertProblem(await Update(user, id, new { targetCalendarId = "x" }), HttpStatusCode.BadRequest, "calendar_not_writable", "targetCalendarId");
        var export = await (await user.Client.GetAsync("/api/accounts/me/export")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("private-token-123", export);
        Assert.Contains("Match day", export);
    }

    [Fact]
    public async Task Several_calendar_links_are_allowed_up_to_the_limit_and_each_can_be_removed()
    {
        var user = await NewUser();
        var ids = new List<Guid>();
        for (var number = 0; number < CalendarSyncRules.MaxIcsLinksPerUser; number++)
        {
            var response = await user.Client.PostAsJsonAsync("/api/calendar/connections/ics", new { url = $"https://example.com/{number}.ics", name = $"Link {number}" });
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            ids.Add(JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetGuid());
        }

        await AssertProblem(await user.Client.PostAsJsonAsync("/api/calendar/connections/ics", new { url = "https://example.com/extra.ics", name = "Extra" }), HttpStatusCode.Conflict, "limit_reached");
        Assert.Equal(HttpStatusCode.NoContent, (await user.Client.DeleteAsync($"/api/calendar/connections/{ids[0]}")).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await user.Client.PostAsJsonAsync("/api/calendar/connections/ics", new { url = "https://example.com/extra.ics", name = "Extra" })).StatusCode);
    }

    [Fact]
    public async Task An_unreachable_or_invalid_url_is_reported_and_not_saved()
    {
        var user = await NewUser();
        Factory.Calendars.Ics.VerifyFault = new ProviderException(ProviderFailureKind.Rejected, "The link does not point to a calendar.");
        await AssertProblem(await user.Client.PostAsJsonAsync("/api/calendar/connections/ics", new { url = "https://example.com/a.ics", name = "Link" }), HttpStatusCode.BadRequest, "invalid_url", "url");

        Factory.Calendars.Ics.VerifyFault = new ProviderException(ProviderFailureKind.Transient, "down");
        await AssertProblem(await user.Client.PostAsJsonAsync("/api/calendar/connections/ics", new { url = "https://example.com/a.ics", name = "Link" }), HttpStatusCode.BadGateway, "provider_unreachable");
        await AssertProblem(await user.Client.PostAsJsonAsync("/api/calendar/connections/ics", new { url = "https://example.com/a.ics", name = "" }), HttpStatusCode.BadRequest, "validation_failed", "name");
        Assert.Empty((await Connections(user)).GetProperty("connections").EnumerateArray());
    }

    [Fact]
    public async Task Link_and_calendar_endpoints_require_sign_in()
    {
        var anonymous = NewClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync("/api/calendar/connections/ics", new { url = "https://example.com/a.ics", name = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync("/api/calendar/connections/icloud", new { appleId = "a@b.c", appPassword = "abcd-efgh-ijkl" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"/api/calendar/connections/{Guid.NewGuid()}/calendars")).StatusCode);
    }
}
