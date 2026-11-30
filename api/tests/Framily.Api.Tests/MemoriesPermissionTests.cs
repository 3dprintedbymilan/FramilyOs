using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Framily.Api.Tests;

public sealed class MemoriesPermissionTests : MemoriesTestBase
{
    private static readonly DateTimeOffset Base = new(2023, 5, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Non_members_get_404_everywhere_and_signed_out_get_401()
    {
        var (_, _, member, _, spaceId) = await MemorySpace();
        var outsider = await NewUser();
        var mediaId = await AddMediaId(member, spaceId, Base);
        var albumId = await CreateAlbumId(member, spaceId);
        var anonymous = NewClient();

        var calls = new List<(HttpMethod Method, string Path, object? Body)>
        {
            (HttpMethod.Get, "/media", null),
            (HttpMethod.Post, "/media", new { key = "x" }),
            (HttpMethod.Get, $"/media/{mediaId}", null),
            (HttpMethod.Put, $"/media/{mediaId}", new { caption = "x" }),
            (HttpMethod.Delete, $"/media/{mediaId}", null),
            (HttpMethod.Get, "/highlights", null),
            (HttpMethod.Post, $"/media/{mediaId}/removal-request", new { }),
            (HttpMethod.Get, "/albums", null),
            (HttpMethod.Post, "/albums", new { title = "x" }),
            (HttpMethod.Get, $"/albums/{albumId}", null),
            (HttpMethod.Put, $"/albums/{albumId}", new { title = "x" }),
            (HttpMethod.Delete, $"/albums/{albumId}", null),
        };

        foreach (var (method, path, body) in calls)
        {
            var request = new HttpRequestMessage(method, MemUrl(spaceId, path)) { Content = body is null ? null : JsonContent.Create(body) };
            var denied = await outsider.Client.SendAsync(request);
            Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
            Assert.Equal("not_found", await ErrorCode(denied));

            var signedOut = await anonymous.SendAsync(new HttpRequestMessage(method, MemUrl(spaceId, path)) { Content = body is null ? null : JsonContent.Create(body) });
            Assert.Equal(HttpStatusCode.Unauthorized, signedOut.StatusCode);
        }
    }

    [Fact]
    public async Task Only_the_uploader_and_admins_edit_or_delete_media()
    {
        var (owner, admin, member, other, spaceId) = await MemorySpace();
        var created = await AddMedia(member, spaceId, Base);
        var id = created.GetProperty("id").GetGuid();
        var url = MemUrl(spaceId, $"/media/{id}");

        var forbiddenPut = await other.Client.PutAsJsonAsync(url, new { caption = "mine now" });
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenPut.StatusCode);
        Assert.Equal("forbidden", await ErrorCode(forbiddenPut));
        Assert.Equal(HttpStatusCode.Forbidden, (await other.Client.DeleteAsync(url)).StatusCode);

        foreach (var (user, expected) in new[] { (member, true), (admin, true), (owner, true), (other, false) })
        {
            var view = await GetOk(user, url);
            Assert.Equal(expected, view.GetProperty("canManage").GetBoolean());
        }

        Assert.Equal(HttpStatusCode.OK, (await admin.Client.PutAsJsonAsync(url, new { caption = "by admin" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.Client.PutAsJsonAsync(url, new { caption = "by owner" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.DeleteAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await member.Client.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await member.Client.DeleteAsync(url)).StatusCode);
    }

    [Fact]
    public async Task An_admin_can_delete_and_the_uploader_can_delete()
    {
        var (_, admin, member, _, spaceId) = await MemorySpace();
        var first = await AddMediaId(member, spaceId, Base);
        var second = await AddMediaId(member, spaceId, Base.AddDays(1));

        Assert.Equal(HttpStatusCode.NoContent, (await admin.Client.DeleteAsync(MemUrl(spaceId, $"/media/{first}"))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await member.Client.DeleteAsync(MemUrl(spaceId, $"/media/{second}"))).StatusCode);
        Assert.True(await AuditContains("memory.media_deleted", spaceId));
    }

    [Fact]
    public async Task Moving_media_between_albums_follows_the_ownership_rules()
    {
        var (owner, admin, member, other, spaceId) = await MemorySpace();
        var ownersAlbum = await CreateAlbumId(owner, spaceId, "Owners");
        var secondAlbum = await CreateAlbumId(other, spaceId, "Others");
        var id = await AddMediaId(member, spaceId, Base);
        var url = MemUrl(spaceId, $"/media/{id}");

        var into = await member.Client.PutAsJsonAsync(url, new { albumId = ownersAlbum });
        Assert.Equal(HttpStatusCode.OK, into.StatusCode);
        Assert.Equal(ownersAlbum, (await Body(into)).GetProperty("albumId").GetGuid());

        Assert.Equal(HttpStatusCode.Forbidden, (await other.Client.PutAsJsonAsync(url, new { albumId = secondAlbum })).StatusCode);
        Assert.Equal(ownersAlbum, (await GetOk(member, url)).GetProperty("albumId").GetGuid());

        Assert.Equal(HttpStatusCode.OK, (await admin.Client.PutAsJsonAsync(url, new { albumId = secondAlbum })).StatusCode);
        Assert.Equal(secondAlbum, (await GetOk(member, url)).GetProperty("albumId").GetGuid());
        Assert.Equal(1, (await GetOk(member, MemUrl(spaceId, $"/albums/{secondAlbum}"))).GetProperty("mediaCount").GetInt32());
        Assert.Equal(0, (await GetOk(member, MemUrl(spaceId, $"/albums/{ownersAlbum}"))).GetProperty("mediaCount").GetInt32());
    }

    [Fact]
    public async Task Album_management_is_for_the_creator_and_admins()
    {
        var (owner, admin, member, other, spaceId) = await MemorySpace();
        var album = await CreateAlbum(member, spaceId, "Holiday", "Sun");
        var id = album.GetProperty("id").GetGuid();
        var url = MemUrl(spaceId, $"/albums/{id}");

        Assert.True(album.GetProperty("canManage").GetBoolean());
        Assert.False((await GetOk(other, url)).GetProperty("canManage").GetBoolean());
        Assert.True((await GetOk(admin, url)).GetProperty("canManage").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden, (await other.Client.PutAsJsonAsync(url, new { title = "Hijack" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await other.Client.DeleteAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.Client.PutAsJsonAsync(url, new { title = "Renamed" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.DeleteAsync(url)).StatusCode);
    }

    [Fact]
    public async Task Removal_requests_notify_the_uploader_and_admins_but_not_the_requester()
    {
        var (owner, admin, member, other, spaceId) = await MemorySpace();
        var id = await AddMediaId(member, spaceId, Base);
        var url = MemUrl(spaceId, $"/media/{id}/removal-request");

        var response = await other.Client.PostAsJsonAsync(url, new { reason = "That is me in the background" });
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);

        var rows = await Notifications("memory.removal_requested");
        Assert.Equal(new[] { owner.Id, admin.Id, member.Id }.Order(), rows.Select(row => row.UserId).Order());
        Assert.All(rows, row =>
        {
            Assert.Equal(spaceId, row.SpaceId);
            var payload = JsonDocument.Parse(row.PayloadJson).RootElement;
            Assert.Equal(id, payload.GetProperty("mediaId").GetGuid());
            Assert.Equal("Family album", payload.GetProperty("spaceName").GetString());
            Assert.False(string.IsNullOrEmpty(payload.GetProperty("requestedBy").GetString()));
        });
        Assert.True(await AuditContains("memory.removal_requested", spaceId));
    }

    [Fact]
    public async Task Removal_requests_by_an_admin_skip_the_admin_and_by_the_uploader_only_reach_admins()
    {
        var (owner, admin, member, _, spaceId) = await MemorySpace();
        var id = await AddMediaId(member, spaceId, Base);
        var url = MemUrl(spaceId, $"/media/{id}/removal-request");

        Assert.Equal(HttpStatusCode.Accepted, (await admin.Client.PostAsync(url, null)).StatusCode);
        Assert.Equal(new[] { owner.Id, member.Id }.Order(), (await Notifications("memory.removal_requested")).Select(row => row.UserId).Order());

        Assert.Equal(HttpStatusCode.Accepted, (await member.Client.PostAsync(url, null)).StatusCode);
        Assert.Equal(2, (await Notifications("memory.removal_requested", owner.Id)).Count);
        Assert.Single(await Notifications("memory.removal_requested", admin.Id));
        Assert.Single(await Notifications("memory.removal_requested", member.Id));
    }

    [Fact]
    public async Task A_second_pending_request_by_the_same_member_conflicts()
    {
        var (_, _, member, other, spaceId) = await MemorySpace();
        var id = await AddMediaId(member, spaceId, Base);
        var url = MemUrl(spaceId, $"/media/{id}/removal-request");

        Assert.Equal(HttpStatusCode.Accepted, (await other.Client.PostAsync(url, null)).StatusCode);
        var again = await other.Client.PostAsJsonAsync(url, new { reason = "please" });

        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("already_requested", await ErrorCode(again));
        Assert.Equal(3, (await Notifications("memory.removal_requested")).Count);
    }

    [Fact]
    public async Task Removal_request_validates_reason_and_media()
    {
        var (_, _, member, other, spaceId) = await MemorySpace();
        var id = await AddMediaId(member, spaceId, Base);

        Assert.Equal(HttpStatusCode.BadRequest, (await other.Client.PostAsJsonAsync(MemUrl(spaceId, $"/media/{id}/removal-request"), new { reason = new string('x', 301) })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.PostAsync(MemUrl(spaceId, $"/media/{Guid.NewGuid()}/removal-request"), null)).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await other.Client.PostAsJsonAsync(MemUrl(spaceId, $"/media/{id}/removal-request"), new { reason = new string('x', 300) })).StatusCode);
    }
}
