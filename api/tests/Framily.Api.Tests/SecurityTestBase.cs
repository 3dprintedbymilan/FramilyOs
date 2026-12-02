using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Framily.Api.Shared.Notifications;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Tests;

public sealed record SpaceWorld(
    Guid SpaceId,
    TestUser Owner,
    TestUser Admin,
    TestUser Member,
    TestUser Victim,
    Guid PostId,
    Guid CommentId,
    Guid EventId,
    Guid MediaId,
    Guid AlbumId,
    Guid InviteId,
    Guid ExpenseId,
    Guid SettlementId,
    string PostText,
    string MediaKey,
    Guid PollId,
    Guid OptionId,
    Guid QuoteId,
    Guid DateId,
    Guid ListId,
    Guid ItemId,
    Guid TripId,
    Guid ItineraryItemId,
    Guid BookingId,
    Guid RestaurantId,
    Guid FestivalId,
    Guid ActId)
{
    public RouteIds Ids() => new RouteIds()
        .With("id", SpaceId)
        .With("postId", PostId)
        .With("commentId", CommentId)
        .With("eventId", EventId)
        .With("mediaId", MediaId)
        .With("albumId", AlbumId)
        .With("inviteId", InviteId)
        .With("expenseId", ExpenseId)
        .With("settlementId", SettlementId)
        .With("pollId", PollId)
        .With("optionId", OptionId)
        .With("quoteId", QuoteId)
        .With("dateId", DateId)
        .With("listId", ListId)
        .With("itemId", ItemId)
        .With("tripId", TripId)
        .With("itineraryItemId", ItineraryItemId)
        .With("bookingId", BookingId)
        .With("restaurantId", RestaurantId)
        .With("festivalId", FestivalId)
        .With("actId", ActId)
        .With("userId", Victim.Id);
}

public abstract class SecurityTestBase : SpacesTestBase
{
    protected const string SecretText = "secret-family-plan-4f9c";

    protected async Task<SpaceWorld> BuildWorld(string name = "Private space")
    {
        var owner = await NewUser();
        var admin = await NewUser();
        var member = await NewUser();
        var victim = await NewUser();
        var spaceId = await CreateSpace(owner, "Friends", name);
        await JoinSpace(owner, spaceId, admin, "Admin");
        await JoinSpace(owner, spaceId, member);
        await JoinSpace(owner, spaceId, victim);

        var imageKey = await UploadKey(victim, spaceId, "post");
        var post = await CreatedBody(victim, $"/api/spaces/{spaceId}/feed/posts", new { text = SecretText, imageKeys = new[] { imageKey } });
        var postId = post.GetProperty("id").GetGuid();
        var comment = await CreatedBody(owner, $"/api/spaces/{spaceId}/feed/posts/{postId}/comments", new { text = "owner comment" });
        await CreatedBody(owner, $"/api/spaces/{spaceId}/events", EventPayload("Owner event"));
        var evt = await CreatedBody(victim, $"/api/spaces/{spaceId}/events", EventPayload("Victim event"));

        var mediaKey = await UploadKey(victim, spaceId, "memory");
        var media = await CreatedBody(victim, $"/api/spaces/{spaceId}/memories/media", MediaPayload(mediaKey));
        var album = await CreatedBody(victim, $"/api/spaces/{spaceId}/memories/albums", new { title = "Victim album" });
        var (inviteId, _) = await CreateSpaceInvite(admin, spaceId);
        var expense = await CreatedBody(victim, $"/api/spaces/{spaceId}/expenses", ExpensePayload(victim.Id, [victim.Id, owner.Id]));
        var settlement = await CreatedBody(victim, $"/api/spaces/{spaceId}/settlements", SettlementPayload(victim.Id, owner.Id, 500));

        var poll = await CreatedBody(victim, $"/api/spaces/{spaceId}/polls", new
        {
            question = "Where do we eat?",
            kind = "Single",
            optionType = "Text",
            options = new[] { new { text = "Pizza" }, new { text = "Pasta" }, new { text = "Sushi" } },
        });
        var quote = await CreatedBody(victim, $"/api/spaces/{spaceId}/quotes", new { text = "That was not a typo", attributedToName = "Grandpa" });

        var importantDate = await CreatedBody(victim, $"/api/spaces/{spaceId}/important-dates", new { title = "Victim date", date = "2020-05-17", kind = "Custom" });
        var list = await CreatedBody(victim, $"/api/spaces/{spaceId}/lists", new { title = "Victim list", kind = "Checklist" });
        var listItem = await CreatedBody(victim, $"/api/spaces/{spaceId}/lists/{list.GetProperty("id").GetGuid()}/items", new { text = "Victim item" });

        var trip = await CreatedBody(victim, $"/api/spaces/{spaceId}/trips", new { name = "Victim trip", destination = "Porto" });
        var tripId = trip.GetProperty("id").GetGuid();
        var stop = await CreatedBody(victim, $"/api/spaces/{spaceId}/trips/{tripId}/itinerary", new { day = "2030-01-01", title = "Victim stop", kind = "Activity" });
        var booking = await CreatedBody(victim, $"/api/spaces/{spaceId}/trips/{tripId}/bookings", new { kind = "Hotel", title = "Victim hotel", confirmationCode = "SECRET-CODE-7", costCents = 5000 });

        var restaurant = await CreatedBody(victim, $"/api/spaces/{spaceId}/restaurants", new { name = "Victim bistro", city = "Gent", cuisine = "Belgian" });

        var festival = await CreatedBody(victim, $"/api/spaces/{spaceId}/festivals", new { name = "Victim fest", startDate = "2030-07-01", endDate = "2030-07-03" });
        var act = await CreatedBody(victim, $"/api/spaces/{spaceId}/festivals/{festival.GetProperty("id").GetGuid()}/acts", new { name = "Victim act", stage = "Main", startsAt = "2030-07-01T18:00:00Z" });

        return new SpaceWorld(
            spaceId, owner, admin, member, victim, postId, comment.GetProperty("id").GetGuid(), evt.GetProperty("id").GetGuid(),
            media.GetProperty("id").GetGuid(), album.GetProperty("id").GetGuid(), inviteId,
            expense.GetProperty("id").GetGuid(), settlement.GetProperty("id").GetGuid(), SecretText, mediaKey,
            poll.GetProperty("id").GetGuid(), poll.GetProperty("options")[0].GetProperty("id").GetGuid(), quote.GetProperty("id").GetGuid(),
            importantDate.GetProperty("id").GetGuid(), list.GetProperty("id").GetGuid(), listItem.GetProperty("id").GetGuid(),
            tripId, stop.GetProperty("id").GetGuid(), booking.GetProperty("id").GetGuid(), restaurant.GetProperty("id").GetGuid(), festival.GetProperty("id").GetGuid(), act.GetProperty("id").GetGuid());
    }

