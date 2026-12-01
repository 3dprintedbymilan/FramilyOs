using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Framily.Api.Tests;

public sealed class EventsRsvpTests : EventsTestBase
{
    [Fact]
    public async Task Rsvp_statuses_switch_and_counts_follow()
    {
        var (owner, _, member, other, spaceId) = await EventsSpace();
        var eventId = await CreateEventId(owner, spaceId);

        var going = await RsvpOk(member, spaceId, eventId, "Going");
        Assert.Equal("Going", going.GetProperty("myRsvp").GetString());
        Assert.Equal(1, going.GetProperty("goingCount").GetInt32());

        await RsvpOk(other, spaceId, eventId, "maybe");
        var declined = await RsvpOk(member, spaceId, eventId, "Declined");
        Assert.Equal(0, declined.GetProperty("goingCount").GetInt32());
        Assert.Equal(1, declined.GetProperty("maybeCount").GetInt32());
        Assert.Equal(1, declined.GetProperty("declinedCount").GetInt32());

        var removed = await member.Client.DeleteAsync(EventsUrl(spaceId, $"/{eventId}/rsvp"));
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        var view = await Body(await member.Client.GetAsync(EventsUrl(spaceId, $"/{eventId}")));
        Assert.Equal(JsonValueKind.Null, view.GetProperty("myRsvp").ValueKind);
        Assert.Equal(0, view.GetProperty("declinedCount").GetInt32());
        Assert.Equal(HttpStatusCode.NoContent, (await member.Client.DeleteAsync(EventsUrl(spaceId, $"/{eventId}/rsvp"))).StatusCode);
        Assert.True(await AuditContains("event.rsvp_changed", spaceId));
    }

