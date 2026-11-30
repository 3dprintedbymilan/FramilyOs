using System.Net;
using System.Net.Http.Json;
using Framily.Api.Modules.Events;

namespace Framily.Api.Tests;

public sealed class EventsCreateTests : EventsTestBase
{
    [Fact]
    public async Task Any_member_can_create_an_event_and_gets_the_full_view()
    {
        var (_, _, member, _, spaceId) = await EventsSpace();
        var start = DateTimeOffset.UtcNow.AddDays(5);

        var created = await CreateEvent(member, spaceId, EventBody(startsAt: start, endsAt: start.AddHours(3), capacity: 10));

        Assert.Equal("Barbecue", created.GetProperty("title").GetString());
        Assert.Equal("Europe/Brussels", created.GetProperty("timeZone").GetString());
        Assert.Equal(spaceId, created.GetProperty("spaceId").GetGuid());
        Assert.Equal(10, created.GetProperty("capacity").GetInt32());
        Assert.False(created.GetProperty("rsvpClosed").GetBoolean());
        Assert.True(created.GetProperty("canManage").GetBoolean());
        Assert.Equal(JsonValueKindNull, created.GetProperty("myRsvp").ValueKind);
        Assert.Equal(0, created.GetProperty("goingCount").GetInt32());
        Assert.Equal(member.Id, created.GetProperty("createdBy").GetProperty("userId").GetGuid());
        Assert.Equal(start.ToUnixTimeSeconds(), created.GetProperty("startsAt").GetDateTimeOffset().ToUnixTimeSeconds());
        Assert.True(await AuditContains("event.created", spaceId));
    }

    private const System.Text.Json.JsonValueKind JsonValueKindNull = System.Text.Json.JsonValueKind.Null;

    [Fact]
    public async Task Non_members_get_404_and_disabled_module_gets_404()
    {
        var (owner, _, _, _, spaceId) = await EventsSpace();
        var outsider = await NewUser();
        var eventId = await CreateEventId(owner, spaceId);

        var create = await outsider.Client.PostAsJsonAsync(EventsUrl(spaceId), EventBody());
        var list = await outsider.Client.GetAsync(EventsUrl(spaceId));
        var get = await outsider.Client.GetAsync(EventsUrl(spaceId, $"/{eventId}"));
        Assert.Equal(HttpStatusCode.NotFound, create.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, list.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);

        var off = await owner.Client.PutAsJsonAsync($"/api/spaces/{spaceId}/modules/events", new { enabled = false });
        Assert.True(off.IsSuccessStatusCode);
        var disabled = await owner.Client.GetAsync(EventsUrl(spaceId));
        Assert.Equal(HttpStatusCode.NotFound, disabled.StatusCode);
        Assert.Equal("module_disabled", await ErrorCode(disabled));
    }

    [Fact]
    public async Task Unauthenticated_requests_get_401()
    {
        var (_, _, _, _, spaceId) = await EventsSpace();
        var anonymous = NewClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(EventsUrl(spaceId))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/events/upcoming")).StatusCode);
    }

    [Theory]
    [InlineData("title", "")]
    [InlineData("title", "toolong")]
    [InlineData("timeZone", "Nope/Nowhere")]
    [InlineData("timeZone", "Pacific Standard Time")]
    [InlineData("timeZone", "")]
    [InlineData("capacity", 0)]
    [InlineData("capacity", 1001)]
    [InlineData("endsAt", "before")]
    [InlineData("startsAt", "past")]
    [InlineData("startsAt", "missing")]
    [InlineData("description", "toolong")]
    [InlineData("location", "toolong")]
    public async Task Invalid_input_is_rejected_with_a_field_error(string field, object value)
    {
        var (owner, _, _, _, spaceId) = await EventsSpace();
        var body = EventBody();
        body[field] = value switch
        {
            "toolong" => new string('x', field == "title" ? 121 : field == "description" ? 2001 : 201),
            "before" => DateTimeOffset.UtcNow.AddDays(2),
            "past" => DateTimeOffset.UtcNow.AddDays(-2),
            "missing" => null,
            var other => other,
        };

        var response = await owner.Client.PostAsJsonAsync(EventsUrl(spaceId), body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True((await Body(response)).GetProperty("errors").TryGetProperty(field, out _));
    }

    [Fact]
    public async Task Boundary_values_are_accepted()
    {
        var (owner, _, _, _, spaceId) = await EventsSpace();

        await CreateEvent(owner, spaceId, EventBody(title: new string('x', 120), capacity: 1000, startsAt: DateTimeOffset.UtcNow.AddHours(-12)));
        await CreateEvent(owner, spaceId, EventBody(capacity: 1, timeZone: "UTC"));
    }

    [Theory]
    [InlineData("Europe/Brussels", true)]
    [InlineData("America/New_York", true)]
    [InlineData("Asia/Kolkata", true)]
    [InlineData("UTC", true)]
    [InlineData("Nope/Nowhere", false)]
    [InlineData("Pacific Standard Time", false)]
    [InlineData("../etc/passwd", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Time_zone_validation_accepts_iana_ids_on_every_platform(string? id, bool expected)
    {
        Assert.Equal(expected, EventTimeZones.IsValid(id));
    }

    [Fact]
    public async Task Cover_image_follows_the_media_key_rules()
    {
        var (owner, _, member, _, spaceId) = await EventsSpace();
        var ownKey = await Cover(owner, spaceId);
        var otherUsersKey = await Cover(member, spaceId);
        var notUploaded = await Cover(owner, spaceId, putObject: false);

        var foreign = await owner.Client.PostAsJsonAsync(EventsUrl(spaceId), EventBody(coverImageKey: otherUsersKey));
        var missing = await owner.Client.PostAsJsonAsync(EventsUrl(spaceId), EventBody(coverImageKey: notUploaded));
        var junk = await owner.Client.PostAsJsonAsync(EventsUrl(spaceId), EventBody(coverImageKey: $"spaces/{spaceId}/{owner.Id}/not-hex"));
        Assert.Equal(HttpStatusCode.BadRequest, foreign.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, junk.StatusCode);

        var ok = await CreateEvent(owner, spaceId, EventBody(coverImageKey: ownKey));
        Assert.Equal(ownKey, ok.GetProperty("coverImageKey").GetString());
        Assert.Contains(ownKey, ok.GetProperty("coverImageUrl").GetString());

        var reused = await owner.Client.PostAsJsonAsync(EventsUrl(spaceId), EventBody(coverImageKey: ownKey));
        Assert.Equal(HttpStatusCode.BadRequest, reused.StatusCode);

        var postKey = await Cover(owner, spaceId);
        var post = await owner.Client.PostAsJsonAsync($"/api/spaces/{spaceId}/feed/posts", new { text = "x", imageKeys = new[] { postKey } });
        Assert.Equal(HttpStatusCode.Created, post.StatusCode);
        var usedByPost = await owner.Client.PostAsJsonAsync(EventsUrl(spaceId), EventBody(coverImageKey: postKey));
        Assert.Equal(HttpStatusCode.BadRequest, usedByPost.StatusCode);
    }
}
