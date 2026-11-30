using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Framily.Api.Modules.Events;

namespace Framily.Api.Tests;

public sealed class EventsListTests : EventsTestBase
{
    private static string Iso(DateTimeOffset value) => Uri.EscapeDataString(value.UtcDateTime.ToString("o"));

    private Task<Guid> Insert(Guid spaceId, Guid creatorId, DateTimeOffset start, DateTimeOffset? end = null, string title = "Seeded") =>
        WithDb(async db =>
        {
            var item = new Event
            {
                Id = Guid.NewGuid(),
                SpaceId = spaceId,
                CreatedById = creatorId,
                Title = title,
                StartsAt = start.ToUniversalTime(),
                EndsAt = end?.ToUniversalTime(),
                TimeZone = "Europe/Brussels",
                CreatedAt = DateTimeOffset.UtcNow.AddDays(-30),
            };
            db.Events.Add(item);
            await db.SaveChangesAsync();
            return item.Id;
        });

    [Fact]
    public async Task Default_listing_is_upcoming_including_running_events_in_start_order()
    {
        var (owner, _, member, _, spaceId) = await EventsSpace();
        var now = DateTimeOffset.UtcNow;
        var later = await Insert(spaceId, owner.Id, now.AddDays(3));
        var soon = await Insert(spaceId, owner.Id, now.AddDays(1));
        var running = await Insert(spaceId, owner.Id, now.AddHours(-1), now.AddHours(2));
        var pointInPast = await Insert(spaceId, owner.Id, now.AddHours(-5));
        var endedPast = await Insert(spaceId, owner.Id, now.AddDays(-3), now.AddDays(-2));

        var ids = await ListIds(member, EventsUrl(spaceId));

        Assert.Equal([running, soon, later], ids);
        Assert.DoesNotContain(pointInPast, ids);
        Assert.DoesNotContain(endedPast, ids);
    }

    [Fact]
    public async Task Pagination_walks_all_upcoming_events_without_duplicates()
    {
        var (owner, _, member, _, spaceId) = await EventsSpace();
        var now = DateTimeOffset.UtcNow;
        var expected = new List<Guid>();
        for (var index = 1; index <= 5; index++)
        {
            expected.Add(await Insert(spaceId, owner.Id, now.AddDays(index)));
        }

        var seen = new List<Guid>();
        string? cursor = null;
        var pages = 0;
        do
        {
            var url = EventsUrl(spaceId, $"?limit=2{(cursor is null ? "" : $"&cursor={Uri.EscapeDataString(cursor)}")}");
            var page = await Body(await member.Client.GetAsync(url));
            seen.AddRange(page.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetGuid()));
            cursor = page.GetProperty("nextCursor").GetString();
            pages++;
        }
        while (cursor is not null);

