using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Tests;

public sealed class TripsTests : TripsTestBase
{
    [Fact]
    public async Task Creating_a_trip_returns_the_documented_shape_with_the_creator_as_only_participant()
    {
        var world = await GroupSpace();
        var trip = await CreateTrip(world.Member, world.SpaceId, "  Lisbon  ", "2030-05-01", "2030-05-05", new { Destination = "Portugal", Description = "Sun", BudgetCents = 100000 });

        Assert.Equal("Lisbon", trip.GetProperty("name").GetString());
        Assert.Equal("Portugal", trip.GetProperty("destination").GetString());
        Assert.Equal("2030-05-01", trip.GetProperty("startDate").GetString());
        Assert.Equal("2030-05-05", trip.GetProperty("endDate").GetString());
        Assert.Equal("Sun", trip.GetProperty("description").GetString());
        Assert.Equal(JsonValueKind.Null, trip.GetProperty("coverMediaItemId").ValueKind);
        Assert.Equal("Planning", trip.GetProperty("status").GetString());
        Assert.Equal(100000, trip.GetProperty("budgetCents").GetInt64());
        Assert.Equal("EUR", trip.GetProperty("currency").GetString());
        Assert.Equal([world.Member.Id], ParticipantIds(trip));
        Assert.Equal(world.Member.Id, trip.GetProperty("createdBy").GetProperty("userId").GetGuid());
        Assert.True(trip.GetProperty("canManage").GetBoolean());
        Assert.True(trip.GetProperty("canEdit").GetBoolean());
        Assert.True(trip.GetProperty("isParticipant").GetBoolean());
        var counts = trip.GetProperty("counts");
        Assert.Equal(0, counts.GetProperty("itineraryItems").GetInt32());
        Assert.Equal(0, counts.GetProperty("bookings").GetInt32());
        Assert.Equal(0, counts.GetProperty("packingItems").GetInt32());
        Assert.Equal(0, counts.GetProperty("packedItems").GetInt32());
        Assert.Equal(0, trip.GetProperty("spentCents").GetInt64());
        Assert.True(await AuditContains("trip.created", world.SpaceId));
    }

