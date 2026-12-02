using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Framily.Api.Modules.Trips;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Tests;

public abstract class TripsTestBase : ListsTestBase
{
    protected const string SecretCode = "ZXQ-4471-SECRET";

    protected static string TripUrl(Guid spaceId, Guid tripId, string suffix = "") => Url(spaceId, $"/trips/{tripId}{suffix}");

    protected static Task<JsonElement> CreateTrip(
        TestUser user, Guid spaceId, string name = "Lisbon", string? start = null, string? end = null, object? extra = null)
    {
        var body = new Dictionary<string, object?> { ["name"] = name };
        if (start is not null) { body["startDate"] = start; }
        if (end is not null) { body["endDate"] = end; }
        if (extra is not null)
        {
            foreach (var property in extra.GetType().GetProperties())
            {
                body[char.ToLowerInvariant(property.Name[0]) + property.Name[1..]] = property.GetValue(extra);
            }
        }

        return CreatedBody(user, Url(spaceId, "/trips"), body);
    }

    protected static Task<JsonElement> GetTrip(TestUser user, Guid spaceId, Guid tripId) => GetOk(user, TripUrl(spaceId, tripId));

    protected static Task<JsonElement> AddStop(TestUser user, Guid spaceId, Guid tripId, string day, string title = "Walk", string? start = null, string? end = null) =>
        CreatedBody(user, TripUrl(spaceId, tripId, "/itinerary"), new { day, title, startTime = start, endTime = end, kind = "Activity" });

    protected static Task<JsonElement> AddBooking(TestUser user, Guid spaceId, Guid tripId, object? body = null) =>
        CreatedBody(user, TripUrl(spaceId, tripId, "/bookings"), body ?? new { kind = "Hotel", title = "Hotel Alfama", confirmationCode = SecretCode, costCents = 30000 });

    protected static Task<HttpResponseMessage> Join(TestUser actor, Guid spaceId, Guid tripId, Guid userId) =>
        actor.Client.PutAsync(TripUrl(spaceId, tripId, $"/participants/{userId}"), null);

    protected static Task<HttpResponseMessage> Leave(TestUser actor, Guid spaceId, Guid tripId, Guid userId) =>
        actor.Client.DeleteAsync(TripUrl(spaceId, tripId, $"/participants/{userId}"));

    protected static List<Guid> ParticipantIds(JsonElement trip) =>
        trip.GetProperty("participants").EnumerateArray().Select(person => person.GetProperty("userId").GetGuid()).ToList();

    protected Task<int> SeedTrips(Guid spaceId, Guid creatorId, int count) =>
        WithDb(async db =>
        {
            var now = DateTimeOffset.UtcNow;
            for (var index = 0; index < count; index++)
            {
                db.Trips.Add(new Trip
                {
                    Id = Guid.NewGuid(),
                    SpaceId = spaceId,
                    CreatedById = creatorId,
                    Name = $"Seed {index}",
                    Currency = "EUR",
                    SortDate = DateOnly.FromDateTime(now.UtcDateTime),
                    CreatedAt = now,
                    UpdatedAt = now,
                });
            }

            return await db.SaveChangesAsync();
        });

    protected async Task<List<Framily.Api.Shared.Notifications.Notification>> TripRows(Guid userId, Guid spaceId, string type) =>
        (await NotificationRows(userId, spaceId)).Where(row => row.Type == type).ToList();

    protected async Task<List<string>> AuditDetails(string action, Guid spaceId) =>
        (await WithDb(db => db.AuditEntries.AsNoTracking()
            .Where(entry => entry.Action == action && entry.SpaceId == spaceId)
            .Select(entry => entry.DetailsJson)
            .ToListAsync())).Select(details => details ?? "").ToList();
}
