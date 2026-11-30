using System.Net;
using Framily.Api.Modules.Notifications;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Tests;

public sealed class NotificationsApiTests : NotificationsTestBase
{
    [Fact]
    public async Task Every_endpoint_requires_a_signed_in_user()
    {
        var client = NewClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/notifications")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/notifications/unread-count")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync("/api/notifications/read-all", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync($"/api/notifications/{Guid.NewGuid()}/read", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.DeleteAsync($"/api/notifications/{Guid.NewGuid()}")).StatusCode);
    }

    [Fact]
    public async Task The_list_is_newest_first_and_paginates_across_pages_without_gaps_or_repeats()
    {
        var user = await NewUser();
        var ids = new List<Guid>();
        for (var index = 0; index < 5; index++)
        {
            ids.Add(await Seed(user.Id, createdAt: Noon.AddMinutes(index)));
        }

        var tieA = await Seed(user.Id, createdAt: Noon.AddMinutes(2));
        ids.Add(tieA);

        var first = await ListPage(user, "?limit=4");
        Assert.Equal(4, PageIds(first).Count);
        var cursor = first.GetProperty("nextCursor").GetString();
        Assert.NotNull(cursor);
        var second = await ListPage(user, $"?limit=4&cursor={Uri.EscapeDataString(cursor!)}");
        Assert.Equal(2, PageIds(second).Count);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, second.GetProperty("nextCursor").ValueKind);

        var all = PageIds(first).Concat(PageIds(second)).ToList();
        Assert.Equal(6, all.Distinct().Count());
        Assert.Equal(ids.Order(), all.Order());
        Assert.Equal(ids[4], all[0]);
        Assert.Equal(ids[0], all[^1]);

        var times = await WithDb(db => db.Notifications.AsNoTracking().Where(row => row.UserId == user.Id).ToDictionaryAsync(row => row.Id, row => row.CreatedAt));
        Assert.Equal(all.Select(id => times[id]).OrderByDescending(time => time), all.Select(id => times[id]));
    }

    [Fact]
    public async Task Limit_defaults_to_twenty_and_is_capped_at_fifty()
    {
        var user = await NewUser();
        for (var index = 0; index < 55; index++)
        {
            await Seed(user.Id, createdAt: Noon.AddSeconds(index));
        }

        Assert.Equal(20, PageIds(await ListPage(user)).Count);
        Assert.Equal(50, PageIds(await ListPage(user, "?limit=500")).Count);
        Assert.Single(PageIds(await ListPage(user, "?limit=0")));
    }

    [Fact]
    public async Task An_invalid_cursor_is_a_validation_error()
    {
        var user = await NewUser();
        Assert.Equal(HttpStatusCode.BadRequest, (await user.Client.GetAsync("/api/notifications?cursor=nonsense")).StatusCode);
    }

    [Fact]
    public async Task Items_carry_the_payload_and_the_space_name_from_the_join()
    {
        var owner = await NewUser();
        var spaceId = await CreateSpace(owner, name: "Real name");
        var id = await Seed(owner.Id, "event.updated", spaceId, payload: "{\"eventId\":\"abc\",\"spaceName\":\"Name at the time\"}");
        var general = await Seed(owner.Id, "event.invited", null, Noon);

        var items = (await ListPage(owner)).GetProperty("items").EnumerateArray().ToDictionary(item => item.GetProperty("id").GetGuid());
        var item = items[id];
        Assert.Equal("event.updated", item.GetProperty("type").GetString());
        Assert.Equal(spaceId, item.GetProperty("spaceId").GetGuid());
        Assert.Equal("Real name", item.GetProperty("spaceName").GetString());
        Assert.Equal("Name at the time", item.GetProperty("payload").GetProperty("spaceName").GetString());
        Assert.Equal("abc", item.GetProperty("payload").GetProperty("eventId").GetString());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, item.GetProperty("readAt").ValueKind);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, items[general].GetProperty("spaceName").ValueKind);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, items[general].GetProperty("spaceId").ValueKind);
    }

    [Fact]
    public async Task The_unread_filter_and_count_only_cover_unread_items()
    {
        var user = await NewUser();
        var unread1 = await Seed(user.Id, createdAt: Noon);
        var unread2 = await Seed(user.Id, createdAt: Noon.AddMinutes(1));
        await Seed(user.Id, createdAt: Noon.AddMinutes(2), readAt: Noon.AddMinutes(3));

        Assert.Equal(2, await UnreadCount(user));
        Assert.Equal(new[] { unread2, unread1 }, PageIds(await ListPage(user, "?unread=true")));
        Assert.Equal(3, PageIds(await ListPage(user, "?unread=false")).Count);
        Assert.Equal(3, PageIds(await ListPage(user)).Count);
    }

    [Fact]
    public async Task The_unread_count_is_the_real_count_even_beyond_ninety_nine()
    {
        var user = await NewUser();
        for (var index = 0; index < 101; index++)
        {
            await Seed(user.Id);
        }

        Assert.Equal(101, await UnreadCount(user));
    }

    [Fact]
    public async Task Reading_is_idempotent_and_stamps_read_at_once()
    {
        var user = await NewUser();
        var id = await Seed(user.Id);

        Assert.Equal(HttpStatusCode.NoContent, (await user.Client.PostAsync($"/api/notifications/{id}/read", null)).StatusCode);
        var firstRead = (await Row(id)).ReadAt;
        Assert.NotNull(firstRead);
        await Task.Delay(20);
        Assert.Equal(HttpStatusCode.NoContent, (await user.Client.PostAsync($"/api/notifications/{id}/read", null)).StatusCode);

        Assert.Equal(firstRead, (await Row(id)).ReadAt);
        Assert.Equal(0, await UnreadCount(user));
    }

    [Fact]
    public async Task Unknown_ids_answer_404_with_a_code()
    {
        var user = await NewUser();
        var read = await user.Client.PostAsync($"/api/notifications/{Guid.NewGuid()}/read", null);
        Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
        Assert.Equal("not_found", await ErrorCode(read));
        Assert.Equal(HttpStatusCode.NotFound, (await user.Client.DeleteAsync($"/api/notifications/{Guid.NewGuid()}")).StatusCode);
    }

    [Fact]
    public async Task Read_all_marks_only_the_callers_notifications()
    {
        var user = await NewUser();
        var other = await NewUser();
        var alreadyRead = Noon.AddHours(1);
        var old = await Seed(user.Id, readAt: alreadyRead);
        await Seed(user.Id);
        await Seed(user.Id);
        var theirs = await Seed(other.Id);

        Assert.Equal(HttpStatusCode.NoContent, (await user.Client.PostAsync("/api/notifications/read-all", null)).StatusCode);

        Assert.Equal(0, await UnreadCount(user));
        Assert.Equal(1, await UnreadCount(other));
        Assert.Null((await Row(theirs)).ReadAt);
        Assert.Equal(alreadyRead, (await Row(old)).ReadAt);
        Assert.Equal(HttpStatusCode.NoContent, (await user.Client.PostAsync("/api/notifications/read-all", null)).StatusCode);
    }

    [Fact]
    public async Task Dismissing_removes_the_notification_and_a_second_dismissal_is_404()
    {
        var user = await NewUser();
        var id = await Seed(user.Id);
        var keep = await Seed(user.Id);

        Assert.Equal(HttpStatusCode.NoContent, (await user.Client.DeleteAsync($"/api/notifications/{id}")).StatusCode);

        Assert.Equal(new[] { keep }, PageIds(await ListPage(user)));
        Assert.Equal(HttpStatusCode.NotFound, (await user.Client.DeleteAsync($"/api/notifications/{id}")).StatusCode);
    }

    [Fact]
    public async Task Another_users_notification_is_a_404_and_stays_untouched()
    {
        var owner = await NewUser();
        var intruder = await NewUser();
        var id = await Seed(owner.Id);

        Assert.Equal(HttpStatusCode.NotFound, (await intruder.Client.PostAsync($"/api/notifications/{id}/read", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await intruder.Client.DeleteAsync($"/api/notifications/{id}")).StatusCode);

        Assert.Empty(PageIds(await ListPage(intruder)));
        Assert.Equal(0, await UnreadCount(intruder));
        var row = await Row(id);
        Assert.Null(row.ReadAt);
    }

    [Fact]
    public async Task Notifications_of_a_space_the_user_left_are_hidden_everywhere()
    {
        var owner = await NewUser();
        var member = await NewUser();
        var spaceId = await CreateSpace(owner, name: "Secret place");
        await JoinSpace(owner, spaceId, member);
        var inSpace = await Seed(member.Id, "event.invited", spaceId);
        var general = await Seed(member.Id, "event.invited", null, Noon, payload: "{}");
        Assert.Equal(2, PageIds(await ListPage(member)).Count);

        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.DeleteAsync($"/api/spaces/{spaceId}/members/{member.Id}")).StatusCode);

        var page = await ListPage(member);
        Assert.Equal(new[] { general }, PageIds(page));
        Assert.DoesNotContain("Secret place", page.GetRawText());
        Assert.DoesNotContain("Payload space", page.GetRawText());
        Assert.Equal(1, await UnreadCount(member));
        Assert.Empty(PageIds(await ListPage(member, "?unread=true")).Except([general]));
        Assert.Equal(HttpStatusCode.NotFound, (await member.Client.PostAsync($"/api/notifications/{inSpace}/read", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await member.Client.DeleteAsync($"/api/notifications/{inSpace}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await member.Client.PostAsync("/api/notifications/read-all", null)).StatusCode);
        Assert.Null((await Row(inSpace)).ReadAt);
    }

    [Fact]
    public async Task Retention_deletes_read_items_after_90_days_and_everything_after_180_days()
    {
        var user = await NewUser();
        var now = Noon.AddDays(400);
        var freshUnread = await Seed(user.Id, createdAt: now.AddDays(-1));
        var oldUnread = await Seed(user.Id, createdAt: now.AddDays(-100));
        var oldRead = await Seed(user.Id, createdAt: now.AddDays(-100), readAt: now.AddDays(-99));
        var recentRead = await Seed(user.Id, createdAt: now.AddDays(-60), readAt: now.AddDays(-59));
        var ancientUnread = await Seed(user.Id, createdAt: now.AddDays(-181));
        var justInside = await Seed(user.Id, createdAt: now.AddDays(-179));

        var purged = await WithDb(db => new NotificationRetentionService(db, new FixedTimeProvider(now)).PurgeAsync(CancellationToken.None));

        Assert.Equal(2, purged);
        var left = await WithDb(db => db.Notifications.Select(row => row.Id).ToListAsync());
        Assert.Equal(new[] { freshUnread, oldUnread, recentRead, justInside }.Order(), left.Order());
        Assert.DoesNotContain(oldRead, left);
        Assert.DoesNotContain(ancientUnread, left);
    }
}