    [Fact]
    public async Task Invalid_trips_are_rejected_with_field_errors()
    {
        var world = await GroupSpace();
        var url = Url(world.SpaceId, "/trips");
        var client = world.Member.Client;
        async Task Bad(object body, string field) =>
            await AssertProblem(await client.PostAsJsonAsync(url, body), HttpStatusCode.BadRequest, "validation_failed", field);

        await Bad(new { name = "" }, "name");
        await Bad(new { name = new string('x', 81) }, "name");
        await Bad(new { name = "ok", destination = new string('x', 101) }, "destination");
        await Bad(new { name = "ok", description = new string('x', 1001) }, "description");
        await Bad(new { name = "ok", startDate = "2030-02-30" }, "startDate");
        await Bad(new { name = "ok", startDate = "1999-12-31" }, "startDate");
        await Bad(new { name = "ok", endDate = "2030-05-05" }, "endDate");
        await Bad(new { name = "ok", startDate = "2030-05-05", endDate = "2030-05-04" }, "endDate");
        await Bad(new { name = "ok", startDate = "2030-01-01", endDate = "2030-03-02" }, "endDate");
        await Bad(new { name = "ok", status = "Cancelled" }, "status");
        await Bad(new { name = "ok", status = "Done" }, "status");
        await Bad(new { name = "ok", status = "1" }, "status");
        await Bad(new { name = "ok", budgetCents = -1 }, "budgetCents");
        await Bad(new { name = "ok", currency = "XXX" }, "currency");
        await Bad(new { name = "ok", participantUserIds = new[] { Guid.NewGuid() } }, "participantUserIds");
        await Bad(new { name = "ok", coverMediaItemId = Guid.NewGuid() }, "coverMediaItemId");
        var accepted = await client.PostAsJsonAsync(url, new { name = "ok", startDate = "2030-01-01", endDate = "2030-03-01" });
        Assert.Equal(HttpStatusCode.Created, accepted.StatusCode);
        Assert.Single((await GetOk(world.Member, url)).GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task The_status_follows_the_dates_unless_the_trip_is_cancelled()
    {
        var world = await GroupSpace();
        var ongoing = await CreateTrip(world.Member, world.SpaceId, "Now", DaysFromToday(-1), DaysFromToday(2), new { Status = "Booked" });
        var past = await CreateTrip(world.Member, world.SpaceId, "Past", DaysFromToday(-10), DaysFromToday(-8));
        var single = await CreateTrip(world.Member, world.SpaceId, "Single day", DaysFromToday(0));
        var booked = await CreateTrip(world.Member, world.SpaceId, "Soon", DaysFromToday(30), DaysFromToday(33), new { Status = "Booked" });
        var open = await CreateTrip(world.Member, world.SpaceId, "Someday");

        Assert.Equal("Ongoing", ongoing.GetProperty("status").GetString());
        Assert.Equal("Done", past.GetProperty("status").GetString());
        Assert.Equal("Ongoing", single.GetProperty("status").GetString());
        Assert.Equal("Booked", booked.GetProperty("status").GetString());
        Assert.Equal("Planning", open.GetProperty("status").GetString());

        var cancelled = await world.Member.Client.PostAsync(TripUrl(world.SpaceId, IdOf(ongoing), "/cancel"), null);
        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        Assert.Equal("Cancelled", (await Body(cancelled)).GetProperty("status").GetString());
        Assert.Equal("Cancelled", (await GetTrip(world.Member, world.SpaceId, IdOf(ongoing))).GetProperty("status").GetString());
        Assert.True(await AuditContains("trip.cancelled", world.SpaceId));
    }

    [Fact]
    public async Task Listing_filters_by_status_and_when_and_pages_with_a_keyset_cursor()
    {
        var world = await GroupSpace();
        var soon = await CreateTrip(world.Member, world.SpaceId, "Soon", DaysFromToday(10), DaysFromToday(12));
        var later = await CreateTrip(world.Member, world.SpaceId, "Later", DaysFromToday(40), DaysFromToday(42), new { Status = "Booked" });
        var past = await CreateTrip(world.Member, world.SpaceId, "Past", DaysFromToday(-30), DaysFromToday(-28));
        var cancelled = await CreateTrip(world.Member, world.SpaceId, "Cancelled", DaysFromToday(20));
        await world.Member.Client.PostAsync(TripUrl(world.SpaceId, IdOf(cancelled), "/cancel"), null);

        var upcoming = (await GetOk(world.Other, Url(world.SpaceId, "/trips?when=upcoming"))).GetProperty("items").EnumerateArray().Select(IdOf).ToList();
        Assert.Equal([IdOf(soon), IdOf(later)], upcoming);
        var pastList = (await GetOk(world.Other, Url(world.SpaceId, "/trips?when=past"))).GetProperty("items").EnumerateArray().Select(IdOf).ToList();
        Assert.Equal([IdOf(cancelled), IdOf(past)], pastList);
        var booked = (await GetOk(world.Other, Url(world.SpaceId, "/trips?status=Booked"))).GetProperty("items").EnumerateArray().Select(IdOf).ToList();
        Assert.Equal([IdOf(later)], booked);
        var either = (await GetOk(world.Other, Url(world.SpaceId, "/trips?status=Done,Cancelled"))).GetProperty("items").GetArrayLength();
        Assert.Equal(2, either);
        var newest = (await GetOk(world.Other, Url(world.SpaceId, "/trips"))).GetProperty("items").EnumerateArray().Select(IdOf).ToList();
        Assert.Equal([IdOf(later), IdOf(soon), IdOf(past)], newest.Where(id => id != IdOf(cancelled)).ToList());

        var first = await GetOk(world.Other, Url(world.SpaceId, "/trips?when=upcoming&limit=1"));
        Assert.Equal(IdOf(soon), IdOf(first.GetProperty("items")[0]));
        var cursor = first.GetProperty("nextCursor").GetString();
        var second = await GetOk(world.Other, Url(world.SpaceId, $"/trips?when=upcoming&limit=1&cursor={Uri.EscapeDataString(cursor!)}"));
        Assert.Equal(IdOf(later), IdOf(second.GetProperty("items")[0]));
        Assert.Equal(JsonValueKind.Null, second.GetProperty("nextCursor").ValueKind);

        await AssertProblem(await world.Other.Client.GetAsync(Url(world.SpaceId, "/trips?when=sometime")), HttpStatusCode.BadRequest, "validation_failed", "when");
        await AssertProblem(await world.Other.Client.GetAsync(Url(world.SpaceId, "/trips?status=Nope")), HttpStatusCode.BadRequest, "validation_failed", "status");
    }

    [Fact]
    public async Task Participants_and_managers_may_edit_but_other_members_may_not_and_only_managers_delete()
    {
        var world = await GroupSpace();
        var trip = await CreateTrip(world.Member, world.SpaceId, "Camp", extra: new { ParticipantUserIds = new[] { world.Other.Id } });
        var id = IdOf(trip);
        Assert.Equal(2, ParticipantIds(trip).Count);
        var edit = new { name = "Camp 2", destination = "Ardennes" };

        var byParticipant = await world.Other.Client.PutAsJsonAsync(TripUrl(world.SpaceId, id), edit);
        Assert.Equal(HttpStatusCode.OK, byParticipant.StatusCode);
        Assert.Equal("Camp 2", (await Body(byParticipant)).GetProperty("name").GetString());
        var byOutsider = await world.Admin.Client.PutAsJsonAsync(TripUrl(world.SpaceId, id), new { name = "Admin edit" });
        Assert.Equal(HttpStatusCode.OK, byOutsider.StatusCode);

        var stranger = await NewUser();
        await JoinSpace(world.Owner, world.SpaceId, stranger);
        await AssertProblem(await stranger.Client.PutAsJsonAsync(TripUrl(world.SpaceId, id), edit), HttpStatusCode.Forbidden, "forbidden");
        await AssertProblem(await world.Other.Client.DeleteAsync(TripUrl(world.SpaceId, id)), HttpStatusCode.Forbidden, "forbidden");
        await AssertProblem(await world.Other.Client.PostAsync(TripUrl(world.SpaceId, id, "/cancel"), null), HttpStatusCode.Forbidden, "forbidden");
        var view = await GetTrip(stranger, world.SpaceId, id);
        Assert.False(view.GetProperty("canEdit").GetBoolean());
        Assert.False(view.GetProperty("canManage").GetBoolean());

        Assert.Equal(HttpStatusCode.NoContent, (await world.Member.Client.DeleteAsync(TripUrl(world.SpaceId, id))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await world.Member.Client.GetAsync(TripUrl(world.SpaceId, id))).StatusCode);
        Assert.True(await AuditContains("trip.deleted", world.SpaceId));

        var adminTrip = await CreateTrip(world.Member, world.SpaceId, "Other");
        Assert.Equal(HttpStatusCode.NoContent, (await world.Admin.Client.DeleteAsync(TripUrl(world.SpaceId, IdOf(adminTrip)))).StatusCode);
    }

    [Fact]
    public async Task Members_join_and_leave_themselves_and_only_managers_change_other_people()
    {
        var world = await GroupSpace();
        var trip = await CreateTrip(world.Member, world.SpaceId, "Weekend");
        var id = IdOf(trip);

        var joined = await Join(world.Other, world.SpaceId, id, world.Other.Id);
        Assert.Equal(HttpStatusCode.OK, joined.StatusCode);
        Assert.Equal(2, ParticipantIds(await Body(joined)).Count);
        Assert.Equal(HttpStatusCode.OK, (await Join(world.Other, world.SpaceId, id, world.Other.Id)).StatusCode);
        Assert.Equal(2, ParticipantIds(await GetTrip(world.Other, world.SpaceId, id)).Count);

        await AssertProblem(await Join(world.Other, world.SpaceId, id, world.Admin.Id), HttpStatusCode.Forbidden, "forbidden");
        await AssertProblem(await Leave(world.Other, world.SpaceId, id, world.Member.Id), HttpStatusCode.Forbidden, "forbidden");
        Assert.Equal(HttpStatusCode.OK, (await Join(world.Member, world.SpaceId, id, world.Admin.Id)).StatusCode);
        Assert.Equal(3, ParticipantIds(await GetTrip(world.Member, world.SpaceId, id)).Count);

        var outsider = await NewUser();
        await AssertProblem(await Join(world.Member, world.SpaceId, id, outsider.Id), HttpStatusCode.NotFound, "not_found");

        Assert.Equal(HttpStatusCode.OK, (await Leave(world.Other, world.SpaceId, id, world.Other.Id)).StatusCode);
        Assert.DoesNotContain(world.Other.Id, ParticipantIds(await GetTrip(world.Member, world.SpaceId, id)));
        Assert.Equal(HttpStatusCode.OK, (await Leave(world.Member, world.SpaceId, id, world.Admin.Id)).StatusCode);
    }

    [Fact]
    public async Task Adding_a_participant_and_changing_dates_or_destination_notify_the_other_participants()
    {
        var world = await GroupSpace();
        var trip = await CreateTrip(world.Member, world.SpaceId, "Weekend", "2030-05-01", "2030-05-03", new { Destination = "Gent", ParticipantUserIds = new[] { world.Other.Id } });
        var id = IdOf(trip);

        var invited = await TripRows(world.Other.Id, world.SpaceId, "trip.invited");
        Assert.Single(invited);
        using (var payload = JsonDocument.Parse(invited[0].PayloadJson))
        {
            Assert.Equal(id, payload.RootElement.GetProperty("tripId").GetGuid());
            Assert.Equal("Weekend", payload.RootElement.GetProperty("tripName").GetString());
        }

        Assert.Empty(await TripRows(world.Member.Id, world.SpaceId, "trip.invited"));
        await Join(world.Owner, world.SpaceId, id, world.Admin.Id);
        Assert.Single(await TripRows(world.Admin.Id, world.SpaceId, "trip.invited"));
        await Join(world.Admin, world.SpaceId, id, world.Admin.Id);
        Assert.Single(await TripRows(world.Admin.Id, world.SpaceId, "trip.invited"));

        await world.Member.Client.PutAsJsonAsync(TripUrl(world.SpaceId, id), new { name = "Weekend", destination = "Gent", startDate = "2030-05-02", endDate = "2030-05-04" });
        var updated = await TripRows(world.Other.Id, world.SpaceId, "trip.updated");
        Assert.Single(updated);
        Assert.Contains("\"dates\"", updated[0].PayloadJson);
        Assert.Empty(await TripRows(world.Member.Id, world.SpaceId, "trip.updated"));

        await world.Member.Client.PutAsJsonAsync(TripUrl(world.SpaceId, id), new { name = "Renamed", destination = "Gent", startDate = "2030-05-02", endDate = "2030-05-04" });
        Assert.Single(await TripRows(world.Other.Id, world.SpaceId, "trip.updated"));
    }

    [Fact]
    public async Task A_space_can_hold_at_most_100_trips()
    {
        var world = await GroupSpace();
        await SeedTrips(world.SpaceId, world.Member.Id, 100);

        await AssertProblem(await world.Member.Client.PostAsJsonAsync(Url(world.SpaceId, "/trips"), new { name = "One too many" }), HttpStatusCode.Conflict, "limit_reached");
        Assert.Equal(50, (await GetOk(world.Member, Url(world.SpaceId, "/trips?limit=500"))).GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task Trips_are_scoped_to_their_space_and_to_the_trips_module()
    {
        var world = await GroupSpace();
        var trip = await CreateTrip(world.Member, world.SpaceId, "Private");
        var outsider = await NewUser();
        var otherSpace = await CreateSpace(outsider, name: "Elsewhere");

        Assert.Equal(HttpStatusCode.NotFound, (await outsider.Client.GetAsync(TripUrl(world.SpaceId, IdOf(trip)))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.Client.GetAsync(TripUrl(otherSpace, IdOf(trip)))).StatusCode);

        await SetModule(world.Owner, world.SpaceId, "trips", false);
        await AssertProblem(await world.Member.Client.GetAsync(TripUrl(world.SpaceId, IdOf(trip))), HttpStatusCode.NotFound, "module_disabled");
    }

    [Fact]
    public async Task Removing_a_member_removes_them_from_the_participants_and_their_trips_show_a_former_member()
    {
        var world = await GroupSpace();
        var trip = await CreateTrip(world.Other, world.SpaceId, "Joint", extra: new { ParticipantUserIds = new[] { world.Member.Id } });
        var id = IdOf(trip);

        await RemoveFromSpace(world.Owner, world.SpaceId, world.Other);

        var view = await GetTrip(world.Member, world.SpaceId, id);
        Assert.Equal([world.Member.Id], ParticipantIds(view));
        Assert.True(view.GetProperty("createdBy").GetProperty("isFormerMember").GetBoolean());
    }

    [Fact]
    public async Task Deleting_an_account_deletes_trips_nobody_else_joined_and_anonymises_shared_trips_and_the_export_has_them()
    {
        var world = await GroupSpace();
        var alone = await CreateTrip(world.Other, world.SpaceId, "Solo");
        var shared = await CreateTrip(world.Other, world.SpaceId, "Shared", extra: new { ParticipantUserIds = new[] { world.Member.Id } });
        await AddBooking(world.Other, world.SpaceId, IdOf(shared));
        await AddStop(world.Other, world.SpaceId, IdOf(shared), "2030-01-01", "Dinner");

        var export = (await GetOk(world.Other, "/api/accounts/me/export")).GetProperty("modules").GetProperty("Trips");
        Assert.Equal(2, export.GetProperty("trips").GetArrayLength());
        Assert.Equal(1, export.GetProperty("itineraryItems").GetArrayLength());
        Assert.Equal(SecretCode, export.GetProperty("bookings")[0].GetProperty("confirmationCode").GetString());

        await DeleteAccount(world.Other);

        Assert.Equal(HttpStatusCode.NotFound, (await world.Member.Client.GetAsync(TripUrl(world.SpaceId, IdOf(alone)))).StatusCode);
        var view = await GetTrip(world.Member, world.SpaceId, IdOf(shared));
        Assert.Equal([world.Member.Id], ParticipantIds(view));
        Assert.True(view.GetProperty("createdBy").GetProperty("isFormerMember").GetBoolean());
        Assert.Equal("Former member", view.GetProperty("createdBy").GetProperty("displayName").GetString());
        Assert.Equal(1, view.GetProperty("counts").GetProperty("bookings").GetInt32());
    }
}
