using System.Net;
using System.Text.Json;
using Framily.Api.Shared.Notifications;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Tests;

public abstract class NotificationsTestBase : FeedTestBase
{
    protected static readonly DateTimeOffset Noon = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    protected Task<Guid> Seed(
        Guid userId, string type = "event.invited", Guid? spaceId = null, DateTimeOffset? createdAt = null, DateTimeOffset? readAt = null, string? payload = null) =>
        WithDb(async db =>
        {
            var row = new Notification
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                Type = type,
                SpaceId = spaceId,
                PayloadJson = payload ?? "{\"title\":\"Barbecue\",\"spaceName\":\"Payload space\"}",
                CreatedAt = createdAt ?? DateTimeOffset.UtcNow,
                ReadAt = readAt,
            };
            db.Notifications.Add(row);
            await db.SaveChangesAsync();
            return row.Id;
        });

    protected Task<int> ClearNotifications() => WithDb(db => db.Notifications.ExecuteDeleteAsync());

    protected Task<List<Notification>> Rows(string type, Guid? userId = null) =>
        WithDb(db => db.Notifications.AsNoTracking().Where(row => row.Type == type && (userId == null || row.UserId == userId)).OrderBy(row => row.CreatedAt).ToListAsync());

    protected Task<Notification> Row(Guid id) => WithDb(db => db.Notifications.AsNoTracking().FirstAsync(row => row.Id == id));

    protected static async Task<JsonElement> ListPage(TestUser user, string query = "")
    {
        var response = await user.Client.GetAsync($"/api/notifications{query}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await Body(response);
    }

    protected static List<Guid> PageIds(JsonElement page) =>
        page.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetGuid()).ToList();

    protected static async Task<int> UnreadCount(TestUser user)
    {
        var response = await user.Client.GetAsync("/api/notifications/unread-count");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await Body(response)).GetProperty("count").GetInt32();
    }
}