    protected static Dictionary<string, object?> ExpensePayload(
        Guid paidBy, IEnumerable<Guid> participants, long amountMinor = 1000, string currency = "EUR", string description = "Dinner", string? date = null) =>
        new()
        {
            ["description"] = description,
            ["amountMinor"] = amountMinor,
            ["currency"] = currency,
            ["date"] = date ?? DateTime.UtcNow.ToString("yyyy-MM-dd"),
            ["paidByUserId"] = paidBy,
            ["split"] = new { type = "Equal", participants = participants.Select(user => new { userId = user }).ToArray() },
        };

    protected static Dictionary<string, object?> SettlementPayload(Guid from, Guid to, long amountMinor, string currency = "EUR") =>
        new() { ["fromUserId"] = from, ["toUserId"] = to, ["amountMinor"] = amountMinor, ["currency"] = currency };

    protected static object EventPayload(string title = "Event", int days = 3) =>
        new { title, startsAt = DateTimeOffset.UtcNow.AddDays(days), timeZone = "Europe/Brussels" };

    protected static Dictionary<string, object?> MediaPayload(string key, string? thumbnailKey = null, Guid? albumId = null) =>
        new()
        {
            ["key"] = key,
            ["thumbnailKey"] = thumbnailKey,
            ["contentType"] = "image/jpeg",
            ["sizeBytes"] = 2048,
            ["width"] = 800,
            ["height"] = 600,
            ["albumId"] = albumId,
        };

    protected async Task<string> UploadKey(TestUser user, Guid spaceId, string purpose = "post", string contentType = "image/jpeg", long sizeBytes = 2048, bool putObject = true)
    {
        var response = await user.Client.PostAsJsonAsync($"/api/spaces/{spaceId}/media/upload-url", new { contentType, sizeBytes, purpose });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var key = (await Body(response)).GetProperty("key").GetString()!;
        if (putObject)
        {
            Factory.Storage.Put(key);
        }

        return key;
    }

    protected static async Task<JsonElement> CreatedBody(TestUser user, string url, object body)
    {
        var response = await user.Client.PostAsJsonAsync(url, body);
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"POST {url} returned {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return await Body(response);
    }

    protected static Task<HttpResponseMessage> SendRaw(HttpClient client, HttpMethod method, string url, string? json)
    {
        var request = new HttpRequestMessage(method, url);
        if (json is not null)
        {
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        return client.SendAsync(request);
    }

    protected static async Task AssertNotFoundProblem(HttpResponseMessage response, string context, string? expectedCode = "not_found")
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"{context}: expected 404 but got {(int)response.StatusCode}: {Truncate(text)}");
        Assert.True(
            response.Content.Headers.ContentType?.MediaType == "application/problem+json",
            $"{context}: expected a problem+json body but got {response.Content.Headers.ContentType}: {Truncate(text)}");
        if (expectedCode is not null)
        {
            using var document = JsonDocument.Parse(text);
            var code = document.RootElement.TryGetProperty("code", out var value) ? value.GetString() : null;
            Assert.True(code == expectedCode, $"{context}: expected code {expectedCode} but got {code}: {Truncate(text)}");
        }
    }

    protected static string StripTrace(string text)
    {
        if (string.IsNullOrEmpty(text)) { return ""; }
        using var document = JsonDocument.Parse(text);
        return string.Join(";", document.RootElement.EnumerateObject().Where(property => property.Name != "traceId").Select(property => $"{property.Name}={property.Value}"));
    }

    protected static string Truncate(string text) => text.Length <= 300 ? text : text[..300] + "...";

    protected Task<List<Notification>> NotificationRows(Guid userId, Guid? spaceId = null) =>
        WithDb(db => db.Notifications.AsNoTracking()
            .Where(row => row.UserId == userId && (spaceId == null || row.SpaceId == spaceId))
            .ToListAsync());

    protected async Task SetModule(TestUser admin, Guid spaceId, string key, bool enabled)
    {
        var response = await admin.Client.PutAsJsonAsync($"/api/spaces/{spaceId}/modules/{key}", new { enabled });
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    protected async Task RemoveFromSpace(TestUser admin, Guid spaceId, TestUser target)
    {
        var response = await admin.Client.DeleteAsync($"/api/spaces/{spaceId}/members/{target.Id}");
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }
}
