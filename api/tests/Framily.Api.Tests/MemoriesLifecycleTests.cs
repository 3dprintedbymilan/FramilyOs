using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Tests;

public sealed class MemoriesLifecycleTests : MemoriesTestBase
{
    private static readonly DateTimeOffset Base = new(2023, 5, 1, 12, 0, 0, TimeSpan.Zero);

    private static Task<HttpResponseMessage> DeleteAccount(TestUser user) =>
        user.Client.SendAsync(new HttpRequestMessage(HttpMethod.Delete, "/api/accounts/me") { Content = JsonContent.Create(new { password = StrongPassword }) });

    [Fact]
    public async Task Deleting_media_removes_both_storage_objects_and_hides_it_everywhere()
    {
        var (_, _, member, _, spaceId) = await MemorySpace();
        var album = await CreateAlbumId(member, spaceId);
        var media = await AddMedia(member, spaceId, Base, album, thumbnail: true);
        var id = media.GetProperty("id").GetGuid();
        var keys = await WithDb(db => db.MediaItems.Where(item => item.Id == id).Select(item => new[] { item.Key, item.ThumbnailKey! }).FirstAsync());
        Assert.All(keys, key => Assert.True(Factory.Storage.Contains(key)));

        Assert.Equal(HttpStatusCode.NoContent, (await member.Client.DeleteAsync(MemUrl(spaceId, $"/media/{id}"))).StatusCode);

        Assert.All(keys, key => Assert.False(Factory.Storage.Contains(key)));
        Assert.Empty(await PageIds(member, MemUrl(spaceId, "/media")));
        Assert.Empty((await GetOk(member, MemUrl(spaceId, "/highlights"))).EnumerateArray());
        Assert.Equal(0, (await GetOk(member, MemUrl(spaceId, $"/albums/{album}"))).GetProperty("mediaCount").GetInt32());
        Assert.Empty(await PageIds(member, MemUrl(spaceId, $"/media?albumId={album}")));
    }

    [Fact]
    public async Task Account_export_lists_the_users_media_and_albums()
    {
        var (_, _, member, other, spaceId) = await MemorySpace();
        var album = await CreateAlbumId(member, spaceId, "Mine");
        var mine = await AddMediaId(member, spaceId, Base, album);
        await AddMedia(other, spaceId, Base);
        var removed = await AddMediaId(member, spaceId, Base.AddDays(1));
        await member.Client.DeleteAsync(MemUrl(spaceId, $"/media/{removed}"));
        await member.Client.PostAsync(MemUrl(spaceId, $"/media/{await AddMediaId(other, spaceId, Base)}/removal-request"), null);

        var export = await GetOk(member, "/api/accounts/me/export");
        var memories = export.GetProperty("modules").GetProperty("Memories");

        Assert.Equal([mine], memories.GetProperty("media").EnumerateArray().Select(item => item.GetProperty("id").GetGuid()));
        Assert.Equal("Mine", memories.GetProperty("albums")[0].GetProperty("title").GetString());
        Assert.Equal(1, memories.GetProperty("removalRequests").GetArrayLength());
    }

    [Fact]
    public async Task Deleting_the_account_removes_media_objects_and_albums_and_unfiles_others_media()
    {
        var (_, _, member, other, spaceId) = await MemorySpace();
        var album = await CreateAlbumId(member, spaceId, "Going away");
        await AddMedia(member, spaceId, Base, album, thumbnail: true);
        var inOthersAlbum = await CreateAlbumId(other, spaceId, "Staying");
        var mineElsewhere = await AddMedia(member, spaceId, Base.AddDays(1), inOthersAlbum);
        await AddMedia(member, spaceId, Base.AddDays(2), video: true);
        var othersInMyAlbum = await AddMediaId(other, spaceId, Base.AddDays(3), album);
        var othersMedia = await AddMediaId(other, spaceId, Base.AddDays(4));
        await member.Client.PutAsJsonAsync(MemUrl(spaceId, $"/albums/{inOthersAlbum}"), new { coverMediaId = mineElsewhere.GetProperty("id").GetGuid() });
        await member.Client.PostAsync(MemUrl(spaceId, $"/media/{othersMedia}/removal-request"), null);
        var memberKeys = Factory.Storage.Keys.Where(key => key.Contains($"/{member.Id}/")).ToList();
        Assert.Equal(4, memberKeys.Count);

        Assert.Equal(HttpStatusCode.NoContent, (await DeleteAccount(member)).StatusCode);

        Assert.All(memberKeys, key => Assert.False(Factory.Storage.Contains(key)));
        Assert.Equal(0, await WithDb(db => db.MediaItems.CountAsync(item => item.UploadedById == member.Id)));
        Assert.Equal(0, await WithDb(db => db.Albums.CountAsync(item => item.CreatedById == member.Id)));
        Assert.Equal(0, await WithDb(db => db.RemovalRequests.CountAsync()));
        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.GetAsync(MemUrl(spaceId, $"/albums/{album}"))).StatusCode);
        var survivors = await GetOk(other, MemUrl(spaceId, "/media"));
        Assert.Equal(2, survivors.GetProperty("items").GetArrayLength());
        Assert.All(survivors.GetProperty("items").EnumerateArray(), item => Assert.Equal(other.Id, item.GetProperty("uploadedBy").GetProperty("userId").GetGuid()));
        Assert.Equal(JsonValueKind.Null, (await GetOk(other, MemUrl(spaceId, $"/media/{othersInMyAlbum}"))).GetProperty("albumId").ValueKind);
        var staying = await GetOk(other, MemUrl(spaceId, $"/albums/{inOthersAlbum}"));
        Assert.Equal(0, staying.GetProperty("mediaCount").GetInt32());
        Assert.Equal(JsonValueKind.Null, staying.GetProperty("coverMediaId").ValueKind);
    }

    [Fact]
    public async Task Removed_members_media_stays_in_the_space()
    {
        var (owner, _, member, other, spaceId) = await MemorySpace();
        var id = await AddMediaId(member, spaceId, Base);

        var removal = await owner.Client.DeleteAsync($"/api/spaces/{spaceId}/members/{member.Id}");
        Assert.Equal(HttpStatusCode.NoContent, removal.StatusCode);

        var view = await GetOk(other, MemUrl(spaceId, $"/media/{id}"));
        Assert.Equal(member.Id, view.GetProperty("uploadedBy").GetProperty("userId").GetGuid());
        Assert.False(view.GetProperty("canManage").GetBoolean());
        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.DeleteAsync(MemUrl(spaceId, $"/media/{id}"))).StatusCode);
    }
}
