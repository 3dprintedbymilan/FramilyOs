using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Framily.Api.Tests;

public sealed class TripsPackingTests : TripsTestBase
{
    private static List<string> Texts(JsonElement list) => list.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("text").GetString()!).ToList();

    [Fact]
    public async Task A_packing_list_belongs_to_the_trip_and_is_a_normal_checklist_in_the_lists_api()
    {
        var world = await GroupSpace();
        var trip = IdOf(await CreateTrip(world.Member, world.SpaceId, "Beach", extra: new { ParticipantUserIds = new[] { world.Other.Id } }));

        var list = await CreatedBody(world.Other, TripUrl(world.SpaceId, trip, "/packing"), new { title = "  Bags " });
        Assert.Equal("Bags", list.GetProperty("title").GetString());
        Assert.Equal("Packing", list.GetProperty("kind").GetString());
        Assert.Equal(trip, list.GetProperty("tripId").GetGuid());
        var item = await AddItem(world.Member, world.SpaceId, IdOf(list), "Sunscreen");
        Assert.True((await SetDone(world.Other, world.SpaceId, IdOf(list), IdOf(item), true)).IsSuccessStatusCode);

        var viaTrip = await GetOk(world.Admin, TripUrl(world.SpaceId, trip, "/packing"));
        var lists = viaTrip.GetProperty("items").EnumerateArray().ToList();
        Assert.Single(lists);
        Assert.Equal(["Sunscreen"], Texts(lists[0]));
        Assert.True(lists[0].GetProperty("items")[0].GetProperty("done").GetBoolean());
        Assert.Equal(JsonValueKind.Null, viaTrip.GetProperty("nextCursor").ValueKind);

        var viaLists = await GetList(world.Admin, world.SpaceId, IdOf(list));
        Assert.Equal(trip, viaLists.GetProperty("tripId").GetGuid());
        var counts = (await GetTrip(world.Member, world.SpaceId, trip)).GetProperty("counts");
        Assert.Equal(1, counts.GetProperty("packingItems").GetInt32());
        Assert.Equal(1, counts.GetProperty("packedItems").GetInt32());

        var plain = await CreateList(world.Member, world.SpaceId, "Packing", "Not trip related");
        Assert.Equal(JsonValueKind.Null, plain.GetProperty("tripId").ValueKind);
        Assert.Single((await GetOk(world.Member, TripUrl(world.SpaceId, trip, "/packing"))).GetProperty("items").EnumerateArray());
        Assert.True(await AuditContains("list.created", world.SpaceId));
    }

    [Fact]
    public async Task Only_participants_and_managers_create_packing_lists_and_titles_are_validated()
    {
        var world = await GroupSpace();
        var trip = IdOf(await CreateTrip(world.Member, world.SpaceId, "Beach"));
        var url = TripUrl(world.SpaceId, trip, "/packing");

        await AssertProblem(await world.Other.Client.PostAsJsonAsync(url, new { title = "Bags" }), HttpStatusCode.Forbidden, "forbidden");
        await AssertProblem(await world.Other.Client.PostAsJsonAsync(url + "/from-template", new { template = "city" }), HttpStatusCode.Forbidden, "forbidden");
        await AssertProblem(await world.Member.Client.PostAsJsonAsync(url, new { title = "" }), HttpStatusCode.BadRequest, "validation_failed", "title");
        await AssertProblem(await world.Member.Client.PostAsJsonAsync(url, new { title = new string('x', 81) }), HttpStatusCode.BadRequest, "validation_failed", "title");
        await AssertProblem(await world.Member.Client.PostAsJsonAsync(TripUrl(world.SpaceId, Guid.NewGuid(), "/packing"), new { title = "x" }), HttpStatusCode.NotFound, "not_found");
        Assert.Equal(HttpStatusCode.Created, (await world.Admin.Client.PostAsJsonAsync(url, new { title = "Admin list" })).StatusCode);
        Assert.Single((await GetOk(world.Other, url)).GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task A_template_fills_a_list_in_the_language_of_the_caller()
    {
        var world = await GroupSpace();
        var trip = IdOf(await CreateTrip(world.Member, world.SpaceId, "Beach"));
        var url = TripUrl(world.SpaceId, trip, "/packing/from-template");

        var english = await CreatedBody(world.Member, url, new { template = "Beach" });
        Assert.Equal("Beach trip", english.GetProperty("title").GetString());
        Assert.Equal("Packing", english.GetProperty("kind").GetString());
        Assert.Contains("Sunscreen", Texts(english));
        Assert.Contains("Passport or ID card", Texts(english));
        Assert.Equal(Texts(english).Count, Texts(english).Distinct().Count());
        Assert.DoesNotContain(english.GetProperty("items").EnumerateArray(), item => item.GetProperty("done").GetBoolean());
        Assert.Equal(Enumerable.Range(0, Texts(english).Count), english.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("position").GetInt32()));

        Assert.Equal(HttpStatusCode.OK, (await world.Member.Client.PutAsJsonAsync("/api/accounts/me", new { displayName = "Dutch", locale = "nl" })).StatusCode);
        var dutch = await CreatedBody(world.Member, url, new { template = "camping", title = "Kampeerlijst" });
        Assert.Equal("Kampeerlijst", dutch.GetProperty("title").GetString());
        Assert.Contains("Slaapzak", Texts(dutch));
        Assert.DoesNotContain("Sleeping bag", Texts(dutch));
        var defaultTitle = await CreatedBody(world.Member, url, new { template = "winter" });
        Assert.Equal("Wintervakantie", defaultTitle.GetProperty("title").GetString());

        foreach (var key in new[] { "city", "festival" })
        {
            Assert.Equal(HttpStatusCode.Created, (await world.Member.Client.PostAsJsonAsync(url, new { template = key })).StatusCode);
        }

        await AssertProblem(await world.Member.Client.PostAsJsonAsync(url, new { template = "space" }), HttpStatusCode.BadRequest, "validation_failed", "template");
        await AssertProblem(await world.Member.Client.PostAsJsonAsync(url, new { }), HttpStatusCode.BadRequest, "validation_failed", "template");
        await AssertProblem(await world.Member.Client.PostAsJsonAsync(url, new { template = "city", title = new string('x', 81) }), HttpStatusCode.BadRequest, "validation_failed", "title");
        Assert.Equal(5, (await GetOk(world.Member, TripUrl(world.SpaceId, trip, "/packing"))).GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task Packing_items_stay_editable_through_the_lists_endpoints()
    {
        var world = await GroupSpace();
        var trip = IdOf(await CreateTrip(world.Member, world.SpaceId, "Beach"));
        var list = IdOf(await CreatedBody(world.Member, TripUrl(world.SpaceId, trip, "/packing/from-template"), new { template = "beach" }));
        var added = IdOf(await AddItem(world.Other, world.SpaceId, list, "Frisbee"));

        var done = await world.Other.Client.PutAsJsonAsync($"{ListUrl(world.SpaceId, list)}/items/{added}/done", new { done = true });
        Assert.Equal(HttpStatusCode.OK, done.StatusCode);

        var packing = (await GetOk(world.Member, TripUrl(world.SpaceId, trip, "/packing"))).GetProperty("items")[0];
        Assert.Contains(packing.GetProperty("items").EnumerateArray(), item => item.GetProperty("text").GetString() == "Frisbee" && item.GetProperty("done").GetBoolean());
    }

    [Fact]
    public async Task Deleting_the_trip_deletes_its_packing_lists()
    {
        var world = await GroupSpace();
        var trip = IdOf(await CreateTrip(world.Member, world.SpaceId, "Beach"));
        var list = IdOf(await CreatedBody(world.Member, TripUrl(world.SpaceId, trip, "/packing"), new { title = "Bags" }));
        var other = IdOf(await CreateList(world.Member, world.SpaceId, "Checklist", "Unrelated"));

        Assert.Equal(HttpStatusCode.NoContent, (await world.Member.Client.DeleteAsync(TripUrl(world.SpaceId, trip))).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await world.Member.Client.GetAsync(ListUrl(world.SpaceId, list))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await world.Member.Client.GetAsync(ListUrl(world.SpaceId, other))).StatusCode);
        await AssertProblem(await world.Member.Client.GetAsync(TripUrl(world.SpaceId, trip, "/packing")), HttpStatusCode.NotFound, "not_found");
    }
}
