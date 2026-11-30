using System.Net;
using System.Net.Http.Json;

namespace Framily.Api.Tests;

public sealed class MemoriesUploadTests : MemoriesTestBase
{
    private const long Mb = 1024 * 1024;

    private static Task<HttpResponseMessage> UploadUrl(TestUser user, Guid spaceId, string contentType, long sizeBytes, string? purpose) =>
        user.Client.PostAsJsonAsync($"/api/spaces/{spaceId}/media/upload-url", new { contentType, sizeBytes, purpose });

    [Fact]
    public async Task Upload_url_purposes_have_their_own_rules()
    {
        var (_, _, member, _, spaceId) = await MemorySpace();

        Assert.Equal(HttpStatusCode.BadRequest, (await UploadUrl(member, spaceId, "video/mp4", 1000, null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await UploadUrl(member, spaceId, "video/mp4", 1000, "post")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await UploadUrl(member, spaceId, "image/png", 16 * Mb, "post")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await UploadUrl(member, spaceId, "image/png", 15 * Mb, "post")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await UploadUrl(member, spaceId, "image/png", 100, "nonsense")).StatusCode);

        foreach (var type in new[] { "image/jpeg", "image/png", "image/webp", "image/heic" })
        {
            Assert.Equal(HttpStatusCode.OK, (await UploadUrl(member, spaceId, type, 15 * Mb, "memory")).StatusCode);
        }

        foreach (var type in new[] { "video/mp4", "video/quicktime", "video/webm" })
        {
            Assert.Equal(HttpStatusCode.OK, (await UploadUrl(member, spaceId, type, 500 * Mb, "memory")).StatusCode);
        }

        Assert.Equal(HttpStatusCode.BadRequest, (await UploadUrl(member, spaceId, "image/jpeg", 15 * Mb + 1, "memory")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await UploadUrl(member, spaceId, "video/mp4", 500 * Mb + 1, "memory")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await UploadUrl(member, spaceId, "video/mp4", 0, "memory")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await UploadUrl(member, spaceId, "application/pdf", 100, "memory")).StatusCode);
    }

    [Fact]
    public async Task Thumbnails_are_small_jpeg_or_webp_images()
    {
        var (_, _, member, _, spaceId) = await MemorySpace();

        Assert.Equal(HttpStatusCode.OK, (await UploadUrl(member, spaceId, "image/jpeg", Mb, "memory-thumbnail")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await UploadUrl(member, spaceId, "image/webp", 10, "memory-thumbnail")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await UploadUrl(member, spaceId, "image/jpeg", Mb + 1, "memory-thumbnail")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await UploadUrl(member, spaceId, "image/png", 100, "memory-thumbnail")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await UploadUrl(member, spaceId, "video/mp4", 100, "memory-thumbnail")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await UploadUrl(member, spaceId, "image/jpeg", 0, "memory-thumbnail")).StatusCode);
    }

    [Fact]
    public async Task Upload_url_keeps_the_per_user_key_prefix_and_blocks_outsiders()
    {
        var (_, _, member, _, spaceId) = await MemorySpace();
        var outsider = await NewUser();

        var ok = await Body(await UploadUrl(member, spaceId, "video/mp4", 1000, "memory"));

        Assert.StartsWith($"spaces/{spaceId}/{member.Id}/", ok.GetProperty("key").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await UploadUrl(outsider, spaceId, "video/mp4", 1000, "memory")).StatusCode);
    }

    [Fact]
    public async Task Registering_media_returns_the_full_view()
    {
        var (_, _, member, _, spaceId) = await MemorySpace();
        var taken = new DateTimeOffset(2024, 7, 14, 10, 30, 0, TimeSpan.Zero);

        var image = await AddMedia(member, spaceId, taken, caption: "  Beach day  ", thumbnail: true);
        var video = await AddMedia(member, spaceId, taken.AddDays(1), video: true);

        Assert.Equal("Image", image.GetProperty("kind").GetString());
        Assert.Equal("Beach day", image.GetProperty("caption").GetString());
        Assert.Equal(taken, image.GetProperty("takenAt").GetDateTimeOffset());
        Assert.Equal(member.Id, image.GetProperty("uploadedBy").GetProperty("userId").GetGuid());
        Assert.True(image.GetProperty("canManage").GetBoolean());
        Assert.Contains("download/spaces/", image.GetProperty("url").GetString());
        Assert.Contains("ttl=900", image.GetProperty("url").GetString());
        Assert.Contains("download/spaces/", image.GetProperty("thumbnailUrl").GetString());
        Assert.Equal(800, image.GetProperty("width").GetInt32());
        Assert.Equal("Video", video.GetProperty("kind").GetString());
        Assert.Equal(12.5, video.GetProperty("durationSeconds").GetDouble());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, video.GetProperty("thumbnailUrl").ValueKind);
        Assert.True(await AuditContains("memory.media_added", spaceId));

