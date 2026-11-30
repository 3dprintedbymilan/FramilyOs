using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Framily.Api.Tests;

public abstract class FeedTestBase : SpacesTestBase
{
    protected const string Heart = "❤️";
    protected const string Laugh = "\U0001F602";
    protected const string ThumbsUp = "\U0001F44D";

    protected static string FeedUrl(Guid spaceId, string path = "") => $"/api/spaces/{spaceId}/feed{path}";

    protected static string EmojiUrl(string baseUrl, string emoji) => $"{baseUrl}/reactions/{Uri.EscapeDataString(emoji)}";

    protected async Task<(TestUser Owner, TestUser Admin, TestUser Member, TestUser Other, Guid SpaceId)> FeedSpace()
    {
        var owner = await NewUser();
        var admin = await NewUser();
        var member = await NewUser();
        var other = await NewUser();
        var spaceId = await CreateSpace(owner);
        await JoinSpace(owner, spaceId, admin, "Admin");
        await JoinSpace(owner, spaceId, member);
        await JoinSpace(owner, spaceId, other);
        return (owner, admin, member, other, spaceId);
    }

    protected async Task<string> UploadImage(TestUser user, Guid spaceId, bool putObject = true)
    {
        var response = await user.Client.PostAsJsonAsync($"/api/spaces/{spaceId}/media/upload-url", new { contentType = "image/jpeg", sizeBytes = 1024 });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var key = (await Body(response)).GetProperty("key").GetString()!;
        if (putObject)
        {
            Factory.Storage.Put(key);
        }

        return key;
    }

    protected static async Task<JsonElement> CreatePost(TestUser user, Guid spaceId, string? text = "hello", string[]? imageKeys = null)
    {
        var response = await user.Client.PostAsJsonAsync(FeedUrl(spaceId, "/posts"), new { text, imageKeys });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await Body(response);
    }

    protected static async Task<JsonElement> CreateComment(TestUser user, Guid spaceId, Guid postId, string text = "nice")
    {
        var response = await user.Client.PostAsJsonAsync(FeedUrl(spaceId, $"/posts/{postId}/comments"), new { text });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await Body(response);
    }

    protected static Task<HttpResponseMessage> Put(TestUser user, string url) => user.Client.PutAsync(url, null);
}
