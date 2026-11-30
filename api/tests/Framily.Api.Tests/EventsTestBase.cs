using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Framily.Api.Tests;

public sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}

public abstract class EventsTestBase : SpacesTestBase
{
    protected static string EventsUrl(Guid spaceId, string path = "") => $"/api/spaces/{spaceId}/events{path}";

    protected async Task<(TestUser Owner, TestUser Admin, TestUser Member, TestUser Other, Guid SpaceId)> EventsSpace()
    {
        var owner = await NewUser();
        var admin = await NewUser();
        var member = await NewUser();
        var other = await NewUser();
        var spaceId = await CreateSpace(owner, name: "Party space");
        await JoinSpace(owner, spaceId, admin, "Admin");
        await JoinSpace(owner, spaceId, member);
        await JoinSpace(owner, spaceId, other);
        return (owner, admin, member, other, spaceId);
    }

    protected static Dictionary<string, object?> EventBody(
        string title = "Barbecue",
        DateTimeOffset? startsAt = null,
        DateTimeOffset? endsAt = null,
        int? capacity = null,
        string? coverImageKey = null,
        string timeZone = "Europe/Brussels",
        string? location = "Garden",
        bool? rsvpClosed = null) => new()
        {
            ["title"] = title,
            ["description"] = "Bring food",
            ["startsAt"] = startsAt ?? DateTimeOffset.UtcNow.AddDays(3),
            ["endsAt"] = endsAt,
            ["timeZone"] = timeZone,
            ["allDay"] = false,
            ["location"] = location,
            ["capacity"] = capacity,
            ["coverImageKey"] = coverImageKey,
            ["rsvpClosed"] = rsvpClosed,
        };

    protected static async Task<JsonElement> CreateEvent(TestUser user, Guid spaceId, Dictionary<string, object?>? body = null)
    {
        var response = await user.Client.PostAsJsonAsync(EventsUrl(spaceId), body ?? EventBody());
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await Body(response);
    }

    protected static async Task<Guid> CreateEventId(TestUser user, Guid spaceId, Dictionary<string, object?>? body = null) =>
        (await CreateEvent(user, spaceId, body)).GetProperty("id").GetGuid();

    protected static Task<HttpResponseMessage> Rsvp(TestUser user, Guid spaceId, Guid eventId, string status) =>
        user.Client.PutAsJsonAsync(EventsUrl(spaceId, $"/{eventId}/rsvp"), new { status });

    protected static async Task<JsonElement> RsvpOk(TestUser user, Guid spaceId, Guid eventId, string status)
    {
        var response = await Rsvp(user, spaceId, eventId, status);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await Body(response);
    }

    protected static async Task<List<Guid>> ListIds(TestUser user, string url)
    {
        var response = await user.Client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await Body(response)).GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetGuid()).ToList();
    }

    protected async Task<string> Cover(TestUser user, Guid spaceId, bool putObject = true)
    {
        var response = await user.Client.PostAsJsonAsync($"/api/spaces/{spaceId}/media/upload-url", new { contentType = "image/jpeg", sizeBytes = 1024 });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var key = (await Body(response)).GetProperty("key").GetString()!;
        if (putObject)
        {
            Factory.Storage.Put(key);
        }

        return key;
    }

}
