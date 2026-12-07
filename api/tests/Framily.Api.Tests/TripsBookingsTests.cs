using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Tests;

public sealed class TripsBookingsTests : TripsTestBase
{
    private static string? Code(JsonElement booking) =>
        booking.GetProperty("confirmationCode").ValueKind == JsonValueKind.Null ? null : booking.GetProperty("confirmationCode").GetString();

    private async Task<(GroupWorld World, Guid TripId, Guid BookingId)> TripWithBooking()
    {
        var world = await GroupSpace();
        var trip = IdOf(await CreateTrip(world.Member, world.SpaceId, "Portugal", extra: new { ParticipantUserIds = new[] { world.Other.Id } }));
        var booking = IdOf(await AddBooking(world.Member, world.SpaceId, trip));
        return (world, trip, booking);
    }

    [Fact]
    public async Task Adding_a_booking_returns_the_documented_shape()
    {
        var world = await GroupSpace();
        var trip = IdOf(await CreateTrip(world.Member, world.SpaceId, "Portugal"));
        var starts = DateTimeOffset.UtcNow.AddDays(20);
        var booking = await AddBooking(world.Member, world.SpaceId, trip, new
        {
            kind = "flight", title = "  TAP 123 ", provider = "TAP", confirmationCode = " ABC123 ", startsAt = starts, endsAt = starts.AddHours(3),
            location = "BRU", url = "https://tap.example/booking", costCents = 25000, paidByUserId = world.Member.Id, notes = "Window seat", status = "Booked",
        });

        Assert.Equal("Flight", booking.GetProperty("kind").GetString());
        Assert.Equal("TAP 123", booking.GetProperty("title").GetString());
        Assert.Equal("TAP", booking.GetProperty("provider").GetString());
        Assert.Equal("ABC123", Code(booking));
        Assert.Equal(starts.ToUnixTimeSeconds(), booking.GetProperty("startsAt").GetDateTimeOffset().ToUnixTimeSeconds());
        Assert.Equal("BRU", booking.GetProperty("location").GetString());
        Assert.Equal(25000, booking.GetProperty("costCents").GetInt64());
        Assert.Equal("EUR", booking.GetProperty("currency").GetString());
        Assert.Equal(world.Member.Id, booking.GetProperty("paidBy").GetProperty("userId").GetGuid());
        Assert.Equal(JsonValueKind.Null, booking.GetProperty("sharedExpenseId").ValueKind);
        Assert.Equal("Booked", booking.GetProperty("status").GetString());
        Assert.Equal(world.Member.Id, booking.GetProperty("createdBy").GetProperty("userId").GetGuid());
        var detail = await GetTrip(world.Member, world.SpaceId, trip);
        Assert.Equal(1, detail.GetProperty("counts").GetProperty("bookings").GetInt32());
        Assert.Equal(25000, detail.GetProperty("spentCents").GetInt64());
        Assert.True(await AuditContains("booking.created", world.SpaceId));
    }

