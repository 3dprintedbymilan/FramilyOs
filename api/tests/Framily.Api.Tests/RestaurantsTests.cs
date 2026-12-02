using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Framily.Api.Modules.Trips;

namespace Framily.Api.Tests;

public sealed class RestaurantsTests : TripsTestBase
{
    private static string RestaurantUrl(Guid spaceId, string suffix = "") => Url(spaceId, "/restaurants" + suffix);

    private static Task<JsonElement> AddRestaurant(TestUser user, Guid spaceId, string name = "Bistro Zuid", object? extra = null)
    {
        var body = new Dictionary<string, object?> { ["name"] = name };
        if (extra is not null)
        {
            foreach (var property in extra.GetType().GetProperties())
            {
                body[char.ToLowerInvariant(property.Name[0]) + property.Name[1..]] = property.GetValue(extra);
            }
        }

        return CreatedBody(user, RestaurantUrl(spaceId), body);
    }

    private static async Task<List<string>> Names(TestUser user, string url) =>
        (await GetOk(user, url)).GetProperty("items").EnumerateArray().Select(item => item.GetProperty("name").GetString()!).ToList();

    [Fact]
    public async Task Adding_a_restaurant_returns_the_documented_shape()
    {
        var world = await GroupSpace();
        var trip = IdOf(await CreateTrip(world.Member, world.SpaceId, "Lisbon"));
        var restaurant = await AddRestaurant(world.Member, world.SpaceId, "  Time Out ", new
        {
            Cuisine = "Portuguese", City = "Lisbon", Url = "https://timeout.example/market", Notes = "Go hungry", PriceLevel = 2, TripId = trip,
        });

        Assert.Equal("Time Out", restaurant.GetProperty("name").GetString());
        Assert.Equal("Portuguese", restaurant.GetProperty("cuisine").GetString());
        Assert.Equal("Lisbon", restaurant.GetProperty("city").GetString());
        Assert.Equal("https://timeout.example/market", restaurant.GetProperty("url").GetString());
        Assert.Equal("Go hungry", restaurant.GetProperty("notes").GetString());
        Assert.Equal(2, restaurant.GetProperty("priceLevel").GetInt32());
        Assert.Equal(trip, restaurant.GetProperty("tripId").GetGuid());
        Assert.Equal("Wishlist", restaurant.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, restaurant.GetProperty("visitedOn").ValueKind);
        Assert.Equal(JsonValueKind.Null, restaurant.GetProperty("rating").ValueKind);
        Assert.Equal(0, restaurant.GetProperty("favoriteCount").GetInt32());
        Assert.False(restaurant.GetProperty("favoritedByMe").GetBoolean());
        Assert.Equal(world.Member.Id, restaurant.GetProperty("createdBy").GetProperty("userId").GetGuid());
        Assert.Equal(world.SpaceId, restaurant.GetProperty("spaceId").GetGuid());
        Assert.True(restaurant.GetProperty("canManage").GetBoolean());
        Assert.True(await AuditContains("restaurant.created", world.SpaceId));
    }

    [Fact]
    public async Task Invalid_restaurants_are_rejected_with_field_errors()
    {
        var world = await GroupSpace();
        var client = world.Member.Client;
        async Task Bad(object body, string field) =>
            await AssertProblem(await client.PostAsJsonAsync(RestaurantUrl(world.SpaceId), body), HttpStatusCode.BadRequest, "validation_failed", field);

        await Bad(new { name = "" }, "name");
        await Bad(new { name = new string('x', 101) }, "name");
        await Bad(new { name = "ok", cuisine = new string('x', 41) }, "cuisine");
        await Bad(new { name = "ok", city = new string('x', 61) }, "city");
        await Bad(new { name = "ok", notes = new string('x', 501) }, "notes");
        await Bad(new { name = "ok", url = "http://insecure.example/" }, "url");
        await Bad(new { name = "ok", priceLevel = 0 }, "priceLevel");
        await Bad(new { name = "ok", priceLevel = 5 }, "priceLevel");
        await Bad(new { name = "ok", tripId = Guid.NewGuid() }, "tripId");
        await Bad(new { name = "ok", status = "Visited" }, "status");
        Assert.Empty(await Names(world.Member, RestaurantUrl(world.SpaceId)));
    }

