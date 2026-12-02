using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Framily.Api.Modules.Calendar;
using Framily.Api.Modules.Trips;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Framily.Api.Tests;

public sealed class TripsCalendarTests : TripsTestBase
{
    private static readonly DateOnly Now = DateOnly.FromDateTime(DateTime.UtcNow);

    private static string Day(int offset) => Now.AddDays(offset).ToString("yyyy-MM-dd");

    private static async Task<List<JsonElement>> Items(TestUser user, string url)
    {
        var response = await user.Client.GetAsync(url);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"GET {url} answered {(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.GetProperty("items").EnumerateArray().Select(item => item.Clone()).ToList();
    }

    private static Task<List<JsonElement>> SpaceCalendar(TestUser user, Guid spaceId, int from = -2, int to = 40) =>
        Items(user, Url(spaceId, $"/calendar?from={Day(from)}&to={Day(to)}"));

    private static List<JsonElement> OfType(IEnumerable<JsonElement> items, string type) =>
        items.Where(item => item.GetProperty("type").GetString() == type).ToList();

    private async Task<string> FeedOf(TestUser user)
    {
        var created = await user.Client.PostAsync("/api/me/calendar-feed", null);
        var url = (await Body(created)).GetProperty("url").GetString()!;
        var response = await NewClient().GetAsync(new Uri(url).AbsolutePath);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    private Task<int> RunReminders(DateOnly today) =>
        WithScope(provider => provider.GetRequiredService<CalendarReminderService>().SendDueRemindersAsync(today, CancellationToken.None));

    private async Task<T> WithScope<T>(Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider);
    }

    [Fact]
    public async Task A_dated_trip_is_a_multi_day_all_day_item_for_every_member_with_an_exclusive_end()
    {
        var world = await GroupSpace();
        var trip = IdOf(await CreateTrip(world.Member, world.SpaceId, "Lisbon", Day(10), Day(13), new { Destination = "Portugal" }));
        await CreateTrip(world.Member, world.SpaceId, "Someday");

        foreach (var viewer in new[] { world.Member, world.Other, world.Owner })
        {
            var item = Assert.Single(OfType(await SpaceCalendar(viewer, world.SpaceId), "trip"));
            Assert.Equal(trip, item.GetProperty("id").GetGuid());
            Assert.Equal(trip, item.GetProperty("tripId").GetGuid());
            Assert.Equal(world.SpaceId, item.GetProperty("spaceId").GetGuid());
            Assert.Equal("Lisbon", item.GetProperty("title").GetString());
            Assert.Equal(Day(10), item.GetProperty("start").GetString());
            Assert.Equal(Day(14), item.GetProperty("end").GetString());
            Assert.True(item.GetProperty("allDay").GetBoolean());
            Assert.Equal("Portugal", item.GetProperty("location").GetString());
        }

        var personal = OfType(await Items(world.Other, $"/api/me/calendar?from={Day(-2)}&to={Day(40)}"), "trip");
        Assert.Single(personal);
    }