    [Fact]
    public async Task Invalid_bookings_are_rejected_with_field_errors()
    {
        var world = await GroupSpace();
        var trip = IdOf(await CreateTrip(world.Member, world.SpaceId, "Portugal"));
        var url = TripUrl(world.SpaceId, trip, "/bookings");
        var when = DateTimeOffset.UtcNow.AddDays(10);
        async Task Bad(object body, string field) =>
            await AssertProblem(await world.Member.Client.PostAsJsonAsync(url, body), HttpStatusCode.BadRequest, "validation_failed", field);

        await Bad(new { title = "x" }, "kind");
        await Bad(new { kind = "Boat", title = "x" }, "kind");
        await Bad(new { kind = "Car", title = "" }, "title");
        await Bad(new { kind = "Car", title = "x", provider = new string('x', 101) }, "provider");
        await Bad(new { kind = "Car", title = "x", confirmationCode = new string('x', 41) }, "confirmationCode");
        await Bad(new { kind = "Car", title = "x", url = "ftp://x.example/" }, "url");
        await Bad(new { kind = "Car", title = "x", startsAt = "1999-01-01T00:00:00Z" }, "startsAt");
        await Bad(new { kind = "Car", title = "x", endsAt = when }, "endsAt");
        await Bad(new { kind = "Car", title = "x", startsAt = when, endsAt = when.AddHours(-1) }, "endsAt");
        await Bad(new { kind = "Car", title = "x", costCents = -5 }, "costCents");
        await Bad(new { kind = "Car", title = "x", costCents = 5, currency = "USD" }, "currency");
        await Bad(new { kind = "Car", title = "x", paidByUserId = Guid.NewGuid() }, "paidByUserId");
        await Bad(new { kind = "Car", title = "x", status = "Maybe" }, "status");
        Assert.Empty((await GetOk(world.Member, url)).GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task Confirmation_codes_are_visible_to_participants_only_in_every_response()
    {
        var (world, trip, bookingId) = await TripWithBooking();
        var url = TripUrl(world.SpaceId, trip, "/bookings");

        foreach (var participant in new[] { world.Member, world.Other })
        {
            Assert.Equal(SecretCode, Code(await GetOk(participant, $"{url}/{bookingId}")));
            Assert.Equal(SecretCode, Code((await GetOk(participant, url)).GetProperty("items")[0]));
        }

        foreach (var outsider in new[] { world.Admin, world.Owner })
        {
            Assert.Equal(JsonValueKind.Null, (await GetOk(outsider, $"{url}/{bookingId}")).GetProperty("confirmationCode").ValueKind);
            var text = await RawGet(outsider, url);
            Assert.DoesNotContain(SecretCode, text);
            Assert.DoesNotContain(SecretCode, await RawGet(outsider, $"{url}/{bookingId}"));
            Assert.DoesNotContain(SecretCode, await RawGet(outsider, TripUrl(world.SpaceId, trip)));
            Assert.DoesNotContain(SecretCode, await RawGet(outsider, TripUrl(world.SpaceId, trip, "/budget")));
        }

        await Join(world.Owner, world.SpaceId, trip, world.Admin.Id);
        Assert.Equal(SecretCode, Code(await GetOk(world.Admin, $"{url}/{bookingId}")));
        await Leave(world.Admin, world.SpaceId, trip, world.Admin.Id);
        Assert.Null(Code(await GetOk(world.Admin, $"{url}/{bookingId}")));
    }

    [Fact]
    public async Task A_manager_who_is_not_a_participant_never_sees_nor_clears_the_code_when_editing()
    {
        var (world, trip, bookingId) = await TripWithBooking();
        var url = $"{TripUrl(world.SpaceId, trip, "/bookings")}/{bookingId}";

        var edited = await world.Admin.Client.PutAsJsonAsync(url, new { kind = "Hotel", title = "Renamed", confirmationCode = "HIJACKED", costCents = 30000 });
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        var view = await Body(edited);
        Assert.Equal("Renamed", view.GetProperty("title").GetString());
        Assert.Equal(JsonValueKind.Null, view.GetProperty("confirmationCode").ValueKind);
        Assert.Equal(SecretCode, Code(await GetOk(world.Member, url)));

        var created = await CreatedBody(world.Admin, TripUrl(world.SpaceId, trip, "/bookings"), new { kind = "Car", title = "Rental", confirmationCode = "ADMIN-CODE" });
        Assert.Equal(JsonValueKind.Null, created.GetProperty("confirmationCode").ValueKind);
        Assert.Null(Code(await GetOk(world.Member, $"{TripUrl(world.SpaceId, trip, "/bookings")}/{IdOf(created)}")));

        var byParticipant = await world.Other.Client.PutAsJsonAsync(url, new { kind = "Hotel", title = "Renamed", confirmationCode = "NEW-CODE" });
        Assert.Equal("NEW-CODE", Code(await Body(byParticipant)));
    }

    [Fact]
    public async Task Confirmation_codes_never_reach_the_audit_log()
    {
        var (world, trip, bookingId) = await TripWithBooking();
        await world.Member.Client.PutAsJsonAsync($"{TripUrl(world.SpaceId, trip, "/bookings")}/{bookingId}", new { kind = "Hotel", title = "Hotel", confirmationCode = "SECOND-SECRET" });
        await world.Member.Client.DeleteAsync($"{TripUrl(world.SpaceId, trip, "/bookings")}/{bookingId}");

        var stored = await WithDb(db => db.AuditEntries.AsNoTracking().Where(entry => entry.SpaceId == world.SpaceId).Select(entry => entry.DetailsJson).ToListAsync());
        var everything = stored.Select(text => text ?? "").ToList();
        Assert.Contains(everything, text => text.Contains("Hotel", StringComparison.Ordinal));
        Assert.DoesNotContain(everything, text => text.Contains(SecretCode, StringComparison.Ordinal) || text.Contains("SECOND-SECRET", StringComparison.Ordinal));
        Assert.True(await AuditContains("booking.updated", world.SpaceId));
        Assert.True(await AuditContains("booking.deleted", world.SpaceId));
    }

    [Fact]
    public async Task Only_participants_and_managers_change_bookings_while_every_member_reads_them()
    {
        var (world, trip, bookingId) = await TripWithBooking();
        var outsider = await NewUser();
        await JoinSpace(world.Owner, world.SpaceId, outsider);
        var url = TripUrl(world.SpaceId, trip, "/bookings");
        var body = new { kind = "Car", title = "Rental" };

        await AssertProblem(await outsider.Client.PostAsJsonAsync(url, body), HttpStatusCode.Forbidden, "forbidden");
        await AssertProblem(await outsider.Client.PutAsJsonAsync($"{url}/{bookingId}", body), HttpStatusCode.Forbidden, "forbidden");
        await AssertProblem(await outsider.Client.DeleteAsync($"{url}/{bookingId}"), HttpStatusCode.Forbidden, "forbidden");
        await AssertProblem(await outsider.Client.PostAsync($"{url}/{bookingId}/share-expense", null), HttpStatusCode.Forbidden, "forbidden");
        Assert.Single((await GetOk(outsider, url)).GetProperty("items").EnumerateArray());
        Assert.Equal(HttpStatusCode.NoContent, (await world.Other.Client.DeleteAsync($"{url}/{bookingId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await world.Other.Client.GetAsync($"{url}/{bookingId}")).StatusCode);
    }

    [Fact]
    public async Task The_budget_sums_the_costs_of_bookings_that_are_not_cancelled()
    {
        var world = await GroupSpace();
        var trip = IdOf(await CreateTrip(world.Member, world.SpaceId, "Portugal", extra: new { BudgetCents = 100000 }));
        await AddBooking(world.Member, world.SpaceId, trip, new { kind = "Flight", title = "Out", costCents = 30000, paidByUserId = world.Member.Id });
        await AddBooking(world.Member, world.SpaceId, trip, new { kind = "Hotel", title = "Hotel", costCents = 45000, paidByUserId = world.Member.Id });
        await AddBooking(world.Member, world.SpaceId, trip, new { kind = "Hotel", title = "Hostel", costCents = 5000, paidByUserId = world.Admin.Id });
        await AddBooking(world.Member, world.SpaceId, trip, new { kind = "Car", title = "Cancelled car", costCents = 99999, status = "Cancelled", paidByUserId = world.Admin.Id });
        await AddBooking(world.Member, world.SpaceId, trip, new { kind = "Activity", title = "Free walk" });
        await AddBooking(world.Member, world.SpaceId, trip, new { kind = "Train", title = "Idea", costCents = 1000, status = "Idea" });

        var budget = await GetOk(world.Other, TripUrl(world.SpaceId, trip, "/budget"));

        Assert.Equal(100000, budget.GetProperty("budgetCents").GetInt64());
        Assert.Equal(81000, budget.GetProperty("spentCents").GetInt64());
        Assert.Equal(19000, budget.GetProperty("remainingCents").GetInt64());
        Assert.Equal("EUR", budget.GetProperty("currency").GetString());
        var byKind = budget.GetProperty("byKind").EnumerateArray().ToDictionary(row => row.GetProperty("kind").GetString()!, row => row.GetProperty("cents").GetInt64());
        Assert.Equal(new Dictionary<string, long> { ["Hotel"] = 50000, ["Flight"] = 30000, ["Train"] = 1000 }, byKind);
        Assert.Equal(["Hotel", "Flight", "Train"], budget.GetProperty("byKind").EnumerateArray().Select(row => row.GetProperty("kind").GetString()!).ToArray());
        var byPerson = budget.GetProperty("byPerson").EnumerateArray().ToList();
        Assert.Equal(2, byPerson.Count);
        Assert.Equal(world.Member.Id, byPerson[0].GetProperty("user").GetProperty("userId").GetGuid());
        Assert.Equal(75000, byPerson[0].GetProperty("paidCents").GetInt64());
        Assert.Equal(5000, byPerson[1].GetProperty("paidCents").GetInt64());
        Assert.Equal(81000, (await GetTrip(world.Member, world.SpaceId, trip)).GetProperty("spentCents").GetInt64());

        var open = IdOf(await CreateTrip(world.Member, world.SpaceId, "No budget"));
        var empty = await GetOk(world.Member, TripUrl(world.SpaceId, open, "/budget"));
        Assert.Equal(JsonValueKind.Null, empty.GetProperty("budgetCents").ValueKind);
        Assert.Equal(JsonValueKind.Null, empty.GetProperty("remainingCents").ValueKind);
        Assert.Equal(0, empty.GetProperty("spentCents").GetInt64());
        Assert.Empty(empty.GetProperty("byKind").EnumerateArray());
    }

    [Fact]
    public async Task The_currency_of_a_trip_cannot_change_once_bookings_have_a_cost()
    {
        var world = await GroupSpace();
        var trip = IdOf(await CreateTrip(world.Member, world.SpaceId, "Portugal"));
        var change = new { name = "Portugal", currency = "USD" };
        Assert.Equal(HttpStatusCode.OK, (await world.Member.Client.PutAsJsonAsync(TripUrl(world.SpaceId, trip), change)).StatusCode);
        await AddBooking(world.Member, world.SpaceId, trip, new { kind = "Car", title = "Rental", costCents = 100 });
        await AssertProblem(
            await world.Member.Client.PutAsJsonAsync(TripUrl(world.SpaceId, trip), new { name = "Portugal", currency = "EUR" }), HttpStatusCode.BadRequest, "validation_failed", "currency");
        var usd = await AddBooking(world.Member, world.SpaceId, trip, new { kind = "Car", title = "Second", costCents = 1, currency = "usd" });
        Assert.Equal("USD", usd.GetProperty("currency").GetString());
    }

    [Fact]
    public async Task Sharing_a_booking_creates_one_even_split_expense_and_reports_the_link()
    {
        var (world, trip, bookingId) = await TripWithBooking();
        var url = $"{TripUrl(world.SpaceId, trip, "/bookings")}/{bookingId}/share-expense";

        var shared = await world.Other.Client.PostAsync(url, null);
        Assert.Equal(HttpStatusCode.OK, shared.StatusCode);
        var view = await Body(shared);
        var expenseId = view.GetProperty("sharedExpenseId").GetGuid();

        var expense = await GetOk(world.Owner, Url(world.SpaceId, $"/expenses/{expenseId}"));
        Assert.Equal("Hotel Alfama", expense.GetProperty("description").GetString());
        Assert.Equal(30000, expense.GetProperty("amountMinor").GetInt64());
        Assert.Equal("EUR", expense.GetProperty("currency").GetString());
        Assert.Equal(world.Other.Id, expense.GetProperty("paidBy").GetProperty("userId").GetGuid());
        var shares = expense.GetProperty("shares").EnumerateArray().ToList();
        Assert.Equal(2, shares.Count);
        Assert.All(shares, share => Assert.Equal(15000, share.GetProperty("amountMinor").GetInt64()));
        Assert.True(await AuditContains("booking.shared", world.SpaceId));
        Assert.Single((await GetOk(world.Owner, Url(world.SpaceId, "/expenses"))).GetProperty("items").EnumerateArray());

        await AssertProblem(await world.Other.Client.PostAsync(url, null), HttpStatusCode.Conflict, "already_shared");
        await AssertProblem(await world.Member.Client.PostAsJsonAsync(url, new { splitAmong = new[] { world.Member.Id } }), HttpStatusCode.Conflict, "already_shared");
        Assert.Equal(expenseId, (await GetOk(world.Member, $"{TripUrl(world.SpaceId, trip, "/bookings")}/{bookingId}")).GetProperty("sharedExpenseId").GetGuid());
        Assert.Single((await GetOk(world.Owner, Url(world.SpaceId, "/expenses"))).GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task Deleting_the_expense_unlinks_the_booking_so_it_can_be_shared_again_with_a_chosen_split()
    {
        var (world, trip, bookingId) = await TripWithBooking();
        var bookingUrl = $"{TripUrl(world.SpaceId, trip, "/bookings")}/{bookingId}";
        var first = (await Body(await world.Member.Client.PostAsync(bookingUrl + "/share-expense", null))).GetProperty("sharedExpenseId").GetGuid();

        Assert.Equal(HttpStatusCode.NoContent, (await world.Member.Client.DeleteAsync(Url(world.SpaceId, $"/expenses/{first}"))).StatusCode);
        Assert.Equal(JsonValueKind.Null, (await GetOk(world.Member, bookingUrl)).GetProperty("sharedExpenseId").ValueKind);

        var again = await world.Member.Client.PostAsJsonAsync(bookingUrl + "/share-expense", new { splitAmong = new[] { world.Member.Id, world.Owner.Id, world.Admin.Id } });
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        var second = (await Body(again)).GetProperty("sharedExpenseId").GetGuid();
        Assert.NotEqual(first, second);
        var shares = (await GetOk(world.Member, Url(world.SpaceId, $"/expenses/{second}"))).GetProperty("shares").EnumerateArray().Select(share => share.GetProperty("amountMinor").GetInt64()).ToList();
        Assert.Equal(30000, shares.Sum());
        Assert.Equal(3, shares.Count);
    }

    [Fact]
    public async Task Sharing_needs_a_cost_an_active_booking_and_members_of_the_space()
    {
        var world = await GroupSpace();
        var trip = IdOf(await CreateTrip(world.Member, world.SpaceId, "Portugal"));
        var url = TripUrl(world.SpaceId, trip, "/bookings");
        var free = IdOf(await AddBooking(world.Member, world.SpaceId, trip, new { kind = "Activity", title = "Free" }));
        var cancelled = IdOf(await AddBooking(world.Member, world.SpaceId, trip, new { kind = "Car", title = "Cancelled", costCents = 500, status = "Cancelled" }));
        var paid = IdOf(await AddBooking(world.Member, world.SpaceId, trip, new { kind = "Car", title = "Paid", costCents = 500 }));

        await AssertProblem(await world.Member.Client.PostAsync($"{url}/{free}/share-expense", null), HttpStatusCode.BadRequest, "validation_failed", "costCents");
        await AssertProblem(await world.Member.Client.PostAsync($"{url}/{cancelled}/share-expense", null), HttpStatusCode.Conflict, "booking_cancelled");
        await AssertProblem(await world.Member.Client.PostAsJsonAsync($"{url}/{paid}/share-expense", new { splitAmong = Array.Empty<Guid>() }), HttpStatusCode.BadRequest, "validation_failed", "splitAmong");
        await AssertProblem(await world.Member.Client.PostAsJsonAsync($"{url}/{paid}/share-expense", new { splitAmong = new[] { Guid.NewGuid() } }), HttpStatusCode.BadRequest, "validation_failed", "splitAmong");
        Assert.Empty((await GetOk(world.Member, Url(world.SpaceId, "/expenses"))).GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task A_trip_holds_at_most_200_bookings()
    {
        var world = await GroupSpace();
        var trip = IdOf(await CreateTrip(world.Member, world.SpaceId, "Big"));
        await WithDb(async db =>
        {
            for (var index = 0; index < 200; index++)
            {
                db.TripBookings.Add(new Framily.Api.Modules.Trips.Booking
                {
                    Id = Guid.NewGuid(), TripId = trip, Title = $"B{index}", Currency = "EUR", CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow,
                });
            }

            return await db.SaveChangesAsync();
        });

        await AssertProblem(await world.Member.Client.PostAsJsonAsync(TripUrl(world.SpaceId, trip, "/bookings"), new { kind = "Car", title = "Extra" }), HttpStatusCode.Conflict, "limit_reached");
    }
}
