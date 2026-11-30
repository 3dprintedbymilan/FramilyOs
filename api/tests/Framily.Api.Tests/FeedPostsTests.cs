using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Framily.Api.Tests;

public sealed class FeedPostsTests : FeedTestBase
{
    [Fact]
    public async Task Text_post_is_created_and_returned()
    {
        var (_, _, member, _, spaceId) = await FeedSpace();

        var post = await CreatePost(member, spaceId, "  Hello family  ");

        Assert.Equal("Hello family", post.GetProperty("text").GetString());
        Assert.Equal(member.Id, post.GetProperty("author").GetProperty("userId").GetGuid());
        Assert.Equal(0, post.GetProperty("images").GetArrayLength());
        Assert.Equal(0, post.GetProperty("commentCount").GetInt32());
        Assert.Equal(JsonValueKind.Null, post.GetProperty("editedAt").ValueKind);
        Assert.True(await AuditContains("feed.post_created", spaceId));
        var fetched = await member.Client.GetFromJsonAsync<JsonElement>(FeedUrl(spaceId, $"/posts/{post.GetProperty("id").GetGuid()}"));
        Assert.Equal("Hello family", fetched.GetProperty("text").GetString());
    }

    [Fact]
    public async Task Image_only_and_text_with_images_posts_work_and_urls_are_presigned()
    {
        var (_, _, member, _, spaceId) = await FeedSpace();
        var first = await UploadImage(member, spaceId);
        var second = await UploadImage(member, spaceId);

        var imageOnly = await CreatePost(member, spaceId, null, [first]);
        var both = await CreatePost(member, spaceId, "with text", [second]);

        var images = imageOnly.GetProperty("images");
        Assert.Equal(1, images.GetArrayLength());
        Assert.Equal(first, images[0].GetProperty("key").GetString());
        Assert.Contains(first, images[0].GetProperty("url").GetString());
        Assert.Equal("", imageOnly.GetProperty("text").GetString());
        Assert.Equal("with text", both.GetProperty("text").GetString());
    }

