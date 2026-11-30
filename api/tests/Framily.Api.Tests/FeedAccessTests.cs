using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Framily.Api.Tests;

public sealed class FeedAccessTests : FeedTestBase
{
    [Fact]
    public async Task Non_members_get_404_on_every_feed_url()
    {
        var (_, _, member, other, spaceId) = await FeedSpace();
        var outsider = await NewUser();
        var postId = (await CreatePost(member, spaceId)).GetProperty("id").GetGuid();
        var commentId = (await CreateComment(other, spaceId, postId)).GetProperty("id").GetGuid();
        var post = FeedUrl(spaceId, $"/posts/{postId}");
        var comment = FeedUrl(spaceId, $"/comments/{commentId}");
        var body = JsonContent.Create(new { text = "x" });

        var calls = new List<(string Name, Func<Task<HttpResponseMessage>> Run)>
        {
            ("create post", () => outsider.Client.PostAsJsonAsync(FeedUrl(spaceId, "/posts"), new { text = "x" })),
            ("list posts", () => outsider.Client.GetAsync(FeedUrl(spaceId, "/posts"))),
            ("get post", () => outsider.Client.GetAsync(post)),
            ("edit post", () => outsider.Client.PutAsync(post, body)),
            ("delete post", () => outsider.Client.DeleteAsync(post)),
            ("create comment", () => outsider.Client.PostAsJsonAsync($"{post}/comments", new { text = "x" })),
            ("list comments", () => outsider.Client.GetAsync($"{post}/comments")),
            ("edit comment", () => outsider.Client.PutAsJsonAsync(comment, new { text = "x" })),
            ("delete comment", () => outsider.Client.DeleteAsync(comment)),
            ("react post", () => Put(outsider, EmojiUrl(post, Heart))),
            ("unreact post", () => outsider.Client.DeleteAsync(EmojiUrl(post, Heart))),
            ("react comment", () => Put(outsider, EmojiUrl(comment, Heart))),
            ("unreact comment", () => outsider.Client.DeleteAsync(EmojiUrl(comment, Heart))),
        };

        foreach (var (name, run) in calls)
        {
            var response = await run();
            Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"{name}: expected 404, got {(int)response.StatusCode}");
            Assert.Equal("not_found", await ErrorCode(response));
        }
    }

    [Fact]
    public async Task Signed_out_requests_get_401()
    {
        var (_, _, _, _, spaceId) = await FeedSpace();
        var client = NewClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(FeedUrl(spaceId, "/posts"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/feed/updates")).StatusCode);
    }

    [Fact]
    public async Task Posts_cannot_be_reached_through_another_space()
    {
        var (_, _, member, _, spaceId) = await FeedSpace();
        var postId = (await CreatePost(member, spaceId)).GetProperty("id").GetGuid();
        var otherSpace = await CreateSpace(member);

        Assert.Equal(HttpStatusCode.NotFound, (await member.Client.GetAsync(FeedUrl(otherSpace, $"/posts/{postId}"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await member.Client.DeleteAsync(FeedUrl(otherSpace, $"/posts/{postId}"))).StatusCode);
    }

    [Fact]
    public async Task Disabled_module_answers_404_module_disabled_and_reenabling_restores_access()
    {
        var (owner, _, member, _, spaceId) = await FeedSpace();
        var postId = (await CreatePost(member, spaceId)).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.PutAsJsonAsync($"/api/spaces/{spaceId}/modules/feed", new { enabled = false })).StatusCode);

        var list = await member.Client.GetAsync(FeedUrl(spaceId, "/posts"));
        var create = await member.Client.PostAsJsonAsync(FeedUrl(spaceId, "/posts"), new { text = "x" });
        var react = await Put(member, EmojiUrl(FeedUrl(spaceId, $"/posts/{postId}"), Heart));

        foreach (var response in new[] { list, create, react })
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal("module_disabled", await ErrorCode(response));
        }

        await owner.Client.PutAsJsonAsync($"/api/spaces/{spaceId}/modules/feed", new { enabled = true });
        Assert.Equal(HttpStatusCode.OK, (await member.Client.GetAsync(FeedUrl(spaceId, "/posts"))).StatusCode);
    }

    [Fact]
    public async Task Updates_only_cover_member_spaces_with_the_feed_enabled()
    {
        var me = await NewUser();
        var friend = await NewUser();
        var visible = await CreateSpace(me, "Friends", "Visible");
        var hidden = await CreateSpace(me, "Friends", "Hidden");
        var foreign = await CreateSpace(friend, "Friends", "Foreign");
        var noFeed = await CreateSpace(me, "Personal", "Personal");
        await CreatePost(me, visible, "in visible");
        var hiddenPost = await CreatePost(me, hidden, "in hidden");
        await me.Client.PutAsJsonAsync($"/api/spaces/{hidden}/modules/feed", new { enabled = false });
        await CreatePost(friend, foreign, "in foreign");
        await CreatePost(me, visible, "newest");
        var removed = (await CreatePost(me, visible, "removed")).GetProperty("id").GetGuid();
        await me.Client.DeleteAsync(FeedUrl(visible, $"/posts/{removed}"));
        Assert.NotEqual(Guid.Empty, noFeed);
        Assert.NotEqual(JsonValueKind.Null, hiddenPost.ValueKind);

        var page = await me.Client.GetFromJsonAsync<JsonElement>("/api/feed/updates?limit=1");
        Assert.Equal("newest", page.GetProperty("items")[0].GetProperty("post").GetProperty("text").GetString());
        Assert.Equal("Visible", page.GetProperty("items")[0].GetProperty("spaceName").GetString());
        var next = page.GetProperty("nextCursor").GetString();
        Assert.NotNull(next);

        var rest = await me.Client.GetFromJsonAsync<JsonElement>($"/api/feed/updates?cursor={Uri.EscapeDataString(next)}");
        var texts = rest.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("post").GetProperty("text").GetString()).ToList();
        Assert.Equal(["in visible"], texts);
        Assert.Equal(JsonValueKind.Null, rest.GetProperty("nextCursor").ValueKind);
    }

    [Fact]
    public async Task Account_export_and_deletion_cover_feed_data()
    {
        var (owner, _, member, other, spaceId) = await FeedSpace();
        var key = await UploadImage(member, spaceId);
        var memberPost = (await CreatePost(member, spaceId, "mine", [key])).GetProperty("id").GetGuid();
        var otherPost = (await CreatePost(other, spaceId, "theirs")).GetProperty("id").GetGuid();
        await CreateComment(member, spaceId, otherPost, "my comment");
        var comment = (await CreateComment(other, spaceId, memberPost, "on my post")).GetProperty("id").GetGuid();
        await Put(member, EmojiUrl(FeedUrl(spaceId, $"/posts/{otherPost}"), Heart));
        await Put(other, EmojiUrl(FeedUrl(spaceId, $"/comments/{comment}"), Heart));

        var export = await member.Client.GetFromJsonAsync<JsonElement>("/api/accounts/me/export");
        var feed = export.GetProperty("modules").GetProperty("Feed");
        Assert.Equal("mine", feed.GetProperty("posts")[0].GetProperty("text").GetString());
        Assert.Equal(key, feed.GetProperty("posts")[0].GetProperty("imageKeys")[0].GetString());
        Assert.Equal("my comment", feed.GetProperty("comments")[0].GetProperty("text").GetString());
        Assert.Equal(1, feed.GetProperty("reactions").GetArrayLength());

        var deleted = await member.Client.SendAsync(new HttpRequestMessage(HttpMethod.Delete, "/api/accounts/me")
        {
            Content = JsonContent.Create(new { password = StrongPassword }),
        });
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

        Assert.False(Factory.Storage.Contains(key));
        var page = await owner.Client.GetFromJsonAsync<JsonElement>(FeedUrl(spaceId, "/posts"));
        Assert.Equal(["theirs"], page.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("text").GetString()).ToList());
        var theirs = page.GetProperty("items")[0];
        Assert.Equal(0, theirs.GetProperty("commentCount").GetInt32());
        Assert.Equal(0, theirs.GetProperty("reactions").GetArrayLength());
        Assert.Equal(0, await WithDb(db => Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.CountAsync(db.Reactions)));
    }
}