    [Theory]
    [InlineData("Attending")]
    [InlineData("1")]
    [InlineData("")]
    [InlineData(null)]
    public async Task Unknown_status_is_rejected(string? status)
    {
        var (owner, _, _, _, spaceId) = await EventsSpace();
        var eventId = await CreateEventId(owner, spaceId);

        var response = await owner.Client.PutAsJsonAsync(EventsUrl(spaceId, $"/{eventId}/rsvp"), new { status });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Rsvp_needs_membership()
    {
        var (owner, _, _, _, spaceId) = await EventsSpace();
        var eventId = await CreateEventId(owner, spaceId);
        var outsider = await NewUser();

        Assert.Equal(HttpStatusCode.NotFound, (await Rsvp(outsider, spaceId, eventId, "Going")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.Client.GetAsync(EventsUrl(spaceId, $"/{eventId}/attendees"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Rsvp(owner, spaceId, Guid.NewGuid(), "Going")).StatusCode);
    }

    [Fact]
    public async Task A_full_event_rejects_new_going_but_allows_maybe_declined_and_existing_going()
    {
        var (owner, admin, member, other, spaceId) = await EventsSpace();
        var eventId = await CreateEventId(owner, spaceId, EventBody(capacity: 2));
        await RsvpOk(owner, spaceId, eventId, "Going");
        await RsvpOk(admin, spaceId, eventId, "Going");

        var full = await Rsvp(member, spaceId, eventId, "Going");
        Assert.Equal(HttpStatusCode.Conflict, full.StatusCode);
        Assert.Equal("event_full", await ErrorCode(full));
        await RsvpOk(member, spaceId, eventId, "Maybe");
        await RsvpOk(other, spaceId, eventId, "Declined");
        await RsvpOk(admin, spaceId, eventId, "Going");

        await RsvpOk(admin, spaceId, eventId, "Declined");
        var freed = await RsvpOk(member, spaceId, eventId, "Going");
        Assert.Equal(2, freed.GetProperty("goingCount").GetInt32());
    }

    [Fact]
    public async Task Closed_rsvps_block_changes_and_removal()
    {
        var (owner, _, member, _, spaceId) = await EventsSpace();
        var eventId = await CreateEventId(owner, spaceId);
        await RsvpOk(member, spaceId, eventId, "Going");
        var update = await owner.Client.PutAsJsonAsync(EventsUrl(spaceId, $"/{eventId}"), EventBody(rsvpClosed: true));
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);

        var change = await Rsvp(member, spaceId, eventId, "Declined");
        var remove = await member.Client.DeleteAsync(EventsUrl(spaceId, $"/{eventId}/rsvp"));

        Assert.Equal(HttpStatusCode.Conflict, change.StatusCode);
        Assert.Equal("rsvp_closed", await ErrorCode(change));
        Assert.Equal(HttpStatusCode.Conflict, remove.StatusCode);
        Assert.Equal("rsvp_closed", await ErrorCode(remove));

        await owner.Client.PutAsJsonAsync(EventsUrl(spaceId, $"/{eventId}"), EventBody(rsvpClosed: false));
        await RsvpOk(member, spaceId, eventId, "Declined");
    }

    [Fact]
    public async Task Parallel_going_requests_never_exceed_capacity()
    {
        var owner = await NewUser();
        var spaceId = await CreateSpace(owner);
        var users = new List<TestUser>();
        for (var index = 0; index < 10; index++)
        {
            var user = await NewUser();
            await JoinSpace(owner, spaceId, user);
            users.Add(user);
        }

        var eventId = await CreateEventId(owner, spaceId, EventBody(capacity: 3));

        var responses = await Task.WhenAll(users.Select(user => Rsvp(user, spaceId, eventId, "Going")));

        var view = await Body(await owner.Client.GetAsync(EventsUrl(spaceId, $"/{eventId}")));
        Assert.Equal(3, view.GetProperty("goingCount").GetInt32());
    }

    [Fact]
    public async Task Attendees_are_ordered_by_status_then_response_time_and_hide_non_responders()
    {
        var (owner, admin, member, other, spaceId) = await EventsSpace();
        var eventId = await CreateEventId(owner, spaceId);
        await RsvpOk(member, spaceId, eventId, "Declined");
        await RsvpOk(other, spaceId, eventId, "Maybe");
        await RsvpOk(admin, spaceId, eventId, "Going");
        await RsvpOk(owner, spaceId, eventId, "Going");

        var response = await member.Client.GetAsync(EventsUrl(spaceId, $"/{eventId}/attendees"));
        var attendees = (await Body(response)).EnumerateArray().ToList();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(["Going", "Going", "Maybe", "Declined"], attendees.Select(item => item.GetProperty("status").GetString()));
        Assert.Equal([admin.Id, owner.Id, other.Id, member.Id], attendees.Select(item => item.GetProperty("user").GetProperty("userId").GetGuid()));
        Assert.True(attendees[0].TryGetProperty("respondedAt", out _));
    }

    [Fact]
    public async Task Removing_an_attendee_excludes_them_everywhere_until_restored()
    {
        var (owner, admin, member, other, spaceId) = await EventsSpace();
        var eventId = await CreateEventId(member, spaceId);
        await RsvpOk(other, spaceId, eventId, "Going");
        var url = EventsUrl(spaceId, $"/{eventId}");

        Assert.Equal(HttpStatusCode.Forbidden, (await other.Client.DeleteAsync($"{url}/attendees/{admin.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await member.Client.DeleteAsync($"{url}/attendees/{other.Id}")).StatusCode);
        Assert.True(await AuditContains("event.attendee_removed", spaceId));

        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.GetAsync($"{url}/attendees")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Rsvp(other, spaceId, eventId, "Going")).StatusCode);
        Assert.DoesNotContain(eventId, await ListIds(other, EventsUrl(spaceId)));
        var upcoming = await Body(await other.Client.GetAsync("/api/events/upcoming"));
        Assert.DoesNotContain(upcoming.EnumerateArray(), item => item.GetProperty("event").GetProperty("id").GetGuid() == eventId);
        Assert.Contains(eventId, await ListIds(owner, EventsUrl(spaceId)));
        var view = await Body(await owner.Client.GetAsync(url));
        Assert.Equal(0, view.GetProperty("goingCount").GetInt32());

        var excluded = await Body(await owner.Client.GetAsync($"{url}/exclusions"));
        Assert.Equal([other.Id], excluded.EnumerateArray().Select(item => item.GetProperty("userId").GetGuid()));

        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.PostAsync($"{url}/attendees/{other.Id}/restore", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await other.Client.GetAsync(url)).StatusCode);
        Assert.True(await AuditContains("event.attendee_restored", spaceId));
        var after = await RsvpOk(other, spaceId, eventId, "Going");
        Assert.Equal("Going", after.GetProperty("myRsvp").GetString());
        Assert.Empty((await Body(await owner.Client.GetAsync($"{url}/exclusions"))).EnumerateArray());
    }

    [Fact]
    public async Task Attendee_removal_guards_organizer_non_members_and_other_members()
    {
        var (owner, _, member, other, spaceId) = await EventsSpace();
        var eventId = await CreateEventId(member, spaceId);
        var url = EventsUrl(spaceId, $"/{eventId}");
        var outsider = await NewUser();

        Assert.Equal(HttpStatusCode.BadRequest, (await owner.Client.DeleteAsync($"{url}/attendees/{member.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.Client.DeleteAsync($"{url}/attendees/{outsider.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await other.Client.DeleteAsync($"{url}/attendees/{member.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await other.Client.GetAsync($"{url}/exclusions")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await other.Client.PostAsync($"{url}/attendees/{member.Id}/restore", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.DeleteAsync($"{url}/attendees/{other.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.DeleteAsync($"{url}/attendees/{other.Id}")).StatusCode);
    }
}