    [Fact]
    public async Task Upload_url_returns_headers_and_validates_input()
    {
        var (_, _, member, _, spaceId) = await FeedSpace();
        var url = $"/api/spaces/{spaceId}/media/upload-url";

        var ok = await Body(await member.Client.PostAsJsonAsync(url, new { contentType = "image/png", sizeBytes = 100 }));
        Assert.StartsWith($"spaces/{spaceId}/{member.Id}/", ok.GetProperty("key").GetString());
        Assert.Equal("1", ok.GetProperty("headers").GetProperty("x-test").GetString());

        Assert.Equal(HttpStatusCode.BadRequest, (await member.Client.PostAsJsonAsync(url, new { contentType = "video/mp4", sizeBytes = 100 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await member.Client.PostAsJsonAsync(url, new { contentType = "image/png", sizeBytes = 16 * 1024 * 1024 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await member.Client.PostAsJsonAsync(url, new { contentType = "image/png", sizeBytes = 0 })).StatusCode);
    }

    [Fact]
    public async Task Upload_url_is_available_without_the_feed_module_but_not_to_outsiders()
    {
        var (owner, _, _, _, spaceId) = await FeedSpace();
        var outsider = await NewUser();
        await owner.Client.PutAsJsonAsync($"/api/spaces/{spaceId}/modules/feed", new { enabled = false });

        var member = await owner.Client.PostAsJsonAsync($"/api/spaces/{spaceId}/media/upload-url", new { contentType = "image/png", sizeBytes = 100 });
        var stranger = await outsider.Client.PostAsJsonAsync($"/api/spaces/{spaceId}/media/upload-url", new { contentType = "image/png", sizeBytes = 100 });

        Assert.Equal(HttpStatusCode.OK, member.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, stranger.StatusCode);
    }

    [Fact]
    public async Task Post_validation_rejects_bad_input()
    {
        var (_, _, member, other, spaceId) = await FeedSpace();
        var url = FeedUrl(spaceId, "/posts");
        var mine = await UploadImage(member, spaceId);
        var foreign = await UploadImage(other, spaceId);
        var missing = await UploadImage(member, spaceId, putObject: false);
        var five = new List<string>();
        for (var i = 0; i < 5; i++)
        {
            five.Add(await UploadImage(member, spaceId));
        }

        async Task<HttpResponseMessage> Send(object body) => await member.Client.PostAsJsonAsync(url, body);

        Assert.Equal(HttpStatusCode.BadRequest, (await Send(new { text = "   " })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(new { })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(new { text = new string('a', 2001) })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(new { imageKeys = five })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(new { imageKeys = new[] { foreign } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(new { imageKeys = new[] { missing } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(new { imageKeys = new[] { "avatars/x/y" } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(new { imageKeys = new[] { mine, mine } })).StatusCode);
        var errors = (await Body(await Send(new { text = new string('a', 2001) }))).GetProperty("errors");
        Assert.True(errors.TryGetProperty("text", out _));
        Assert.Equal(HttpStatusCode.Created, (await Send(new { text = new string('a', 2000) })).StatusCode);

        await CreatePost(member, spaceId, null, [mine]);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(new { imageKeys = new[] { mine } })).StatusCode);
    }

    [Fact]
    public async Task Cursor_pagination_walks_all_posts_newest_first_without_duplicates()
    {
        var (_, _, member, _, spaceId) = await FeedSpace();
        var created = new List<Guid>();
        for (var i = 0; i < 7; i++)
        {
            created.Add((await CreatePost(member, spaceId, $"post {i}")).GetProperty("id").GetGuid());
        }

        var seen = new List<Guid>();
        string? cursor = null;
        var pages = 0;
        do
        {
            var url = FeedUrl(spaceId, $"/posts?limit=3{(cursor is null ? "" : $"&cursor={Uri.EscapeDataString(cursor)}")}");
            var page = await member.Client.GetFromJsonAsync<JsonElement>(url);
            seen.AddRange(page.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetGuid()));
            cursor = page.GetProperty("nextCursor").GetString();
            pages++;
        }
        while (cursor is not null);

        Assert.Equal(3, pages);
        created.Reverse();
        Assert.Equal(created, seen);

        var defaults = await member.Client.GetFromJsonAsync<JsonElement>(FeedUrl(spaceId, "/posts"));
        Assert.Equal(7, defaults.GetProperty("items").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, defaults.GetProperty("nextCursor").ValueKind);
        Assert.Equal(HttpStatusCode.BadRequest, (await member.Client.GetAsync(FeedUrl(spaceId, "/posts?cursor=garbage"))).StatusCode);
        var capped = await member.Client.GetFromJsonAsync<JsonElement>(FeedUrl(spaceId, "/posts?limit=1000"));
        Assert.Equal(7, capped.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task Only_the_author_can_edit_a_post()
    {
        var (owner, admin, member, other, spaceId) = await FeedSpace();
        var postId = (await CreatePost(member, spaceId, "first")).GetProperty("id").GetGuid();
        var url = FeedUrl(spaceId, $"/posts/{postId}");

        foreach (var stranger in new[] { admin, owner, other })
        {
            var denied = await stranger.Client.PutAsJsonAsync(url, new { text = "hacked" });
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            Assert.Equal("forbidden", await ErrorCode(denied));
        }

        var edited = await member.Client.PutAsJsonAsync(url, new { text = "second" });
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        var body = await Body(edited);
        Assert.Equal("second", body.GetProperty("text").GetString());
        Assert.NotEqual(JsonValueKind.Null, body.GetProperty("editedAt").ValueKind);
        Assert.Equal(HttpStatusCode.BadRequest, (await member.Client.PutAsJsonAsync(url, new { text = " " })).StatusCode);
        Assert.True(await AuditContains("feed.post_edited", spaceId));
    }

    [Fact]
    public async Task Author_deletes_post_removes_images_and_hides_it()
    {
        var (_, _, member, _, spaceId) = await FeedSpace();
        var key = await UploadImage(member, spaceId);
        var postId = (await CreatePost(member, spaceId, "bye", [key])).GetProperty("id").GetGuid();
        Assert.True(Factory.Storage.Contains(key));

        var response = await member.Client.DeleteAsync(FeedUrl(spaceId, $"/posts/{postId}"));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.False(Factory.Storage.Contains(key));
        Assert.Equal(HttpStatusCode.NotFound, (await member.Client.GetAsync(FeedUrl(spaceId, $"/posts/{postId}"))).StatusCode);
        var page = await member.Client.GetFromJsonAsync<JsonElement>(FeedUrl(spaceId, "/posts"));
        Assert.Equal(0, page.GetProperty("items").GetArrayLength());
        Assert.Equal(HttpStatusCode.NotFound, (await member.Client.DeleteAsync(FeedUrl(spaceId, $"/posts/{postId}"))).StatusCode);
        Assert.True(await AuditContains("feed.post_deleted", spaceId));
        var row = await WithDb(db => db.Posts.FindAsync(postId).AsTask());
        Assert.NotNull(row!.DeletedAt);
    }

    [Fact]
    public async Task Admin_and_owner_can_moderate_but_other_members_cannot()
    {
        var (owner, admin, member, other, spaceId) = await FeedSpace();
        var first = (await CreatePost(member, spaceId)).GetProperty("id").GetGuid();
        var second = (await CreatePost(member, spaceId)).GetProperty("id").GetGuid();
        var third = (await CreatePost(member, spaceId)).GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.Forbidden, (await other.Client.DeleteAsync(FeedUrl(spaceId, $"/posts/{first}"))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.Client.DeleteAsync(FeedUrl(spaceId, $"/posts/{first}"))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.DeleteAsync(FeedUrl(spaceId, $"/posts/{second}"))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await member.Client.DeleteAsync(FeedUrl(spaceId, $"/posts/{third}"))).StatusCode);
    }

    [Fact]
    public async Task Deleting_a_post_makes_its_comments_and_reactions_unreachable()
    {
        var (_, admin, member, other, spaceId) = await FeedSpace();
        var postId = (await CreatePost(member, spaceId)).GetProperty("id").GetGuid();
        var commentId = (await CreateComment(other, spaceId, postId)).GetProperty("id").GetGuid();
        await Put(other, EmojiUrl(FeedUrl(spaceId, $"/posts/{postId}"), Heart));
        await Put(other, EmojiUrl(FeedUrl(spaceId, $"/comments/{commentId}"), Heart));

        Assert.Equal(HttpStatusCode.NoContent, (await admin.Client.DeleteAsync(FeedUrl(spaceId, $"/posts/{postId}"))).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.GetAsync(FeedUrl(spaceId, $"/posts/{postId}/comments"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.PostAsJsonAsync(FeedUrl(spaceId, $"/posts/{postId}/comments"), new { text = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.PutAsJsonAsync(FeedUrl(spaceId, $"/comments/{commentId}"), new { text = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Put(other, EmojiUrl(FeedUrl(spaceId, $"/comments/{commentId}"), Laugh))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Put(other, EmojiUrl(FeedUrl(spaceId, $"/posts/{postId}"), Laugh))).StatusCode);
        Assert.Equal(0, await WithDb(db => Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.CountAsync(db.Reactions)));
    }
}
