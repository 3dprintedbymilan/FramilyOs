using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Tests;

public sealed class MemoriesAlbumTests : MemoriesTestBase
{
    private static readonly DateTimeOffset Base = new(2023, 5, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Albums_are_created_read_updated_and_validated()
    {
        var (_, _, member, _, spaceId) = await MemorySpace();

        var created = await CreateAlbum(member, spaceId, "  Summer 2023  ", "  Sun and sea  ");
        var id = created.GetProperty("id").GetGuid();
        Assert.Equal("Summer 2023", created.GetProperty("title").GetString());
        Assert.Equal("Sun and sea", created.GetProperty("description").GetString());
        Assert.Equal(0, created.GetProperty("mediaCount").GetInt32());
        Assert.Equal(JsonValueKind.Null, created.GetProperty("coverUrl").ValueKind);
        Assert.Equal(member.Id, created.GetProperty("createdBy").GetProperty("userId").GetGuid());
        Assert.True(await AuditContains("memory.album_created", spaceId));

        Assert.Equal(HttpStatusCode.BadRequest, (await member.Client.PostAsJsonAsync(MemUrl(spaceId, "/albums"), new { title = "  " })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await member.Client.PostAsJsonAsync(MemUrl(spaceId, "/albums"), new { title = new string('x', 81) })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await member.Client.PostAsJsonAsync(MemUrl(spaceId, "/albums"), new { title = "ok", description = new string('x', 501) })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await member.Client.PostAsJsonAsync(MemUrl(spaceId, "/albums"), new { title = new string('x', 80), description = new string('y', 500) })).StatusCode);

        var url = MemUrl(spaceId, $"/albums/{id}");
        var updated = await Body(await member.Client.PutAsJsonAsync(url, new { title = "Renamed", description = (string?)null }));
        Assert.Equal("Renamed", updated.GetProperty("title").GetString());
        Assert.Equal(JsonValueKind.Null, updated.GetProperty("description").ValueKind);
        Assert.True(await AuditContains("memory.album_updated", spaceId));

        var keptTitle = await Body(await PutRaw(member, url, "{\"description\":\"back\"}"));
        Assert.Equal("Renamed", keptTitle.GetProperty("title").GetString());
        Assert.Equal("back", keptTitle.GetProperty("description").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await PutRaw(member, url, "{\"title\":null}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PutRaw(member, url, "{\"title\":\"\"}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await member.Client.GetAsync(MemUrl(spaceId, $"/albums/{Guid.NewGuid()}"))).StatusCode);
    }

    [Fact]
    public async Task Album_list_is_ordered_by_updatedAt_and_paged_with_counts_and_covers()
    {
        var (_, _, member, other, spaceId) = await MemorySpace();
        var first = await CreateAlbumId(member, spaceId, "First");
        var second = await CreateAlbumId(member, spaceId, "Second");
        var third = await CreateAlbumId(other, spaceId, "Third");
        await AddMedia(member, spaceId, Base, first);
        await AddMedia(member, spaceId, Base.AddDays(1), first);
        var newest = await AddMedia(member, spaceId, Base.AddDays(2), first, thumbnail: true);

        Assert.Equal([first, third, second], await AllIds(member, MemUrl(spaceId, "/albums"), 20));
        Assert.Equal([first, third, second], await AllIds(member, MemUrl(spaceId, "/albums"), 1));

        var albums = (await GetOk(member, MemUrl(spaceId, "/albums"))).GetProperty("items").EnumerateArray()
            .ToDictionary(item => item.GetProperty("id").GetGuid());
        Assert.Equal(3, albums[first].GetProperty("mediaCount").GetInt32());
        Assert.Equal(0, albums[second].GetProperty("mediaCount").GetInt32());
        Assert.Equal(JsonValueKind.Null, albums[second].GetProperty("coverUrl").ValueKind);
        Assert.Equal(JsonValueKind.Null, albums[first].GetProperty("coverMediaId").ValueKind);
        Assert.Equal(newest.GetProperty("thumbnailUrl").GetString()!.Split('?')[0], albums[first].GetProperty("coverUrl").GetString()!.Split('?')[0]);
        Assert.Equal(HttpStatusCode.BadRequest, (await member.Client.GetAsync(MemUrl(spaceId, "/albums?cursor=bad"))).StatusCode);
    }

    [Fact]
    public async Task Album_cover_follows_the_cover_rules()
    {
        var (_, _, member, _, spaceId) = await MemorySpace();
        var album = await CreateAlbumId(member, spaceId, "Trip");
        var other = await CreateAlbumId(member, spaceId, "Other");
        var url = MemUrl(spaceId, $"/albums/{album}");
        var oldImage = await AddMedia(member, spaceId, Base, album);
        var newImage = await AddMedia(member, spaceId, Base.AddDays(5), album);
        var video = await AddMedia(member, spaceId, Base.AddDays(9), album, video: true);
        var elsewhere = await AddMediaId(member, spaceId, Base, other);
        var oldId = oldImage.GetProperty("id").GetGuid();

        Assert.Equal(newImage.GetProperty("url").GetString()!.Split('?')[0], (await GetOk(member, url)).GetProperty("coverUrl").GetString()!.Split('?')[0]);

        Assert.Equal(HttpStatusCode.BadRequest, (await member.Client.PutAsJsonAsync(url, new { title = "Trip", coverMediaId = elsewhere })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await member.Client.PutAsJsonAsync(url, new { title = "Trip", coverMediaId = Guid.NewGuid() })).StatusCode);

        var chosen = await Body(await member.Client.PutAsJsonAsync(url, new { title = "Trip", coverMediaId = oldId }));
        Assert.Equal(oldId, chosen.GetProperty("coverMediaId").GetGuid());
        Assert.Equal(oldImage.GetProperty("url").GetString()!.Split('?')[0], chosen.GetProperty("coverUrl").GetString()!.Split('?')[0]);

        var cleared = await Body(await PutRaw(member, url, "{\"coverMediaId\":null}"));
        Assert.Equal(JsonValueKind.Null, cleared.GetProperty("coverMediaId").ValueKind);

        var videoId = video.GetProperty("id").GetGuid();
        var videoCover = await Body(await member.Client.PutAsJsonAsync(url, new { coverMediaId = videoId }));
        Assert.Equal(videoId, videoCover.GetProperty("coverMediaId").GetGuid());
        Assert.Equal(newImage.GetProperty("url").GetString()!.Split('?')[0], videoCover.GetProperty("coverUrl").GetString()!.Split('?')[0]);
    }

    [Fact]
    public async Task Moving_or_deleting_the_cover_clears_it()
    {
        var (_, _, member, _, spaceId) = await MemorySpace();
        var album = await CreateAlbumId(member, spaceId);
        var other = await CreateAlbumId(member, spaceId, "Other");
        var url = MemUrl(spaceId, $"/albums/{album}");
        var first = await AddMediaId(member, spaceId, Base, album);
        var second = await AddMediaId(member, spaceId, Base.AddDays(1), album);

        await member.Client.PutAsJsonAsync(url, new { coverMediaId = first });
        Assert.Equal(HttpStatusCode.OK, (await member.Client.PutAsJsonAsync(MemUrl(spaceId, $"/media/{first}"), new { albumId = other })).StatusCode);
        Assert.Equal(JsonValueKind.Null, (await GetOk(member, url)).GetProperty("coverMediaId").ValueKind);

        await member.Client.PutAsJsonAsync(url, new { coverMediaId = second });
        Assert.Equal(HttpStatusCode.NoContent, (await member.Client.DeleteAsync(MemUrl(spaceId, $"/media/{second}"))).StatusCode);
        var afterDelete = await GetOk(member, url);
        Assert.Equal(JsonValueKind.Null, afterDelete.GetProperty("coverMediaId").ValueKind);
        Assert.Equal(0, afterDelete.GetProperty("mediaCount").GetInt32());
        Assert.Equal(JsonValueKind.Null, afterDelete.GetProperty("coverUrl").ValueKind);
        Assert.Null(await WithDb(db => db.Albums.Where(item => item.Id == album).Select(item => item.CoverMediaId).FirstAsync()));
    }

    [Fact]
    public async Task Adding_removing_and_moving_media_bump_the_album()
    {
        var (_, _, member, _, spaceId) = await MemorySpace();
        var album = await CreateAlbumId(member, spaceId);
        var other = await CreateAlbumId(member, spaceId, "Other");
        Task<DateTimeOffset> Updated(Guid id) => WithDb(db => db.Albums.Where(item => item.Id == id).Select(item => item.UpdatedAt).FirstAsync());

        var start = await Updated(album);
        var id = await AddMediaId(member, spaceId, Base, album);
        var afterAdd = await Updated(album);
        Assert.True(afterAdd > start);

        var otherBefore = await Updated(other);
        await member.Client.PutAsJsonAsync(MemUrl(spaceId, $"/media/{id}"), new { albumId = other });
        Assert.True(await Updated(album) > afterAdd);
        Assert.True(await Updated(other) > otherBefore);

        var beforeDelete = await Updated(other);
        await member.Client.DeleteAsync(MemUrl(spaceId, $"/media/{id}"));
        Assert.True(await Updated(other) > beforeDelete);
    }

    [Fact]
    public async Task Deleting_an_album_keeps_the_media_by_default()
    {
        var (_, _, member, _, spaceId) = await MemorySpace();
        var album = await CreateAlbumId(member, spaceId);
        var media = await AddMedia(member, spaceId, Base, album, thumbnail: true);
        var id = media.GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.NoContent, (await member.Client.DeleteAsync(MemUrl(spaceId, $"/albums/{album}"))).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await member.Client.GetAsync(MemUrl(spaceId, $"/albums/{album}"))).StatusCode);
        Assert.Empty(await PageIds(member, MemUrl(spaceId, "/albums")));
        var kept = await GetOk(member, MemUrl(spaceId, $"/media/{id}"));
        Assert.Equal(JsonValueKind.Null, kept.GetProperty("albumId").ValueKind);
        Assert.Equal([id], await PageIds(member, MemUrl(spaceId, "/media?unfiled=true")));
        Assert.Equal(HttpStatusCode.NotFound, (await member.Client.DeleteAsync(MemUrl(spaceId, $"/albums/{album}"))).StatusCode);
        Assert.Equal(2, Factory.Storage.Keys.Count(key => key.StartsWith($"spaces/{spaceId}/")));
        Assert.True(await AuditContains("memory.album_deleted", spaceId));
    }

    [Fact]
    public async Task Deleting_an_album_with_deleteMedia_removes_media_and_objects()
    {
        var (_, _, member, other, spaceId) = await MemorySpace();
        var album = await CreateAlbumId(member, spaceId);
        var mine = await AddMedia(member, spaceId, Base, album, thumbnail: true);
        var theirs = await AddMedia(other, spaceId, Base.AddDays(1), album, video: true);
        var survivor = await AddMediaId(member, spaceId, Base.AddDays(2));
        var keys = await WithDb(db => db.MediaItems.Where(item => item.AlbumId == album).Select(item => new { item.Key, item.ThumbnailKey }).ToListAsync());
        Assert.Equal(2, keys.Count);

        Assert.Equal(HttpStatusCode.Forbidden, (await other.Client.DeleteAsync(MemUrl(spaceId, $"/albums/{album}?deleteMedia=true"))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await member.Client.DeleteAsync(MemUrl(spaceId, $"/albums/{album}?deleteMedia=true"))).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await member.Client.GetAsync(MemUrl(spaceId, $"/media/{mine.GetProperty("id").GetGuid()}"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await member.Client.GetAsync(MemUrl(spaceId, $"/media/{theirs.GetProperty("id").GetGuid()}"))).StatusCode);
        Assert.Equal([survivor], await PageIds(member, MemUrl(spaceId, "/media")));
        Assert.Equal([survivor], (await GetOk(member, MemUrl(spaceId, "/highlights"))).EnumerateArray().Select(item => item.GetProperty("id").GetGuid()));
        foreach (var key in keys.SelectMany(item => new[] { item.Key, item.ThumbnailKey }).OfType<string>())
        {
            Assert.False(Factory.Storage.Contains(key));
        }
    }
}
