using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Framily.Api.Shared.Notifications;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Tests;

public abstract class MemoriesTestBase : SpacesTestBase
{
    protected static string MemUrl(Guid spaceId, string path = "") => $"/api/spaces/{spaceId}/memories{path}";

    protected async Task<(TestUser Owner, TestUser Admin, TestUser Member, TestUser Other, Guid SpaceId)> MemorySpace()
    {
        var owner = await NewUser();
        var admin = await NewUser();
        var member = await NewUser();
        var other = await NewUser();
        var spaceId = await CreateSpace(owner, name: "Family album");
        await JoinSpace(owner, spaceId, admin, "Admin");
        await JoinSpace(owner, spaceId, member);
        await JoinSpace(owner, spaceId, other);
        return (owner, admin, member, other, spaceId);
    }

    protected async Task<string> UploadKey(TestUser user, Guid spaceId, string purpose = "memory", string contentType = "image/jpeg", long sizeBytes = 2048, bool putObject = true)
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

    protected Task<List<Notification>> Notifications(string type, Guid? userId = null) =>
        WithDb(db => db.Notifications.AsNoTracking().Where(row => row.Type == type && (userId == null || row.UserId == userId)).ToListAsync());

    protected static Task<HttpResponseMessage> PostMedia(TestUser user, Guid spaceId, Dictionary<string, object?> body) =>
        user.Client.PostAsJsonAsync(MemUrl(spaceId, "/media"), body);

    protected async Task<JsonElement> AddMedia(
        TestUser user,
        Guid spaceId,
        DateTimeOffset? takenAt = null,
        Guid? albumId = null,
        string? caption = null,
        bool video = false,
        bool thumbnail = false)
    {
        var key = await UploadKey(user, spaceId, contentType: video ? "video/mp4" : "image/jpeg");
        var body = new Dictionary<string, object?>
        {
            ["key"] = key,
            ["contentType"] = video ? "video/mp4" : "image/jpeg",
            ["sizeBytes"] = 2048,
            ["caption"] = caption,
            ["takenAt"] = takenAt,
            ["albumId"] = albumId,
            ["width"] = 800,
            ["height"] = 600,
        };
        if (video)
        {
            body["durationSeconds"] = 12.5;
        }

        if (thumbnail)
        {
            body["thumbnailKey"] = await UploadKey(user, spaceId, "memory-thumbnail", "image/jpeg", 500);
        }

        var response = await PostMedia(user, spaceId, body);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await Body(response);
    }

    protected async Task<Guid> AddMediaId(TestUser user, Guid spaceId, DateTimeOffset? takenAt = null, Guid? albumId = null) =>
        (await AddMedia(user, spaceId, takenAt, albumId)).GetProperty("id").GetGuid();

    protected static async Task<JsonElement> CreateAlbum(TestUser user, Guid spaceId, string title = "Summer", string? description = null)
    {
        var response = await user.Client.PostAsJsonAsync(MemUrl(spaceId, "/albums"), new { title, description });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await Body(response);
    }

    protected static async Task<Guid> CreateAlbumId(TestUser user, Guid spaceId, string title = "Summer") =>
        (await CreateAlbum(user, spaceId, title)).GetProperty("id").GetGuid();

    protected static Task<HttpResponseMessage> PutRaw(TestUser user, string url, string json) =>
        user.Client.PutAsync(url, new StringContent(json, Encoding.UTF8, "application/json"));

    protected static async Task<JsonElement> GetOk(TestUser user, string url)
    {
        var response = await user.Client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await Body(response);
    }

    protected static async Task<List<Guid>> PageIds(TestUser user, string url)
    {
        var page = await GetOk(user, url);
        return page.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetGuid()).ToList();
    }

    protected static async Task<List<Guid>> AllIds(TestUser user, string url, int limit)
    {
        var ids = new List<Guid>();
        string? cursor = null;
        var separator = url.Contains('?') ? "&" : "?";
        do
        {
            var page = await GetOk(user, $"{url}{separator}limit={limit}" + (cursor is null ? "" : $"&cursor={Uri.EscapeDataString(cursor)}"));
            ids.AddRange(page.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetGuid()));
            cursor = page.GetProperty("nextCursor").GetString();
        }
        while (cursor is not null);

        return ids;
    }
}
