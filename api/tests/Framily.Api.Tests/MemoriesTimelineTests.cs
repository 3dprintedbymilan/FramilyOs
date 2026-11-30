using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Tests;

public sealed class MemoriesTimelineTests : MemoriesTestBase
{
    private static readonly DateTimeOffset Base = new(2023, 5, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Timeline_pages_in_both_orders_with_takenAt_ties()
    {
        var (_, _, member, _, spaceId) = await MemorySpace();
        DateTimeOffset[] times = [Base, Base, Base, Base.AddDays(1), Base.AddDays(1), Base.AddDays(2), Base.AddDays(3)];
        var created = new List<Guid>();
        foreach (var time in times)
        {
            created.Add(await AddMediaId(member, spaceId, time));
        }

        var all = await AllIds(member, MemUrl(spaceId, "/media"), 100);
        var paged = await AllIds(member, MemUrl(spaceId, "/media"), 2);
        var oldestFirst = await AllIds(member, MemUrl(spaceId, "/media?order=asc"), 3);
        var oldestFirstSingles = await AllIds(member, MemUrl(spaceId, "/media?order=ASC"), 1);

        Assert.Equal(7, all.Count);
        Assert.Equal(all, paged);
        Assert.Equal(created.Order(), paged.Order());
        Assert.Equal(all.AsEnumerable().Reverse(), oldestFirst);
        Assert.Equal(oldestFirst, oldestFirstSingles);

        var takenAtByDesc = (await GetOk(member, MemUrl(spaceId, "/media"))).GetProperty("items").EnumerateArray()
            .Select(item => item.GetProperty("takenAt").GetDateTimeOffset()).ToList();
        Assert.Equal(takenAtByDesc.OrderByDescending(time => time), takenAtByDesc);
        Assert.Equal(Base.AddDays(3), takenAtByDesc[0]);
    }

    [Fact]
    public async Task Timeline_validates_paging_and_filter_parameters()
    {
        var (_, _, member, _, spaceId) = await MemorySpace();
        var albumId = await CreateAlbumId(member, spaceId);
        await AddMedia(member, spaceId, Base);
        await AddMedia(member, spaceId, Base.AddDays(1));

        Assert.Equal(HttpStatusCode.BadRequest, (await member.Client.GetAsync(MemUrl(spaceId, "/media?cursor=garbage"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await member.Client.GetAsync(MemUrl(spaceId, "/media?order=sideways"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await member.Client.GetAsync(MemUrl(spaceId, $"/media?albumId={albumId}&unfiled=true"))).StatusCode);
        Assert.Single(await PageIds(member, MemUrl(spaceId, "/media?limit=0")));
        Assert.Equal(2, (await PageIds(member, MemUrl(spaceId, "/media?limit=1000"))).Count);
        var first = await GetOk(member, MemUrl(spaceId, "/media?limit=1"));
        Assert.NotNull(first.GetProperty("nextCursor").GetString());
    }

    [Fact]
    public async Task Timeline_filters_by_album_unfiled_and_date_range()
    {
        var (_, _, member, _, spaceId) = await MemorySpace();
        var album = await CreateAlbumId(member, spaceId);
        var otherAlbum = await CreateAlbumId(member, spaceId, "Winter");
        var inAlbumOld = await AddMediaId(member, spaceId, Base, album);
        var inAlbumNew = await AddMediaId(member, spaceId, Base.AddDays(10), album);
        var inOther = await AddMediaId(member, spaceId, Base.AddDays(5), otherAlbum);
        var loose = await AddMediaId(member, spaceId, Base.AddDays(2));
        var looseNew = await AddMediaId(member, spaceId, Base.AddDays(20));

        Assert.Equal([inAlbumNew, inAlbumOld], await PageIds(member, MemUrl(spaceId, $"/media?albumId={album}")));
        Assert.Equal([looseNew, loose], await PageIds(member, MemUrl(spaceId, "/media?unfiled=true")));
        Assert.Equal(5, (await PageIds(member, MemUrl(spaceId, "/media?unfiled=false"))).Count);
        Assert.Empty(await PageIds(member, MemUrl(spaceId, $"/media?albumId={Guid.NewGuid()}")));

        var from = Uri.EscapeDataString(Base.AddDays(2).ToString("O"));
        var to = Uri.EscapeDataString(Base.AddDays(10).ToString("O"));
        Assert.Equal([looseNew, inAlbumNew, inOther, loose], await PageIds(member, MemUrl(spaceId, $"/media?from={from}")));
        Assert.Equal([inOther, loose], await PageIds(member, MemUrl(spaceId, $"/media?from={from}&to={to}")));
        Assert.Equal([inAlbumOld, loose, inOther], await PageIds(member, MemUrl(spaceId, $"/media?to={to}&order=asc")));
    }

    [Fact]
    public async Task Update_is_partial_omitted_keeps_and_null_clears()
    {
        var (_, _, member, _, spaceId) = await MemorySpace();
        var album = await CreateAlbumId(member, spaceId);
        var created = await AddMedia(member, spaceId, Base, album, "first");
        var id = created.GetProperty("id").GetGuid();
        var url = MemUrl(spaceId, $"/media/{id}");

        var untouched = await PutRaw(member, url, "{}");
        Assert.Equal(HttpStatusCode.OK, untouched.StatusCode);
        var body = await Body(untouched);
        Assert.Equal("first", body.GetProperty("caption").GetString());
        Assert.Equal(album, body.GetProperty("albumId").GetGuid());
        Assert.Equal(Base, body.GetProperty("takenAt").GetDateTimeOffset());

        body = await Body(await PutRaw(member, url, "{\"caption\":\"second\"}"));
        Assert.Equal("second", body.GetProperty("caption").GetString());
        Assert.Equal(album, body.GetProperty("albumId").GetGuid());

        body = await Body(await PutRaw(member, url, $"{{\"takenAt\":\"{Base.AddYears(1):O}\"}}"));
        Assert.Equal(Base.AddYears(1), body.GetProperty("takenAt").GetDateTimeOffset());
        Assert.Equal("second", body.GetProperty("caption").GetString());

        body = await Body(await PutRaw(member, url, "{\"albumId\":null}"));
        Assert.Equal(JsonValueKind.Null, body.GetProperty("albumId").ValueKind);
        Assert.Equal("second", body.GetProperty("caption").GetString());

        body = await Body(await PutRaw(member, url, $"{{\"albumId\":\"{album}\"}}"));
        Assert.Equal(album, body.GetProperty("albumId").GetGuid());

        body = await Body(await PutRaw(member, url, "{\"caption\":null}"));
        Assert.Equal(JsonValueKind.Null, body.GetProperty("caption").ValueKind);
        Assert.Equal(album, body.GetProperty("albumId").GetGuid());

        body = await Body(await PutRaw(member, url, "{\"caption\":\"   \"}"));
        Assert.Equal(JsonValueKind.Null, body.GetProperty("caption").ValueKind);
        Assert.True(await AuditContains("memory.media_updated", spaceId));
    }

    [Fact]
    public async Task Update_rejects_invalid_values()
    {
        var (owner, _, member, _, spaceId) = await MemorySpace();
        var elsewhere = await CreateSpace(owner, name: "Elsewhere");
        var foreignAlbum = await CreateAlbumId(owner, elsewhere);
        var id = await AddMediaId(member, spaceId, Base);
        var url = MemUrl(spaceId, $"/media/{id}");

        Assert.Equal(HttpStatusCode.BadRequest, (await PutRaw(member, url, $"{{\"caption\":\"{new string('x', 501)}\"}}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PutRaw(member, url, "{\"caption\":5}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PutRaw(member, url, "{\"takenAt\":null}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PutRaw(member, url, "{\"takenAt\":\"not a date\"}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PutRaw(member, url, $"{{\"takenAt\":\"{DateTimeOffset.UtcNow.AddDays(3):O}\"}}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PutRaw(member, url, "{\"takenAt\":\"1850-01-01T00:00:00Z\"}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PutRaw(member, url, $"{{\"albumId\":\"{foreignAlbum}\"}}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PutRaw(member, url, "{\"albumId\":\"nope\"}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PutRaw(member, url, "[]")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PutRaw(member, MemUrl(spaceId, $"/media/{Guid.NewGuid()}"), "{}")).StatusCode);
        var unchanged = await GetOk(member, url);
        Assert.Equal(Base, unchanged.GetProperty("takenAt").GetDateTimeOffset());
    }

    [Fact]
    public async Task Highlights_are_the_six_newest_images_only()
    {
        var (_, _, member, other, spaceId) = await MemorySpace();
        var images = new List<Guid>();
        for (var day = 0; day < 8; day++)
        {
            images.Add(await AddMediaId(member, spaceId, Base.AddDays(day)));
        }

        await AddMedia(other, spaceId, Base.AddDays(30), video: true);
        var deleted = await AddMediaId(other, spaceId, Base.AddDays(40));
        Assert.Equal(HttpStatusCode.NoContent, (await other.Client.DeleteAsync(MemUrl(spaceId, $"/media/{deleted}"))).StatusCode);

        var highlights = await GetOk(other, MemUrl(spaceId, "/highlights"));
        var ids = highlights.EnumerateArray().Select(item => item.GetProperty("id").GetGuid()).ToList();

        Assert.Equal(images.AsEnumerable().Reverse().Take(6), ids);
        Assert.All(highlights.EnumerateArray(), item => Assert.Equal("Image", item.GetProperty("kind").GetString()));
    }

    [Fact]
    public async Task Highlights_include_thumbnails_when_available()
    {
        var (_, _, member, _, spaceId) = await MemorySpace();
        await AddMedia(member, spaceId, Base, thumbnail: true);

        var highlights = await GetOk(member, MemUrl(spaceId, "/highlights"));

        Assert.NotEqual(JsonValueKind.Null, highlights[0].GetProperty("thumbnailUrl").ValueKind);
    }

    [Fact]
    public async Task Memories_module_can_be_disabled_per_space()
    {
        var (owner, _, member, _, spaceId) = await MemorySpace();
        await AddMedia(member, spaceId);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.PutAsJsonAsync($"/api/spaces/{spaceId}/modules/memories", new { enabled = false })).StatusCode);

        foreach (var path in new[] { "/media", "/albums", "/highlights" })
        {
            var response = await member.Client.GetAsync(MemUrl(spaceId, path));
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal("module_disabled", await ErrorCode(response));
        }

        Assert.Equal(HttpStatusCode.NotFound, (await member.Client.PostAsJsonAsync(MemUrl(spaceId, "/albums"), new { title = "x" })).StatusCode);
    }

    [Fact]
    public async Task Soft_deleted_rows_stay_in_the_database_but_leave_every_listing()
    {
        var (_, _, member, _, spaceId) = await MemorySpace();
        var id = await AddMediaId(member, spaceId, Base);

        Assert.Equal(HttpStatusCode.NoContent, (await member.Client.DeleteAsync(MemUrl(spaceId, $"/media/{id}"))).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await member.Client.GetAsync(MemUrl(spaceId, $"/media/{id}"))).StatusCode);
        Assert.Empty(await PageIds(member, MemUrl(spaceId, "/media")));
        Assert.True(await WithDb(db => db.MediaItems.AnyAsync(item => item.Id == id && item.DeletedAt != null)));
    }
}