        var fetched = await GetOk(member, MemUrl(spaceId, $"/media/{image.GetProperty("id").GetGuid()}"));
        Assert.Equal("Beach day", fetched.GetProperty("caption").GetString());
    }

    [Fact]
    public async Task Registering_media_validates_keys()
    {
        var (owner, _, member, other, spaceId) = await MemorySpace();
        var key = await UploadKey(member, spaceId);
        var thumb = await UploadKey(member, spaceId, "memory-thumbnail", "image/jpeg", 100);
        var missing = await UploadKey(member, spaceId, putObject: false);
        var othersKey = await UploadKey(other, spaceId);
        var secondSpace = await CreateSpace(owner, name: "Elsewhere");
        var foreignSpaceKey = await UploadKey(owner, secondSpace);

        async Task<(HttpStatusCode Status, string? Field)> Try(string? k, string? t = null)
        {
            var response = await PostMedia(member, spaceId, new() { ["key"] = k, ["thumbnailKey"] = t, ["contentType"] = "image/jpeg", ["sizeBytes"] = 100 });
            if (response.StatusCode == HttpStatusCode.BadRequest)
            {
                var errors = (await Body(response)).GetProperty("errors");
                return (response.StatusCode, errors.EnumerateObject().First().Name);
            }

            return (response.StatusCode, null);
        }

        Assert.Equal((HttpStatusCode.BadRequest, "key"), await Try(null));
        Assert.Equal((HttpStatusCode.BadRequest, "key"), await Try("spaces/x/y/z"));
        Assert.Equal((HttpStatusCode.BadRequest, "key"), await Try(othersKey));
        Assert.Equal((HttpStatusCode.BadRequest, "key"), await Try(foreignSpaceKey));
        Assert.Equal((HttpStatusCode.BadRequest, "key"), await Try(missing));
        Assert.Equal((HttpStatusCode.BadRequest, "thumbnailKey"), await Try(key, key));
        Assert.Equal((HttpStatusCode.BadRequest, "thumbnailKey"), await Try(key, othersKey));
        Assert.Equal((HttpStatusCode.BadRequest, "thumbnailKey"), await Try(key, $"spaces/{spaceId}/{member.Id}/{Guid.NewGuid():N}"));
        Assert.Equal((HttpStatusCode.Created, null), await Try(key, thumb));
        Assert.Equal((HttpStatusCode.BadRequest, "key"), await Try(key));
        Assert.Equal((HttpStatusCode.BadRequest, "key"), await Try(thumb));
    }

    [Fact]
    public async Task Registering_media_validates_the_other_fields()
    {
        var (owner, _, member, _, spaceId) = await MemorySpace();
        var secondSpace = await CreateSpace(owner, name: "Elsewhere");
        var foreignAlbum = await CreateAlbumId(owner, secondSpace);
        var now = DateTimeOffset.UtcNow;

        async Task<(HttpStatusCode Status, string? Field)> Try(Action<Dictionary<string, object?>> change, string contentType = "image/jpeg")
        {
            var body = new Dictionary<string, object?> { ["key"] = await UploadKey(member, spaceId, contentType: contentType), ["contentType"] = contentType, ["sizeBytes"] = 100 };
            change(body);
            var response = await PostMedia(member, spaceId, body);
            return response.StatusCode == HttpStatusCode.BadRequest
                ? (response.StatusCode, (await Body(response)).GetProperty("errors").EnumerateObject().First().Name)
                : (response.StatusCode, null);
        }

        Assert.Equal((HttpStatusCode.BadRequest, "contentType"), await Try(b => b["contentType"] = "application/pdf"));
        Assert.Equal((HttpStatusCode.BadRequest, "contentType"), await Try(b => b["contentType"] = null));
        Assert.Equal((HttpStatusCode.BadRequest, "sizeBytes"), await Try(b => b["sizeBytes"] = 0));
        Assert.Equal((HttpStatusCode.BadRequest, "sizeBytes"), await Try(b => b["sizeBytes"] = 15 * Mb + 1));
        Assert.Equal((HttpStatusCode.BadRequest, "sizeBytes"), await Try(b => b["sizeBytes"] = null));
        Assert.Equal((HttpStatusCode.Created, null), await Try(b => b["sizeBytes"] = 20 * Mb, "video/mp4"));
        Assert.Equal((HttpStatusCode.BadRequest, "sizeBytes"), await Try(b => b["sizeBytes"] = 500 * Mb + 1, "video/mp4"));
        Assert.Equal((HttpStatusCode.BadRequest, "caption"), await Try(b => b["caption"] = new string('x', 501)));
        Assert.Equal((HttpStatusCode.Created, null), await Try(b => b["caption"] = new string('x', 500)));
        Assert.Equal((HttpStatusCode.BadRequest, "takenAt"), await Try(b => b["takenAt"] = now.AddDays(2)));
        Assert.Equal((HttpStatusCode.BadRequest, "takenAt"), await Try(b => b["takenAt"] = new DateTimeOffset(1899, 12, 31, 0, 0, 0, TimeSpan.Zero)));
        Assert.Equal((HttpStatusCode.Created, null), await Try(b => b["takenAt"] = now.AddHours(20)));
        Assert.Equal((HttpStatusCode.Created, null), await Try(b => b["takenAt"] = new DateTimeOffset(1900, 1, 1, 0, 0, 0, TimeSpan.Zero)));
        Assert.Equal((HttpStatusCode.BadRequest, "albumId"), await Try(b => b["albumId"] = foreignAlbum));
        Assert.Equal((HttpStatusCode.BadRequest, "albumId"), await Try(b => b["albumId"] = Guid.NewGuid()));
        Assert.Equal((HttpStatusCode.BadRequest, "width"), await Try(b => b["width"] = 0));
        Assert.Equal((HttpStatusCode.BadRequest, "width"), await Try(b => b["width"] = 20001));
        Assert.Equal((HttpStatusCode.BadRequest, "height"), await Try(b => b["height"] = 0));
        Assert.Equal((HttpStatusCode.Created, null), await Try(b => { b["width"] = 20000; b["height"] = 1; }));
        Assert.Equal((HttpStatusCode.BadRequest, "durationSeconds"), await Try(b => b["durationSeconds"] = 5));
        Assert.Equal((HttpStatusCode.BadRequest, "durationSeconds"), await Try(b => b["durationSeconds"] = 86401, "video/webm"));
        Assert.Equal((HttpStatusCode.BadRequest, "durationSeconds"), await Try(b => b["durationSeconds"] = -1, "video/webm"));
        Assert.Equal((HttpStatusCode.Created, null), await Try(b => b["durationSeconds"] = 86400, "video/webm"));
    }

    [Fact]
    public async Task Keys_cannot_be_shared_with_posts_or_event_covers()
    {
        var (_, _, member, _, spaceId) = await MemorySpace();
        var postKey = await UploadKey(member, spaceId, "post");
        var coverKey = await UploadKey(member, spaceId, "post");
        var memoryKey = await UploadKey(member, spaceId);
        var post = await member.Client.PostAsJsonAsync($"/api/spaces/{spaceId}/feed/posts", new { text = "hi", imageKeys = new[] { postKey } });
        Assert.Equal(HttpStatusCode.Created, post.StatusCode);
        var created = await member.Client.PostAsJsonAsync(
            $"/api/spaces/{spaceId}/events",
            new { title = "Party", startsAt = DateTimeOffset.UtcNow.AddDays(2), timeZone = "Europe/Brussels", coverImageKey = coverKey });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        Assert.Equal(HttpStatusCode.BadRequest, (await PostMedia(member, spaceId, new() { ["key"] = postKey, ["contentType"] = "image/jpeg", ["sizeBytes"] = 10 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostMedia(member, spaceId, new() { ["key"] = coverKey, ["contentType"] = "image/jpeg", ["sizeBytes"] = 10 })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await PostMedia(member, spaceId, new() { ["key"] = memoryKey, ["contentType"] = "image/jpeg", ["sizeBytes"] = 10 })).StatusCode);

        var reuse = await member.Client.PostAsJsonAsync($"/api/spaces/{spaceId}/feed/posts", new { text = "again", imageKeys = new[] { memoryKey } });
        Assert.Equal(HttpStatusCode.BadRequest, reuse.StatusCode);
    }
}