    [Fact]
    public async Task Trips_outside_the_range_cancelled_or_deleted_are_not_listed()
    {
        var world = await GroupSpace();
        var inside = IdOf(await CreateTrip(world.Member, world.SpaceId, "Inside", Day(5), Day(8)));
        var straddling = IdOf(await CreateTrip(world.Member, world.SpaceId, "Straddling", Day(-5), Day(3)));
        await CreateTrip(world.Member, world.SpaceId, "Far", Day(100), Day(102));
        var cancelled = IdOf(await CreateTrip(world.Member, world.SpaceId, "Cancelled", Day(6), Day(7)));
        var deleted = IdOf(await CreateTrip(world.Member, world.SpaceId, "Deleted", Day(6), Day(7)));
        Assert.Equal(HttpStatusCode.OK, (await world.Member.Client.PostAsync(TripUrl(world.SpaceId, cancelled, "/cancel"), null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await world.Member.Client.DeleteAsync(TripUrl(world.SpaceId, deleted))).StatusCode);

        var ids = OfType(await SpaceCalendar(world.Other, world.SpaceId), "trip").Select(item => item.GetProperty("id").GetGuid()).ToList();

        Assert.Equal([straddling, inside], ids);
    }

    [Fact]
    public async Task Itinerary_items_with_a_time_are_visible_to_participants_only_as_floating_times()
    {
        var world = await GroupSpace();
        var trip = IdOf(await CreateTrip(world.Member, world.SpaceId, "Lisbon", Day(10), Day(12)));
        var timed = IdOf(await AddStop(world.Member, world.SpaceId, trip, Day(10), "Pastel de nata", "09:30", "10:15"));
        var open = IdOf(await AddStop(world.Member, world.SpaceId, trip, Day(11), "Open end", "14:00"));
        await AddStop(world.Member, world.SpaceId, trip, Day(10), "Wander around");

        var seen = OfType(await SpaceCalendar(world.Member, world.SpaceId), "trip_item");

        Assert.Equal([timed, open], seen.Select(item => item.GetProperty("id").GetGuid()).ToList());
        Assert.Equal($"{Day(10)}T09:30:00", seen[0].GetProperty("start").GetString());
        Assert.Equal($"{Day(10)}T10:15:00", seen[0].GetProperty("end").GetString());
        Assert.False(seen[0].GetProperty("allDay").GetBoolean());
        Assert.Equal(trip, seen[0].GetProperty("tripId").GetGuid());
        Assert.Equal(JsonValueKind.Null, seen[1].GetProperty("end").ValueKind);

        Assert.Empty(OfType(await SpaceCalendar(world.Other, world.SpaceId), "trip_item"));
        Assert.Single(OfType(await SpaceCalendar(world.Other, world.SpaceId), "trip"));
        Assert.Empty(OfType(await Items(world.Other, $"/api/me/calendar?from={Day(-2)}&to={Day(40)}"), "trip_item"));

        Assert.Equal(HttpStatusCode.OK, (await Join(world.Member, world.SpaceId, trip, world.Other.Id)).StatusCode);
        Assert.Equal(2, OfType(await SpaceCalendar(world.Other, world.SpaceId), "trip_item").Count);
        Assert.Equal(2, OfType(await Items(world.Other, $"/api/me/calendar?from={Day(-2)}&to={Day(40)}"), "trip_item").Count);
    }

    [Fact]
    public async Task Festivals_appear_as_all_day_items_for_every_member()
    {
        var world = await GroupSpace();
        var festival = await CreatedBody(world.Member, Url(world.SpaceId, "/festivals"), new { name = "Pukkelpop", location = "Kiewit", startDate = Day(20), endDate = Day(22) });

        var item = Assert.Single(OfType(await SpaceCalendar(world.Other, world.SpaceId), "festival"));

        Assert.Equal(IdOf(festival), item.GetProperty("id").GetGuid());
        Assert.Equal("Pukkelpop", item.GetProperty("title").GetString());
        Assert.Equal(Day(20), item.GetProperty("start").GetString());
        Assert.Equal(Day(23), item.GetProperty("end").GetString());
        Assert.True(item.GetProperty("allDay").GetBoolean());
        Assert.Equal("Kiewit", item.GetProperty("location").GetString());
    }

    [Fact]
    public async Task A_space_with_the_trips_module_off_shows_no_trip_festival_or_stop_items()
    {
        var world = await GroupSpace();
        var trip = IdOf(await CreateTrip(world.Member, world.SpaceId, "Lisbon", Day(10), Day(12)));
        await AddStop(world.Member, world.SpaceId, trip, Day(10), "Walk", "09:00");
        await CreatedBody(world.Member, Url(world.SpaceId, "/festivals"), new { name = "Fest", startDate = Day(20), endDate = Day(21) });
        await SetModule(world.Owner, world.SpaceId, "trips", false);

        var items = await SpaceCalendar(world.Member, world.SpaceId);

        Assert.Empty(OfType(items, "trip"));
        Assert.Empty(OfType(items, "trip_item"));
        Assert.Empty(OfType(items, "festival"));
    }

    [Fact]
    public async Task The_ics_feed_carries_only_the_trips_the_user_participates_in_as_all_day_events()
    {
        var world = await GroupSpace();
        var trip = IdOf(await CreateTrip(world.Member, world.SpaceId, "Lisbon, trip", Day(10), Day(12), new { Destination = "Portugal" }));
        var hidden = IdOf(await CreateTrip(world.Other, world.SpaceId, "Other trip", Day(15), Day(16)));
        var cancelled = IdOf(await CreateTrip(world.Member, world.SpaceId, "Cancelled", Day(17), Day(18)));
        await world.Member.Client.PostAsync(TripUrl(world.SpaceId, cancelled, "/cancel"), null);
        await AddStop(world.Member, world.SpaceId, trip, Day(10), "Walk", "09:00");

        var feed = await FeedOf(world.Member);
        var events = feed.Replace("\r\n ", "").Split("\r\n").ToList();

        Assert.Contains($"UID:trip-{trip}@framily", events);
        Assert.DoesNotContain($"UID:trip-{hidden}@framily", events);
        Assert.DoesNotContain($"UID:trip-{cancelled}@framily", events);
        Assert.Contains($"DTSTART;VALUE=DATE:{Now.AddDays(10):yyyyMMdd}", events);
        Assert.Contains($"DTEND;VALUE=DATE:{Now.AddDays(13):yyyyMMdd}", events);
        Assert.Contains("SUMMARY:Lisbon\\, trip", events);
        Assert.Contains("LOCATION:Portugal", events);
        Assert.DoesNotContain(events, line => line.Contains("Walk", StringComparison.Ordinal));
        Assert.DoesNotContain($"UID:trip-{trip}@framily", (await FeedOf(world.Admin)).Replace("\r\n ", "").Split("\r\n"));
        Assert.Contains($"UID:trip-{hidden}@framily", (await FeedOf(world.Other)).Replace("\r\n ", "").Split("\r\n"));
    }

    [Fact]
    public async Task Reminders_go_to_participants_seven_and_one_day_before_the_start_and_only_once()
    {
        var world = await GroupSpace();
        var trip = IdOf(await CreateTrip(world.Member, world.SpaceId, "Lisbon", Day(7), Day(9)));
        await Join(world.Member, world.SpaceId, trip, world.Admin.Id);
        var tomorrow = IdOf(await CreateTrip(world.Other, world.SpaceId, "Tomorrow", Day(1), Day(2)));
        var cancelled = IdOf(await CreateTrip(world.Member, world.SpaceId, "Cancelled", Day(7), Day(8)));
        await world.Member.Client.PostAsync(TripUrl(world.SpaceId, cancelled, "/cancel"), null);

        var first = await RunReminders(Now);
        var rows = await WithDb(db => db.Notifications.AsNoTracking().Where(row => row.Type == "trip.reminder" && row.SpaceId == world.SpaceId).ToListAsync());

        Assert.Equal(3, first);
        Assert.Equal(3, rows.Count);
        var lisbon = rows.Where(row => JsonDocument.Parse(row.PayloadJson).RootElement.GetProperty("tripId").GetGuid() == trip).ToList();
        Assert.Equal(new[] { world.Admin.Id, world.Member.Id }.Order(), lisbon.Select(row => row.UserId).Order());
        var payload = JsonDocument.Parse(lisbon[0].PayloadJson).RootElement;
        Assert.Equal(7, payload.GetProperty("daysBefore").GetInt32());
        Assert.Equal(Day(7), payload.GetProperty("startDate").GetString());
        Assert.Equal("Lisbon", payload.GetProperty("tripName").GetString());
        var soon = rows.Single(row => JsonDocument.Parse(row.PayloadJson).RootElement.GetProperty("tripId").GetGuid() == tomorrow);
        Assert.Equal(world.Other.Id, soon.UserId);
        Assert.Equal(1, JsonDocument.Parse(soon.PayloadJson).RootElement.GetProperty("daysBefore").GetInt32());

        Assert.Equal(0, await RunReminders(Now));
        Assert.Equal(3, (await WithDb(db => db.Notifications.CountAsync(row => row.Type == "trip.reminder" && row.SpaceId == world.SpaceId))));
    }

    [Fact]
    public async Task Reminders_skip_spaces_where_the_trips_module_is_off()
    {
        var world = await GroupSpace();
        await CreateTrip(world.Member, world.SpaceId, "Lisbon", Day(7), Day(9));
        await SetModule(world.Owner, world.SpaceId, "trips", false);

        Assert.Equal(0, await RunReminders(Now));
    }
}
