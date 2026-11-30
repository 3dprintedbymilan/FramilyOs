using System.Net;
using System.Net.Http.Json;

namespace Framily.Api.Tests;

public sealed class EventsManageTests : EventsTestBase
{
    [Fact]
    public async Task Update_permissions_follow_creator_and_admin_rules()
    {
        var (owner, admin, member, other, spaceId) = await EventsSpace();
        var eventId = await CreateEventId(member, spaceId);
        var url = EventsUrl(spaceId, $"/{eventId}");
        var outsider = await NewUser();

        Assert.Equal(HttpStatusCode.Forbidden, (await other.Client.PutAsJsonAsync(url, EventBody(title: "Hijack"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.Client.PutAsJsonAsync(url, EventBody(title: "Hijack"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await member.Client.PutAsJsonAsync(url, EventBody(title: "By creator"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.Client.PutAsJsonAsync(url, EventBody(title: "By admin"))).StatusCode);
        var byOwner = await owner.Client.PutAsJsonAsync(url, EventBody(title: "By owner"));

        Assert.Equal(HttpStatusCode.OK, byOwner.StatusCode);
        Assert.Equal("By owner", (await Body(byOwner)).GetProperty("title").GetString());
        Assert.True(await AuditContains("event.updated", spaceId));
        var asOther = await Body(await other.Client.GetAsync(url));
        Assert.False(asOther.GetProperty("canManage").GetBoolean());
        Assert.NotEqual(System.Text.Json.JsonValueKind.Null, asOther.GetProperty("updatedAt").ValueKind);
    }

    [Fact]
    public async Task Update_validates_and_can_close_rsvps_and_lower_capacity()
    {
        var (_, _, member, other, spaceId) = await EventsSpace();
        var eventId = await CreateEventId(member, spaceId, EventBody(capacity: 3));
        var url = EventsUrl(spaceId, $"/{eventId}");
        await RsvpOk(member, spaceId, eventId, "Going");
        await RsvpOk(other, spaceId, eventId, "Going");

        var invalid = await member.Client.PutAsJsonAsync(url, EventBody(timeZone: "Nope/Nowhere"));
        var lowered = await member.Client.PutAsJsonAsync(url, EventBody(capacity: 1, rsvpClosed: true));
        var body = await Body(lowered);

        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Equal(HttpStatusCode.OK, lowered.StatusCode);
        Assert.Equal(1, body.GetProperty("capacity").GetInt32());
        Assert.True(body.GetProperty("rsvpClosed").GetBoolean());
        Assert.Equal(2, body.GetProperty("goingCount").GetInt32());
    }

    [Fact]
    public async Task Updating_the_cover_replaces_the_object_and_removing_it_deletes_the_object()
    {
        var (_, _, member, _, spaceId) = await EventsSpace();
        var first = await Cover(member, spaceId);
        var second = await Cover(member, spaceId);
        var eventId = await CreateEventId(member, spaceId, EventBody(coverImageKey: first));
        var url = EventsUrl(spaceId, $"/{eventId}");

        var swapped = await member.Client.PutAsJsonAsync(url, EventBody(coverImageKey: second));
        Assert.Equal(HttpStatusCode.OK, swapped.StatusCode);
        Assert.False(Factory.Storage.Contains(first));
        Assert.True(Factory.Storage.Contains(second));

        var same = await member.Client.PutAsJsonAsync(url, EventBody(coverImageKey: second));
        Assert.Equal(HttpStatusCode.OK, same.StatusCode);
        Assert.True(Factory.Storage.Contains(second));

        var removed = await member.Client.PutAsJsonAsync(url, EventBody(coverImageKey: null));
        Assert.Equal(System.Text.Json.JsonValueKind.Null, (await Body(removed)).GetProperty("coverImageKey").ValueKind);
        Assert.False(Factory.Storage.Contains(second));
    }

    [Fact]
    public async Task Delete_permissions_soft_delete_and_cover_cleanup()
    {
        var (owner, admin, member, other, spaceId) = await EventsSpace();
        var key = await Cover(member, spaceId);
        var eventId = await CreateEventId(member, spaceId, EventBody(coverImageKey: key));
        var url = EventsUrl(spaceId, $"/{eventId}");
        var outsider = await NewUser();

        Assert.Equal(HttpStatusCode.Forbidden, (await other.Client.DeleteAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.Client.DeleteAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await member.Client.DeleteAsync(url)).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await owner.Client.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.Client.DeleteAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.Client.PutAsJsonAsync(url, EventBody())).StatusCode);
        Assert.DoesNotContain(eventId, await ListIds(owner, EventsUrl(spaceId)));
        Assert.False(Factory.Storage.Contains(key));
        Assert.True(await AuditContains("event.deleted", spaceId));

        var other2 = await CreateEventId(other, spaceId);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.Client.DeleteAsync(EventsUrl(spaceId, $"/{other2}"))).StatusCode);
    }

    [Fact]
    public async Task Events_of_another_space_are_not_reachable_through_this_one()
    {
        var (owner, _, _, _, spaceId) = await EventsSpace();
        var otherSpace = await CreateSpace(owner, name: "Elsewhere");
        var eventId = await CreateEventId(owner, spaceId);

        Assert.Equal(HttpStatusCode.NotFound, (await owner.Client.GetAsync(EventsUrl(otherSpace, $"/{eventId}"))).StatusCode);
    }
}
