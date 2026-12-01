using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Framily.Api.Tests;

public sealed class UploadKeyOwnershipTests : SecurityTestBase
{
    private async Task<(TestUser Owner, TestUser Member, Guid SpaceA, Guid SpaceB)> TwoSpacesWithSharedMember()
    {
        var owner = await NewUser();
        var member = await NewUser();
        var spaceA = await CreateSpace(owner, name: "Space A");
        var spaceB = await CreateSpace(owner, name: "Space B");
        await JoinSpace(owner, spaceA, member);
        await JoinSpace(owner, spaceB, member);
        return (owner, member, spaceA, spaceB);
    }

    private static async Task AssertInvalid(HttpResponseMessage response, string field, string context)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{context}: expected 400 but got {(int)response.StatusCode}: {text}");
        using var document = JsonDocument.Parse(text);
        Assert.True(document.RootElement.GetProperty("errors").TryGetProperty(field, out _), $"{context}: expected an error on {field}: {text}");
    }

    [Fact]
    public async Task A_key_issued_for_space_A_cannot_be_registered_in_space_B()
    {
        var (_, member, spaceA, spaceB) = await TwoSpacesWithSharedMember();
        var postKey = await UploadKey(member, spaceA, "post");
        var coverKey = await UploadKey(member, spaceA, "post");
        var mediaKey = await UploadKey(member, spaceA, "memory");
        var thumbnailKey = await UploadKey(member, spaceA, "memory-thumbnail", "image/jpeg", 500);
        var validMediaInB = await UploadKey(member, spaceB, "memory");

        await AssertInvalid(
            await member.Client.PostAsJsonAsync($"/api/spaces/{spaceB}/feed/posts", new { text = "x", imageKeys = new[] { postKey } }),
            "imageKeys", "post image from another space");
        var eventBody = (Dictionary<string, object?>)EventBodyWith(coverKey);
        await AssertInvalid(await member.Client.PostAsJsonAsync($"/api/spaces/{spaceB}/events", eventBody), "coverImageKey", "event cover from another space");
        await AssertInvalid(
            await member.Client.PostAsJsonAsync($"/api/spaces/{spaceB}/memories/media", MediaPayload(mediaKey)), "key", "media from another space");
        await AssertInvalid(
            await member.Client.PostAsJsonAsync($"/api/spaces/{spaceB}/memories/media", MediaPayload(validMediaInB, thumbnailKey)),
            "thumbnailKey", "thumbnail from another space");

        Assert.Equal(HttpStatusCode.Created, (await member.Client.PostAsJsonAsync($"/api/spaces/{spaceA}/feed/posts", new { text = "x", imageKeys = new[] { postKey } })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await member.Client.PostAsJsonAsync($"/api/spaces/{spaceA}/memories/media", MediaPayload(mediaKey, thumbnailKey))).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await member.Client.PostAsJsonAsync($"/api/spaces/{spaceA}/events", EventBodyWith(coverKey))).StatusCode);
    }

    private static Dictionary<string, object?> EventBodyWith(string coverKey) => new()
    {
        ["title"] = "Cover",
        ["startsAt"] = DateTimeOffset.UtcNow.AddDays(2),
        ["timeZone"] = "Europe/Brussels",
        ["coverImageKey"] = coverKey,
    };

    [Fact]
    public async Task One_member_cannot_register_a_key_that_was_issued_to_another_member_of_the_same_space()
    {
        var (owner, member, spaceA, _) = await TwoSpacesWithSharedMember();
        var ownersPostKey = await UploadKey(owner, spaceA, "post");
        var ownersCoverKey = await UploadKey(owner, spaceA, "post");
        var ownersMediaKey = await UploadKey(owner, spaceA, "memory");
        var ownersThumbnailKey = await UploadKey(owner, spaceA, "memory-thumbnail", "image/jpeg", 500);
        var ownKey = await UploadKey(member, spaceA, "memory");

        await AssertInvalid(
            await member.Client.PostAsJsonAsync($"/api/spaces/{spaceA}/feed/posts", new { text = "x", imageKeys = new[] { ownersPostKey } }),
            "imageKeys", "post image of another user");
        await AssertInvalid(await member.Client.PostAsJsonAsync($"/api/spaces/{spaceA}/events", EventBodyWith(ownersCoverKey)), "coverImageKey", "cover of another user");
        await AssertInvalid(
            await member.Client.PostAsJsonAsync($"/api/spaces/{spaceA}/memories/media", MediaPayload(ownersMediaKey)), "key", "media of another user");
        await AssertInvalid(
            await member.Client.PostAsJsonAsync($"/api/spaces/{spaceA}/memories/media", MediaPayload(ownKey, ownersThumbnailKey)), "thumbnailKey", "thumbnail of another user");

        Assert.Equal(HttpStatusCode.Created, (await owner.Client.PostAsJsonAsync($"/api/spaces/{spaceA}/feed/posts", new { text = "mine", imageKeys = new[] { ownersPostKey } })).StatusCode);
    }

    [Fact]
    public async Task Hand_crafted_keys_are_rejected_even_inside_the_callers_own_prefix()
    {
        var (_, member, spaceA, _) = await TwoSpacesWithSharedMember();
        var prefix = $"spaces/{spaceA}/{member.Id}/";
        var failures = new List<string>();
        foreach (var key in new[]
        {
            prefix + "../" + Guid.NewGuid().ToString("N"),
            prefix + "not-hex",
            prefix + Guid.NewGuid().ToString("N").ToUpperInvariant(),
            prefix + Guid.NewGuid().ToString("N") + "/extra",
            prefix,
            "avatars/" + member.Id + "/" + Guid.NewGuid().ToString("N"),
            $"spaces/{spaceA}/{Guid.NewGuid()}/{Guid.NewGuid():N}",
        })
        {
            Factory.Storage.Put(key);
            var response = await member.Client.PostAsJsonAsync($"/api/spaces/{spaceA}/feed/posts", new { text = "x", imageKeys = new[] { key } });
            if (response.StatusCode != HttpStatusCode.BadRequest)
            {
                failures.Add($"{key} answered {(int)response.StatusCode}");
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public async Task A_key_can_be_claimed_by_only_one_feature_and_only_once()
    {
        var (owner, _, spaceA, _) = await TwoSpacesWithSharedMember();
        var key = await UploadKey(owner, spaceA, "post");
        Assert.Equal(HttpStatusCode.Created, (await owner.Client.PostAsJsonAsync($"/api/spaces/{spaceA}/feed/posts", new { text = "x", imageKeys = new[] { key } })).StatusCode);

        await AssertInvalid(await owner.Client.PostAsJsonAsync($"/api/spaces/{spaceA}/feed/posts", new { text = "again", imageKeys = new[] { key } }), "imageKeys", "second post");
        await AssertInvalid(await owner.Client.PostAsJsonAsync($"/api/spaces/{spaceA}/events", EventBodyWith(key)), "coverImageKey", "event cover");
        await AssertInvalid(await owner.Client.PostAsJsonAsync($"/api/spaces/{spaceA}/memories/media", MediaPayload(key)), "key", "memories media");
    }

    [Fact]
    public async Task An_object_that_was_never_uploaded_cannot_be_registered()
    {
        var (owner, _, spaceA, _) = await TwoSpacesWithSharedMember();
        var key = await UploadKey(owner, spaceA, "post", putObject: false);
        await AssertInvalid(await owner.Client.PostAsJsonAsync($"/api/spaces/{spaceA}/feed/posts", new { text = "x", imageKeys = new[] { key } }), "imageKeys", "post");
        await AssertInvalid(await owner.Client.PostAsJsonAsync($"/api/spaces/{spaceA}/events", EventBodyWith(key)), "coverImageKey", "event");
        await AssertInvalid(await owner.Client.PostAsJsonAsync($"/api/spaces/{spaceA}/memories/media", MediaPayload(key)), "key", "media");
    }

    [Fact]
    public async Task Albums_and_covers_of_another_space_cannot_be_attached()
    {
        var (owner, _, spaceA, spaceB) = await TwoSpacesWithSharedMember();
        var albumInA = (await CreatedBody(owner, $"/api/spaces/{spaceA}/memories/albums", new { title = "A" })).GetProperty("id").GetGuid();
        var albumInB = (await CreatedBody(owner, $"/api/spaces/{spaceB}/memories/albums", new { title = "B" })).GetProperty("id").GetGuid();
        var keyInB = await UploadKey(owner, spaceB, "memory");
        await AssertInvalid(
            await owner.Client.PostAsJsonAsync($"/api/spaces/{spaceB}/memories/media", MediaPayload(keyInB, null, albumInA)), "albumId", "register into foreign album");

        var mediaInB = (await CreatedBody(owner, $"/api/spaces/{spaceB}/memories/media", MediaPayload(keyInB))).GetProperty("id").GetGuid();
        var move = await owner.Client.PutAsJsonAsync($"/api/spaces/{spaceB}/memories/media/{mediaInB}", new { albumId = albumInA });
        await AssertInvalid(move, "albumId", "move into foreign album");
        var cover = await owner.Client.PutAsJsonAsync($"/api/spaces/{spaceB}/memories/albums/{albumInB}", new { coverMediaId = mediaInB });
        await AssertInvalid(cover, "coverMediaId", "cover that is not in the album");
    }

    [Fact]
    public async Task Avatar_keys_must_be_the_callers_own_uploaded_object()
    {
        var alice = await NewUser();
        var bob = await NewUser();
        var upload = await alice.Client.PostAsJsonAsync("/api/accounts/me/avatar/upload-url", new { contentType = "image/png", sizeBytes = 1024 });
        var key = (await Body(upload)).GetProperty("key").GetString()!;

        await AssertInvalid(await bob.Client.PutAsJsonAsync("/api/accounts/me/avatar", new { key }), "key", "someone else's avatar key");
        await AssertInvalid(await alice.Client.PutAsJsonAsync("/api/accounts/me/avatar", new { key }), "key", "key whose object was never uploaded");

        Factory.Storage.Put(key);
        Assert.Equal(HttpStatusCode.OK, (await alice.Client.PutAsJsonAsync("/api/accounts/me/avatar", new { key })).StatusCode);

        var traversal = $"avatars/{alice.Id}/../{bob.Id}/{Guid.NewGuid():N}";
        Factory.Storage.Put(traversal);
        await AssertInvalid(await alice.Client.PutAsJsonAsync("/api/accounts/me/avatar", new { key = traversal }), "key", "path traversal in the avatar key");
        await AssertInvalid(await alice.Client.PutAsJsonAsync("/api/accounts/me/avatar", new { key = $"spaces/x/{alice.Id}/y" }), "key", "non-avatar key");
    }
}