        Assert.Equal(3, pages);
        Assert.Equal(expected, seen);
        Assert.Equal(HttpStatusCode.BadRequest, (await member.Client.GetAsync(EventsUrl(spaceId, "?cursor=garbage"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await member.Client.GetAsync(EventsUrl(spaceId, "?order=sideways"))).StatusCode);
        Assert.Equal(5, (await ListIds(member, EventsUrl(spaceId, "?limit=500"))).Count);
    }

    [Fact]
    public async Task Range_queries_return_every_overlapping_event()
    {
        var (owner, _, member, _, spaceId) = await EventsSpace();
        var from = new DateTimeOffset(2027, 3, 1, 0, 0, 0, TimeSpan.Zero);
        var to = from.AddDays(31);
        var before = await Insert(spaceId, owner.Id, from.AddDays(-5), from.AddDays(-4));
        var spanningIn = await Insert(spaceId, owner.Id, from.AddDays(-1), from.AddDays(1));
        var inside = await Insert(spaceId, owner.Id, from.AddDays(10));
        var spanningOut = await Insert(spaceId, owner.Id, to.AddHours(-2), to.AddDays(2));
        var after = await Insert(spaceId, owner.Id, to.AddDays(1));
        var atEnd = await Insert(spaceId, owner.Id, to);

        var response = await member.Client.GetAsync(EventsUrl(spaceId, $"?from={Iso(from)}&to={Iso(to)}"));
        var body = await Body(response);
        var ids = body.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetGuid()).ToList();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal([spanningIn, inside, spanningOut], ids);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("nextCursor").ValueKind);
        Assert.DoesNotContain(before, ids);
        Assert.DoesNotContain(after, ids);
        Assert.DoesNotContain(atEnd, ids);
    }

    [Fact]
    public async Task Range_queries_validate_the_window()
    {
        var (_, _, member, _, spaceId) = await EventsSpace();
        var from = new DateTimeOffset(2027, 3, 1, 0, 0, 0, TimeSpan.Zero);

        var tooLong = await member.Client.GetAsync(EventsUrl(spaceId, $"?from={Iso(from)}&to={Iso(from.AddDays(63))}"));
        var maximum = await member.Client.GetAsync(EventsUrl(spaceId, $"?from={Iso(from)}&to={Iso(from.AddDays(62))}"));
        var inverted = await member.Client.GetAsync(EventsUrl(spaceId, $"?from={Iso(from)}&to={Iso(from.AddDays(-1))}"));

        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
        Assert.Equal(HttpStatusCode.OK, maximum.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, inverted.StatusCode);
    }

    [Fact]
    public async Task Past_events_list_newest_first_with_paging()
    {
        var (owner, _, member, _, spaceId) = await EventsSpace();
        var now = DateTimeOffset.UtcNow;
        var oldest = await Insert(spaceId, owner.Id, now.AddDays(-10));
        var middle = await Insert(spaceId, owner.Id, now.AddDays(-5), now.AddDays(-4));
        var recent = await Insert(spaceId, owner.Id, now.AddDays(-1));
        var running = await Insert(spaceId, owner.Id, now.AddHours(-1), now.AddHours(1));
        var future = await Insert(spaceId, owner.Id, now.AddDays(1));
        var url = EventsUrl(spaceId, $"?order=desc&to={Iso(now)}");

        var all = await ListIds(member, url);
        var first = await Body(await member.Client.GetAsync($"{url}&limit=2"));
        var cursor = first.GetProperty("nextCursor").GetString()!;
        var second = await ListIds(member, $"{url}&limit=2&cursor={Uri.EscapeDataString(cursor)}");

        Assert.Equal([recent, middle, oldest], all);
        Assert.Equal([recent, middle], first.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetGuid()));
        Assert.Equal([oldest], second);
        Assert.DoesNotContain(running, all);
        Assert.DoesNotContain(future, all);
    }

    [Fact]
    public async Task Upcoming_spans_member_spaces_with_events_enabled_only()
    {
        var me = await NewUser();
        var friend = await NewUser();
        var now = DateTimeOffset.UtcNow;
        var first = await CreateSpace(me, name: "First");
        var second = await CreateSpace(friend, name: "Second");
        await JoinSpace(friend, second, me);
        var disabled = await CreateSpace(me, name: "Disabled");
        var foreign = await CreateSpace(friend, name: "Foreign");
        var inFirst = await Insert(first, me.Id, now.AddDays(2));
        var inSecond = await Insert(second, friend.Id, now.AddDays(1));
        var inDisabled = await Insert(disabled, me.Id, now.AddHours(5));
        var inForeign = await Insert(foreign, friend.Id, now.AddHours(6));
        var past = await Insert(first, me.Id, now.AddDays(-2));
        await me.Client.PutAsJsonAsync($"/api/spaces/{disabled}/modules/events", new { enabled = false });

        var response = await me.Client.GetAsync("/api/events/upcoming");
        var items = (await Body(response)).EnumerateArray().ToList();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal([inSecond, inFirst], items.Select(item => item.GetProperty("event").GetProperty("id").GetGuid()));
        Assert.Equal(["Second", "First"], items.Select(item => item.GetProperty("spaceName").GetString()));
        Assert.DoesNotContain(items, item => item.GetProperty("event").GetProperty("id").GetGuid() is var id && (id == inDisabled || id == inForeign || id == past));
        Assert.False(items[0].GetProperty("event").GetProperty("canManage").GetBoolean());
        Assert.True(items[1].GetProperty("event").GetProperty("canManage").GetBoolean());

        var limited = await Body(await me.Client.GetAsync("/api/events/upcoming?limit=1"));
        Assert.Single(limited.EnumerateArray());
    }
}
