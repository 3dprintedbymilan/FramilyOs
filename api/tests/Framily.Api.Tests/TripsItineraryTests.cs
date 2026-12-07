using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Framily.Api.Modules.Trips;

namespace Framily.Api.Tests;

public sealed class TripsItineraryTests : TripsTestBase
{
    private static List<string> Titles(JsonElement day) => day.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("title").GetString()!).ToList();

    [Fact]
    public async Task Items_are_grouped_by_day_and_ordered_by_start_time_then_position_with_untimed_items_first()
    {
        var world = await GroupSpace();
        var trip = IdOf(await CreateTrip(world.Member, world.SpaceId, "City", "2030-05-01", "2030-05-03"));
        await AddStop(world.Member, world.SpaceId, trip, "2030-05-02", "Dinner", "19:30");
        await AddStop(world.Member, world.SpaceId, trip, "2030-05-02", "Museum", "9:00", "11:00");
        await AddStop(world.Member, world.SpaceId, trip, "2030-05-01", "Arrive");
        await AddStop(world.Member, world.SpaceId, trip, "2030-05-02", "Pack list");
        await AddStop(world.Member, world.SpaceId, trip, "2030-05-02", "Souvenirs");

        var itinerary = await GetOk(world.Other, TripUrl(world.SpaceId, trip, "/itinerary"));
        var days = itinerary.GetProperty("days").EnumerateArray().ToList();
        Assert.Equal(["2030-05-01", "2030-05-02"], days.Select(day => day.GetProperty("day").GetString()!).ToArray());
        Assert.Equal(["Arrive"], Titles(days[0]));
        Assert.Equal(["Pack list", "Souvenirs", "Museum", "Dinner"], Titles(days[1]));
        var museum = days[1].GetProperty("items")[2];
        Assert.Equal("09:00", museum.GetProperty("startTime").GetString());
        Assert.Equal("11:00", museum.GetProperty("endTime").GetString());
        Assert.Equal("Activity", museum.GetProperty("kind").GetString());
        Assert.Equal(trip, museum.GetProperty("tripId").GetGuid());
        Assert.Equal(world.Member.Id, museum.GetProperty("createdBy").GetProperty("userId").GetGuid());
        Assert.Equal(5, (await GetTrip(world.Member, world.SpaceId, trip)).GetProperty("counts").GetProperty("itineraryItems").GetInt32());
    }

    [Fact]
    public async Task Invalid_items_are_rejected_with_field_errors()
    {
        var world = await GroupSpace();
        var trip = IdOf(await CreateTrip(world.Member, world.SpaceId, "City", "2030-05-01", "2030-05-03"));
        var url = TripUrl(world.SpaceId, trip, "/itinerary");
        async Task Bad(object body, string field) =>
            await AssertProblem(await world.Member.Client.PostAsJsonAsync(url, body), HttpStatusCode.BadRequest, "validation_failed", field);

        await Bad(new { day = "2030-05-02", title = "" }, "title");
        await Bad(new { day = "2030-05-02", title = new string('x', 101) }, "title");
        await Bad(new { title = "x" }, "day");
        await Bad(new { day = "2030-04-30", title = "x" }, "day");
        await Bad(new { day = "2030-05-04", title = "x" }, "day");
        await Bad(new { day = "2030-05-02", title = "x", startTime = "25:00" }, "startTime");
        await Bad(new { day = "2030-05-02", title = "x", endTime = "10:00" }, "endTime");
        await Bad(new { day = "2030-05-02", title = "x", startTime = "10:00", endTime = "09:00" }, "endTime");
        await Bad(new { day = "2030-05-02", title = "x", url = "http://insecure.example/" }, "url");
        await Bad(new { day = "2030-05-02", title = "x", location = new string('x', 151) }, "location");
        await Bad(new { day = "2030-05-02", title = "x", notes = new string('x', 1001) }, "notes");
        await Bad(new { day = "2030-05-02", title = "x", kind = "Party" }, "kind");
        Assert.Empty((await GetOk(world.Member, url)).GetProperty("days").EnumerateArray());
    }

    [Fact]
    public async Task Only_participants_and_managers_change_the_itinerary_while_every_member_reads_it()
    {
        var world = await GroupSpace();
        var trip = IdOf(await CreateTrip(world.Member, world.SpaceId, "City"));
        var stop = IdOf(await AddStop(world.Member, world.SpaceId, trip, "2030-05-02"));
        var url = TripUrl(world.SpaceId, trip, "/itinerary");
        var body = new { day = "2030-05-02", title = "Edited" };

        await AssertProblem(await world.Other.Client.PostAsJsonAsync(url, body), HttpStatusCode.Forbidden, "forbidden");
        await AssertProblem(await world.Other.Client.PutAsJsonAsync($"{url}/{stop}", body), HttpStatusCode.Forbidden, "forbidden");
        await AssertProblem(await world.Other.Client.DeleteAsync($"{url}/{stop}"), HttpStatusCode.Forbidden, "forbidden");
        await AssertProblem(await world.Other.Client.PostAsJsonAsync(url + "/reorder", new { day = "2030-05-02", itemIds = new[] { stop.ToString() } }), HttpStatusCode.Forbidden, "forbidden");
        Assert.Single((await GetOk(world.Other, url)).GetProperty("days").EnumerateArray());

        await Join(world.Other, world.SpaceId, trip, world.Other.Id);
        var updated = await world.Other.Client.PutAsJsonAsync($"{url}/{stop}", new { day = "2030-05-03", title = "Edited", startTime = "8:15" });
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var view = await Body(updated);
        Assert.Equal("2030-05-03", view.GetProperty("day").GetString());
        Assert.Equal("08:15", view.GetProperty("startTime").GetString());
        Assert.Equal(HttpStatusCode.Created, (await world.Admin.Client.PostAsJsonAsync(url, body)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await world.Other.Client.DeleteAsync($"{url}/{stop}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await world.Other.Client.DeleteAsync($"{url}/{stop}")).StatusCode);
    }

    [Fact]
    public async Task Reordering_needs_every_item_of_the_day_exactly_once()
    {
        var world = await GroupSpace();
        var trip = IdOf(await CreateTrip(world.Member, world.SpaceId, "City"));
        var first = IdOf(await AddStop(world.Member, world.SpaceId, trip, "2030-05-02", "A"));
        var second = IdOf(await AddStop(world.Member, world.SpaceId, trip, "2030-05-02", "B"));
        var third = IdOf(await AddStop(world.Member, world.SpaceId, trip, "2030-05-02", "C"));
        var elsewhere = IdOf(await AddStop(world.Member, world.SpaceId, trip, "2030-05-03", "Other day"));
        var url = TripUrl(world.SpaceId, trip, "/itinerary/reorder");

        var reordered = await world.Member.Client.PostAsJsonAsync(url, new { day = "2030-05-02", itemIds = new[] { third.ToString(), first.ToString(), second.ToString() } });
        Assert.Equal(HttpStatusCode.OK, reordered.StatusCode);
        var days = (await Body(reordered)).GetProperty("days").EnumerateArray().ToList();
        Assert.Equal(["C", "A", "B"], Titles(days[0]));
        Assert.Equal(["Other day"], Titles(days[1]));

        await AssertProblem(await world.Member.Client.PostAsJsonAsync(url, new { day = "2030-05-02", itemIds = new[] { first.ToString() } }), HttpStatusCode.BadRequest, "invalid_order");
        await AssertProblem(await world.Member.Client.PostAsJsonAsync(url, new { day = "2030-05-02", itemIds = new[] { first.ToString(), second.ToString(), elsewhere.ToString() } }), HttpStatusCode.BadRequest, "invalid_order");
        await AssertProblem(await world.Member.Client.PostAsJsonAsync(url, new { day = "2030-05-02", itemIds = new[] { first.ToString(), first.ToString(), second.ToString() } }), HttpStatusCode.BadRequest, "validation_failed", "itemIds");
        await AssertProblem(await world.Member.Client.PostAsJsonAsync(url, new { day = "nope", itemIds = Array.Empty<string>() }), HttpStatusCode.BadRequest, "validation_failed", "day");
    }

    [Fact]
    public async Task A_trip_holds_at_most_300_itinerary_items()
    {
        var world = await GroupSpace();
        var trip = IdOf(await CreateTrip(world.Member, world.SpaceId, "Long"));
        await WithDb(async db =>
        {
            for (var index = 0; index < TripRules.MaxItineraryItemsPerTrip; index++)
            {
                db.TripItineraryItems.Add(new ItineraryItem
                {
                    Id = Guid.NewGuid(), TripId = trip, Day = new DateOnly(2030, 5, 1), Title = $"Item {index}", Position = index, CreatedAt = DateTimeOffset.UtcNow,
                });
            }

            return await db.SaveChangesAsync();
        });

        await AssertProblem(
            await world.Member.Client.PostAsJsonAsync(TripUrl(world.SpaceId, trip, "/itinerary"), new { day = "2030-05-01", title = "One too many" }),
            HttpStatusCode.Conflict, "limit_reached");
    }
}