    [Fact]
    public async Task Listing_filters_by_status_city_favorites_and_search_and_pages()
    {
        var world = await GroupSpace();
        var pizza = await AddRestaurant(world.Member, world.SpaceId, "Pizza Roma", new { Cuisine = "Italian", City = "Gent" });
        var sushi = await AddRestaurant(world.Other, world.SpaceId, "Sushi Bar", new { Cuisine = "Japanese", City = "Antwerp", Notes = "50% off on monday" });
        var underscore = await AddRestaurant(world.Member, world.SpaceId, "a_b grill", new { City = "gent" });
        await AddRestaurant(world.Member, world.SpaceId, "axb grill");
        await world.Member.Client.PutAsJsonAsync(RestaurantUrl(world.SpaceId, $"/{IdOf(sushi)}/visited"), new { rating = 5 });
        await world.Member.Client.PutAsync(RestaurantUrl(world.SpaceId, $"/{IdOf(pizza)}/favorite"), null);

        Assert.Equal(["axb grill", "a_b grill", "Sushi Bar", "Pizza Roma"], await Names(world.Admin, RestaurantUrl(world.SpaceId)));
        Assert.Equal(["Sushi Bar"], await Names(world.Admin, RestaurantUrl(world.SpaceId, "?status=Visited")));
        Assert.Equal(3, (await Names(world.Admin, RestaurantUrl(world.SpaceId, "?status=wishlist"))).Count);
        Assert.Equal(["a_b grill", "Pizza Roma"], await Names(world.Admin, RestaurantUrl(world.SpaceId, "?city=GENT")));
        Assert.Equal(["Pizza Roma"], await Names(world.Member, RestaurantUrl(world.SpaceId, "?favorites=true")));
        Assert.Empty(await Names(world.Other, RestaurantUrl(world.SpaceId, "?favorites=true")));
        Assert.Equal(["Pizza Roma"], await Names(world.Admin, RestaurantUrl(world.SpaceId, "?search=italian")));
        Assert.Equal(["Sushi Bar"], await Names(world.Admin, RestaurantUrl(world.SpaceId, "?search=" + Uri.EscapeDataString("50%"))));
        Assert.Equal(["a_b grill"], await Names(world.Admin, RestaurantUrl(world.SpaceId, "?search=" + Uri.EscapeDataString("a_b"))));
        Assert.Equal(["axb grill", "a_b grill"], await Names(world.Admin, RestaurantUrl(world.SpaceId, "?search=grill")));
        Assert.Empty(await Names(world.Admin, RestaurantUrl(world.SpaceId, "?search=" + Uri.EscapeDataString("%%"))));
        await AssertProblem(await world.Admin.Client.GetAsync(RestaurantUrl(world.SpaceId, "?search=a")), HttpStatusCode.BadRequest, "validation_failed", "search");
        await AssertProblem(await world.Admin.Client.GetAsync(RestaurantUrl(world.SpaceId, "?search=%20a%20")), HttpStatusCode.BadRequest, "validation_failed", "search");
        await AssertProblem(await world.Admin.Client.GetAsync(RestaurantUrl(world.SpaceId, "?status=Eaten")), HttpStatusCode.BadRequest, "validation_failed", "status");
        Assert.Equal(IdOf(underscore), IdOf((await GetOk(world.Admin, RestaurantUrl(world.SpaceId, "?limit=2"))).GetProperty("items")[1]));

        var first = await GetOk(world.Admin, RestaurantUrl(world.SpaceId, "?limit=3"));
        var rest = await GetOk(world.Admin, RestaurantUrl(world.SpaceId, $"?limit=3&cursor={Uri.EscapeDataString(first.GetProperty("nextCursor").GetString()!)}"));
        Assert.Equal(3, first.GetProperty("items").GetArrayLength());
        Assert.Equal(["Pizza Roma"], rest.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("name").GetString()!).ToArray());
        Assert.Equal(JsonValueKind.Null, rest.GetProperty("nextCursor").ValueKind);
    }

    [Fact]
    public async Task Creators_and_admins_edit_and_delete_while_every_member_marks_visited_and_favorites()
    {
        var world = await GroupSpace();
        var id = IdOf(await AddRestaurant(world.Member, world.SpaceId));
        var url = RestaurantUrl(world.SpaceId, $"/{id}");

        await AssertProblem(await world.Other.Client.PutAsJsonAsync(url, new { name = "Hijack" }), HttpStatusCode.Forbidden, "forbidden");
        await AssertProblem(await world.Other.Client.DeleteAsync(url), HttpStatusCode.Forbidden, "forbidden");
        var edited = await world.Admin.Client.PutAsJsonAsync(url, new { name = "Renamed", city = "Brussels", priceLevel = 3 });
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        Assert.Equal("Brussels", (await Body(edited)).GetProperty("city").GetString());
        Assert.False((await GetOk(world.Other, url)).GetProperty("canManage").GetBoolean());

        Assert.Equal(HttpStatusCode.OK, (await world.Other.Client.PutAsJsonAsync(url + "/visited", new { rating = 4 })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await world.Other.Client.PutAsync(url + "/favorite", null)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await world.Member.Client.DeleteAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await world.Member.Client.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await world.Member.Client.PutAsync(url + "/favorite", null)).StatusCode);
        Assert.True(await AuditContains("restaurant.deleted", world.SpaceId));
        Assert.True(await AuditContains("restaurant.updated", world.SpaceId));
    }

    [Fact]
    public async Task Marking_visited_records_the_date_and_rating_and_a_restaurant_can_go_back_to_the_wishlist()
    {
        var world = await GroupSpace();
        var id = IdOf(await AddRestaurant(world.Member, world.SpaceId));
        var url = RestaurantUrl(world.SpaceId, $"/{id}");

        var visited = await world.Other.Client.PutAsJsonAsync(url + "/visited", new { visitedOn = DaysFromToday(-3), rating = 4 });
        Assert.Equal(HttpStatusCode.OK, visited.StatusCode);
        var view = await Body(visited);
        Assert.Equal("Visited", view.GetProperty("status").GetString());
        Assert.Equal(DaysFromToday(-3), view.GetProperty("visitedOn").GetString());
        Assert.Equal(4, view.GetProperty("rating").GetInt32());

        var today = await world.Other.Client.PutAsync(url + "/visited", null);
        Assert.Equal(DaysFromToday(0), (await Body(today)).GetProperty("visitedOn").GetString());
        Assert.Equal(JsonValueKind.Null, (await GetOk(world.Other, url)).GetProperty("rating").ValueKind);

        await AssertProblem(await world.Other.Client.PutAsJsonAsync(url + "/visited", new { rating = 0 }), HttpStatusCode.BadRequest, "validation_failed", "rating");
        await AssertProblem(await world.Other.Client.PutAsJsonAsync(url + "/visited", new { rating = 6 }), HttpStatusCode.BadRequest, "validation_failed", "rating");
        await AssertProblem(await world.Other.Client.PutAsJsonAsync(url + "/visited", new { visitedOn = DaysFromToday(30) }), HttpStatusCode.BadRequest, "validation_failed", "visitedOn");
        await AssertProblem(await world.Other.Client.PutAsJsonAsync(url + "/visited", new { visitedOn = "1999-01-01" }), HttpStatusCode.BadRequest, "validation_failed", "visitedOn");
        await AssertProblem(await world.Other.Client.PutAsJsonAsync(url + "/visited", new { visitedOn = "2026-02-30" }), HttpStatusCode.BadRequest, "validation_failed", "visitedOn");

        var back = await world.Member.Client.PutAsJsonAsync(url, new { name = "Bistro Zuid", status = "Wishlist" });
        var reset = await Body(back);
        Assert.Equal("Wishlist", reset.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, reset.GetProperty("visitedOn").ValueKind);
        Assert.True(await AuditContains("restaurant.visited", world.SpaceId));
    }

    [Fact]
    public async Task Favorites_are_per_member_idempotent_and_counted()
    {
        var world = await GroupSpace();
        var id = IdOf(await AddRestaurant(world.Member, world.SpaceId));
        var url = RestaurantUrl(world.SpaceId, $"/{id}/favorite");

        var first = await Body(await world.Member.Client.PutAsync(url, null));
        Assert.True(first.GetProperty("favoritedByMe").GetBoolean());
        Assert.Equal(1, first.GetProperty("favoriteCount").GetInt32());
        Assert.Equal(1, (await Body(await world.Member.Client.PutAsync(url, null))).GetProperty("favoriteCount").GetInt32());
        var second = await Body(await world.Other.Client.PutAsync(url, null));
        Assert.Equal(2, second.GetProperty("favoriteCount").GetInt32());

        var seenByAdmin = await GetOk(world.Admin, RestaurantUrl(world.SpaceId, $"/{id}"));
        Assert.Equal(2, seenByAdmin.GetProperty("favoriteCount").GetInt32());
        Assert.False(seenByAdmin.GetProperty("favoritedByMe").GetBoolean());

        var removed = await Body(await world.Member.Client.DeleteAsync(url));
        Assert.False(removed.GetProperty("favoritedByMe").GetBoolean());
        Assert.Equal(1, removed.GetProperty("favoriteCount").GetInt32());
        Assert.Equal(1, (await Body(await world.Member.Client.DeleteAsync(url))).GetProperty("favoriteCount").GetInt32());
    }

    [Fact]
    public async Task A_random_pick_comes_from_the_wishlist_only_and_is_204_when_there_is_none()
    {
        var world = await GroupSpace();
        Assert.Equal(HttpStatusCode.NoContent, (await world.Member.Client.GetAsync(RestaurantUrl(world.SpaceId, "/random"))).StatusCode);

        var visited = IdOf(await AddRestaurant(world.Member, world.SpaceId, "Already been"));
        await world.Member.Client.PutAsync(RestaurantUrl(world.SpaceId, $"/{visited}/visited"), null);
        Assert.Equal(HttpStatusCode.NoContent, (await world.Member.Client.GetAsync(RestaurantUrl(world.SpaceId, "/random"))).StatusCode);

        await AddRestaurant(world.Member, world.SpaceId, "Next up");
        for (var attempt = 0; attempt < 5; attempt++)
        {
            Assert.Equal("Next up", (await GetOk(world.Other, RestaurantUrl(world.SpaceId, "/random"))).GetProperty("name").GetString());
        }
    }

    [Fact]
    public async Task A_space_can_hold_at_most_200_restaurants()
    {
        var world = await GroupSpace();
        await WithDb(async db =>
        {
            for (var index = 0; index < RestaurantRules.MaxPerSpace; index++)
            {
                db.Restaurants.Add(new Restaurant
                {
                    Id = Guid.NewGuid(), SpaceId = world.SpaceId, CreatedById = world.Member.Id, Name = $"Seed {index}", CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow,
                });
            }

            return await db.SaveChangesAsync();
        });

        await AssertProblem(await world.Member.Client.PostAsJsonAsync(RestaurantUrl(world.SpaceId), new { name = "One too many" }), HttpStatusCode.Conflict, "limit_reached");
    }

    [Fact]
    public async Task Removing_a_member_or_deleting_an_account_removes_their_favorites_and_the_export_lists_their_restaurants()
    {
        var world = await GroupSpace();
        var id = IdOf(await AddRestaurant(world.Other, world.SpaceId, "Mine"));
        await world.Other.Client.PutAsync(RestaurantUrl(world.SpaceId, $"/{id}/favorite"), null);
        await world.Member.Client.PutAsync(RestaurantUrl(world.SpaceId, $"/{id}/favorite"), null);

        var export = (await GetOk(world.Other, "/api/accounts/me/export")).GetProperty("modules").GetProperty("Trips");
        Assert.Equal(1, export.GetProperty("restaurants").GetArrayLength());
        Assert.Equal(1, export.GetProperty("restaurantFavorites").GetArrayLength());

        await RemoveFromSpace(world.Owner, world.SpaceId, world.Member);
        Assert.Equal(1, (await GetOk(world.Other, RestaurantUrl(world.SpaceId, $"/{id}"))).GetProperty("favoriteCount").GetInt32());

        await DeleteAccount(world.Other);
        var seen = await GetOk(world.Admin, RestaurantUrl(world.SpaceId, $"/{id}"));
        Assert.Equal(0, seen.GetProperty("favoriteCount").GetInt32());
        Assert.True(seen.GetProperty("createdBy").GetProperty("isFormerMember").GetBoolean());
    }
}
