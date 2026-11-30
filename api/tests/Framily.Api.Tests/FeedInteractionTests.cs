using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Framily.Api.Tests;

public sealed class FeedInteractionTests : FeedTestBase
{
    private static JsonElement ReactionFor(JsonElement entity, string emoji) =>
        entity.GetProperty("reactions").EnumerateArray().Single(reaction => reaction.GetProperty("emoji").GetString() == emoji);

    [Fact]
    public async Task Post_reactions_are_idempotent_counted_and_per_viewer()
    {
        var (_, _, member, other, spaceId) = await FeedSpace();
        var postId = (await CreatePost(member, spaceId)).GetProperty("id").GetGuid();
        var url = FeedUrl(spaceId, $"/posts/{postId}");

        Assert.Equal(HttpStatusCode.NoContent, (await Put(other, EmojiUrl(url, Heart))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Put(other, EmojiUrl(url, Heart))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Put(member, EmojiUrl(url, Heart))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Put(other, EmojiUrl(url, ThumbsUp))).StatusCode);

        var asOther = await other.Client.GetFromJsonAsync<JsonElement>(url);
        Assert.Equal(2, ReactionFor(asOther, Heart).GetProperty("count").GetInt32());
        Assert.True(ReactionFor(asOther, Heart).GetProperty("reactedByMe").GetBoolean());
        Assert.Equal(Heart, asOther.GetProperty("reactions")[0].GetProperty("emoji").GetString());
        var asMember = await member.Client.GetFromJsonAsync<JsonElement>(url);
        Assert.False(ReactionFor(asMember, ThumbsUp).GetProperty("reactedByMe").GetBoolean());

        Assert.Equal(HttpStatusCode.NoContent, (await other.Client.DeleteAsync(EmojiUrl(url, Heart))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await other.Client.DeleteAsync(EmojiUrl(url, Heart))).StatusCode);
        var after = await other.Client.GetFromJsonAsync<JsonElement>(url);
        Assert.Equal(1, ReactionFor(after, Heart).GetProperty("count").GetInt32());
        Assert.False(ReactionFor(after, Heart).GetProperty("reactedByMe").GetBoolean());
        Assert.Equal(HttpStatusCode.NoContent, (await member.Client.DeleteAsync(EmojiUrl(url, Heart))).StatusCode);
        var gone = await other.Client.GetFromJsonAsync<JsonElement>(url);
        Assert.DoesNotContain(gone.GetProperty("reactions").EnumerateArray(), reaction => reaction.GetProperty("emoji").GetString() == Heart);
    }

    [Fact]
    public async Task Emoji_outside_the_allow_list_is_rejected()
    {
        var (_, _, member, _, spaceId) = await FeedSpace();
        var postId = (await CreatePost(member, spaceId)).GetProperty("id").GetGuid();
        var url = FeedUrl(spaceId, $"/posts/{postId}");

        foreach (var emoji in new[] { "\U0001F4A9", "❤", "x", "\U0001F44D\U0001F44D" })
        {
            var response = await Put(member, EmojiUrl(url, emoji));
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal("invalid_emoji", await ErrorCode(response));
        }

        var removal = await member.Client.DeleteAsync(EmojiUrl(url, "\U0001F4A9"));
        Assert.Equal(HttpStatusCode.BadRequest, removal.StatusCode);
    }

