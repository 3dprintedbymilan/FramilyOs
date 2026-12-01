using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Tests;

public sealed class EventsMemberRemovalTests : EventsTestBase
{
    private async Task<List<Guid>> Attendees(TestUser viewer, Guid spaceId, Guid eventId)
    {
        var response = await viewer.Client.GetAsync(EventsUrl(spaceId, $"/{eventId}/attendees"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await Body(response)).EnumerateArray().Select(item => item.GetProperty("user").GetProperty("userId").GetGuid()).ToList();
    }

    private Task<int> RsvpRows(Guid eventId, Guid userId) =>
        WithDb(db => db.EventRsvps.CountAsync(rsvp => rsvp.EventId == eventId && rsvp.UserId == userId));

    private Task<int> ExclusionRows(Guid eventId, Guid userId) =>
        WithDb(db => db.EventExclusions.CountAsync(exclusion => exclusion.EventId == eventId && exclusion.UserId == userId));

    [Fact]
    public async Task A_member_removed_by_an_admin_no_longer_counts_or_appears_as_an_attendee()
    {
        var (owner, admin, member, other, spaceId) = await EventsSpace();
        var eventId = await CreateEventId(owner, spaceId);
        await RsvpOk(member, spaceId, eventId, "Going");
        await RsvpOk(other, spaceId, eventId, "Going");

        Assert.Equal(HttpStatusCode.NoContent, (await admin.Client.DeleteAsync($"/api/spaces/{spaceId}/members/{member.Id}")).StatusCode);

        var view = await Body(await owner.Client.GetAsync(EventsUrl(spaceId, $"/{eventId}")));
        Assert.Equal(1, view.GetProperty("goingCount").GetInt32());
        var attendees = await Attendees(owner, spaceId, eventId);
        Assert.DoesNotContain(member.Id, attendees);
        Assert.Contains(other.Id, attendees);
        Assert.Equal(0, await RsvpRows(eventId, member.Id));
    }

    [Fact]
    public async Task A_member_who_leaves_no_longer_counts_and_loses_exclusions()
    {
        var (owner, _, member, other, spaceId) = await EventsSpace();
        var eventId = await CreateEventId(owner, spaceId);
        var excludedEventId = await CreateEventId(owner, spaceId, EventBody(title: "Private bit"));
        await RsvpOk(member, spaceId, eventId, "Maybe");
        await RsvpOk(other, spaceId, eventId, "Going");
        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.DeleteAsync(EventsUrl(spaceId, $"/{excludedEventId}/attendees/{member.Id}"))).StatusCode);
        Assert.Equal(1, await ExclusionRows(excludedEventId, member.Id));

        Assert.Equal(HttpStatusCode.NoContent, (await member.Client.PostAsync($"/api/spaces/{spaceId}/leave", null)).StatusCode);

        var view = await Body(await owner.Client.GetAsync(EventsUrl(spaceId, $"/{eventId}")));
        Assert.Equal(0, view.GetProperty("maybeCount").GetInt32());
        Assert.Equal(1, view.GetProperty("goingCount").GetInt32());
        Assert.DoesNotContain(member.Id, await Attendees(owner, spaceId, eventId));
        Assert.Equal(0, await RsvpRows(eventId, member.Id));
        Assert.Equal(0, await ExclusionRows(excludedEventId, member.Id));
    }

    [Fact]
    public async Task Removal_only_clears_rsvps_in_that_space()
    {
        var (owner, _, member, _, spaceId) = await EventsSpace();
        var otherSpace = await CreateSpace(owner, name: "Elsewhere");
        await JoinSpace(owner, otherSpace, member);
        var eventHere = await CreateEventId(owner, spaceId);
        var eventElsewhere = await CreateEventId(owner, otherSpace);
        await RsvpOk(member, spaceId, eventHere, "Going");
        await RsvpOk(member, otherSpace, eventElsewhere, "Going");

        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.DeleteAsync($"/api/spaces/{spaceId}/members/{member.Id}")).StatusCode);

        Assert.Equal(0, await RsvpRows(eventHere, member.Id));
        Assert.Equal(1, await RsvpRows(eventElsewhere, member.Id));
    }

    [Fact]
    public async Task A_rejoined_member_starts_without_the_old_rsvp()
    {
        var (owner, _, member, _, spaceId) = await EventsSpace();
        var eventId = await CreateEventId(owner, spaceId);
        await RsvpOk(member, spaceId, eventId, "Going");
        Assert.Equal(HttpStatusCode.NoContent, (await member.Client.PostAsync($"/api/spaces/{spaceId}/leave", null)).StatusCode);

        await JoinSpace(owner, spaceId, member);

        var view = await Body(await member.Client.GetAsync(EventsUrl(spaceId, $"/{eventId}")));
        Assert.Equal(0, view.GetProperty("goingCount").GetInt32());
        Assert.Equal(JsonValueKind.Null, view.GetProperty("myRsvp").ValueKind);
    }
}