    [Fact]
    public async Task Comment_lifecycle_and_permissions()
    {
        var (owner, admin, member, other, spaceId) = await FeedSpace();
        var postId = (await CreatePost(member, spaceId)).GetProperty("id").GetGuid();

        var comment = await CreateComment(other, spaceId, postId, " first ");
        var commentId = comment.GetProperty("id").GetGuid();
        Assert.Equal("first", comment.GetProperty("text").GetString());
        Assert.Equal(other.Id, comment.GetProperty("author").GetProperty("userId").GetGuid());
        Assert.True(await AuditContains("feed.comment_created", spaceId));
        Assert.Equal(1, (await member.Client.GetFromJsonAsync<JsonElement>(FeedUrl(spaceId, $"/posts/{postId}"))).GetProperty("commentCount").GetInt32());

        var url = FeedUrl(spaceId, $"/comments/{commentId}");
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.Client.PutAsJsonAsync(url, new { text = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.Client.PutAsJsonAsync(url, new { text = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await other.Client.PutAsJsonAsync(url, new { text = "" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await other.Client.PutAsJsonAsync(url, new { text = new string('a', 1001) })).StatusCode);
        var edited = await Body(await other.Client.PutAsJsonAsync(url, new { text = "edited" }));
        Assert.Equal("edited", edited.GetProperty("text").GetString());
        Assert.NotEqual(JsonValueKind.Null, edited.GetProperty("editedAt").ValueKind);

        Assert.Equal(HttpStatusCode.Forbidden, (await member.Client.DeleteAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.DeleteAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.DeleteAsync(url)).StatusCode);
        Assert.True(await AuditContains("feed.comment_deleted", spaceId));
        var list = await member.Client.GetFromJsonAsync<JsonElement>(FeedUrl(spaceId, $"/posts/{postId}/comments"));
        Assert.Equal(0, list.GetProperty("items").GetArrayLength());
        Assert.Equal(0, (await member.Client.GetFromJsonAsync<JsonElement>(FeedUrl(spaceId, $"/posts/{postId}"))).GetProperty("commentCount").GetInt32());

        var own = (await CreateComment(other, spaceId, postId)).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await other.Client.DeleteAsync(FeedUrl(spaceId, $"/comments/{own}"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await other.Client.PostAsJsonAsync(FeedUrl(spaceId, $"/posts/{postId}/comments"), new { text = " " })).StatusCode);
    }

    [Fact]
    public async Task Comments_paginate_oldest_first_and_carry_reactions()
    {
        var (_, _, member, other, spaceId) = await FeedSpace();
        var postId = (await CreatePost(member, spaceId)).GetProperty("id").GetGuid();
        var ids = new List<Guid>();
        for (var i = 0; i < 5; i++)
        {
            ids.Add((await CreateComment(other, spaceId, postId, $"c{i}")).GetProperty("id").GetGuid());
        }

        await Put(member, EmojiUrl(FeedUrl(spaceId, $"/comments/{ids[1]}"), Laugh));
        var seen = new List<JsonElement>();
        string? cursor = null;
        do
        {
            var url = FeedUrl(spaceId, $"/posts/{postId}/comments?limit=2{(cursor is null ? "" : $"&cursor={Uri.EscapeDataString(cursor)}")}");
            var page = await member.Client.GetFromJsonAsync<JsonElement>(url);
            seen.AddRange(page.GetProperty("items").EnumerateArray());
            cursor = page.GetProperty("nextCursor").GetString();
        }
        while (cursor is not null);

        Assert.Equal(ids, seen.Select(item => item.GetProperty("id").GetGuid()).ToList());
        var reacted = ReactionFor(seen[1], Laugh);
        Assert.Equal(1, reacted.GetProperty("count").GetInt32());
        Assert.True(reacted.GetProperty("reactedByMe").GetBoolean());
        Assert.Equal(0, seen[0].GetProperty("reactions").GetArrayLength());
    }

    [Fact]
    public async Task Comment_reactions_are_idempotent_and_removed_with_the_comment()
    {
        var (_, _, member, other, spaceId) = await FeedSpace();
        var postId = (await CreatePost(member, spaceId)).GetProperty("id").GetGuid();
        var commentId = (await CreateComment(other, spaceId, postId)).GetProperty("id").GetGuid();
        var url = FeedUrl(spaceId, $"/comments/{commentId}");

        Assert.Equal(HttpStatusCode.NoContent, (await Put(member, EmojiUrl(url, Heart))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Put(member, EmojiUrl(url, Heart))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Put(member, EmojiUrl(url, "\U0001F4A9"))).StatusCode);
        var list = await member.Client.GetFromJsonAsync<JsonElement>(FeedUrl(spaceId, $"/posts/{postId}/comments"));
        Assert.Equal(1, ReactionFor(list.GetProperty("items")[0], Heart).GetProperty("count").GetInt32());

        Assert.Equal(HttpStatusCode.NoContent, (await other.Client.DeleteAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Put(member, EmojiUrl(url, Heart))).StatusCode);
    }
}
