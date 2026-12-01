using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Framily.Api.Shared.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Tests;

public sealed class PrivateContentAccessTests : SecurityTestBase
{
    private static string Space(Guid id, string path = "") => $"/api/spaces/{id}{path}";

    [Fact]
    public async Task Members_see_posts_and_signed_image_urls_but_an_outsider_gets_404_and_no_content()
    {
        var world = await BuildWorld();
        var outsider = await NewUser();

        var memberView = await world.Member.Client.GetStringAsync(Space(world.SpaceId, "/feed/posts"));
        Assert.Contains(SecretText, memberView);
        Assert.Contains("storage.test/download/", memberView);

        foreach (var path in new[]
        {
            "/feed/posts",
            $"/feed/posts/{world.PostId}",
            $"/feed/posts/{world.PostId}/comments",
            $"/feed/posts?cursor=anything",
        })
        {
            var response = await outsider.Client.GetAsync(Space(world.SpaceId, path));
            await AssertNotFoundProblem(response, "outsider GET " + path);
            var text = await response.Content.ReadAsStringAsync();
            Assert.DoesNotContain(SecretText, text);
            Assert.DoesNotContain("storage.test", text);
        }

        var comment = await outsider.Client.PostAsJsonAsync(Space(world.SpaceId, $"/feed/posts/{world.PostId}/comments"), new { text = "let me in" });
        await AssertNotFoundProblem(comment, "outsider comment");
        var react = await outsider.Client.PutAsync(Space(world.SpaceId, $"/feed/posts/{world.PostId}/reactions/{Uri.EscapeDataString("\U0001F44D")}"), null);
        await AssertNotFoundProblem(react, "outsider reaction");
        Assert.Empty(await WithDb(db => db.Comments.Where(row => row.AuthorId == outsider.Id).ToListAsync()));
        Assert.Empty(await WithDb(db => db.Reactions.Where(row => row.UserId == outsider.Id).ToListAsync()));
    }

    [Fact]
    public async Task An_outsider_cannot_open_read_rsvp_to_or_delete_an_event_by_its_url()
    {
        var world = await BuildWorld();
        var outsider = await NewUser();
        var url = Space(world.SpaceId, $"/events/{world.EventId}");

        await AssertNotFoundProblem(await outsider.Client.GetAsync(url), "event detail");
        await AssertNotFoundProblem(await outsider.Client.GetAsync(url + "/attendees"), "attendees");
        await AssertNotFoundProblem(await outsider.Client.GetAsync(Space(world.SpaceId, "/events")), "event list");
        await AssertNotFoundProblem(await outsider.Client.PutAsJsonAsync(url + "/rsvp", new { status = "Going" }), "rsvp");
        await AssertNotFoundProblem(await outsider.Client.DeleteAsync(url), "delete");

        Assert.Empty(await WithDb(db => db.EventRsvps.Where(row => row.UserId == outsider.Id).ToListAsync()));
        Assert.Equal(HttpStatusCode.OK, (await world.Victim.Client.GetAsync(url)).StatusCode);

        var upcoming = await outsider.Client.GetFromJsonAsync<JsonElement>("/api/events/upcoming");
        Assert.Equal(0, upcoming.GetArrayLength());
    }

    [Fact]
    public async Task An_outsider_cannot_see_memories_media_or_albums_or_ask_to_remove_media()
    {
        var world = await BuildWorld();
        var outsider = await NewUser();

        var memberView = await world.Member.Client.GetStringAsync(Space(world.SpaceId, $"/memories/media/{world.MediaId}"));
        Assert.Contains("storage.test/download/", memberView);

        foreach (var path in new[]
        {
            "/memories/media",
            $"/memories/media/{world.MediaId}",
            "/memories/highlights",
            "/memories/albums",
            $"/memories/albums/{world.AlbumId}",
        })
        {
            var response = await outsider.Client.GetAsync(Space(world.SpaceId, path));
            await AssertNotFoundProblem(response, "outsider GET " + path);
            Assert.DoesNotContain("storage.test", await response.Content.ReadAsStringAsync());
        }

        var removal = await outsider.Client.PostAsJsonAsync(Space(world.SpaceId, $"/memories/media/{world.MediaId}/removal-request"), new { reason = "mine" });
        await AssertNotFoundProblem(removal, "removal request");
        Assert.Empty(await WithDb(db => db.RemovalRequests.Where(row => row.RequesterId == outsider.Id).ToListAsync()));
        Assert.Contains(world.MediaKey, Factory.Storage.Keys);
    }

    [Fact]
    public async Task An_outsider_cannot_get_an_upload_url_so_no_object_key_of_the_space_is_ever_issued_to_them()
    {
        var world = await BuildWorld();
        var outsider = await NewUser();
        var response = await outsider.Client.PostAsJsonAsync(Space(world.SpaceId, "/media/upload-url"), new { contentType = "image/jpeg", sizeBytes = 100 });
        await AssertNotFoundProblem(response, "upload url");
    }

    [Fact]
    public async Task Aggregate_endpoints_only_contain_what_the_caller_is_a_member_of()
    {
        var world = await BuildWorld();
        var outsider = await NewUser();

        var spaces = await outsider.Client.GetStringAsync("/api/spaces");
        var updates = await outsider.Client.GetStringAsync("/api/feed/updates");
        var notifications = await outsider.Client.GetStringAsync("/api/notifications");
        var export = await outsider.Client.GetStringAsync("/api/accounts/me/export");
        foreach (var text in new[] { spaces, updates, notifications, export })
        {
            Assert.DoesNotContain(SecretText, text);
            Assert.DoesNotContain(world.SpaceId.ToString(), text);
        }

        var memberUpdates = await world.Member.Client.GetStringAsync("/api/feed/updates");
        Assert.Contains(SecretText, memberUpdates);
    }

    [Fact]
    public async Task Member_lists_and_the_public_invite_preview_never_expose_email_addresses()
    {
        var world = await BuildWorld();
        var members = await world.Member.Client.GetStringAsync(Space(world.SpaceId, "/members"));
        Assert.DoesNotContain("@", members);
        Assert.DoesNotContain(world.Owner.Email, members);

        var (_, code) = await CreateSpaceInvite(world.Admin, world.SpaceId);
        var preview = await NewClient().GetStringAsync($"/api/spaces/invites/{code}");
        Assert.DoesNotContain("@", preview);
        Assert.DoesNotContain(world.SpaceId.ToString(), preview);
        using var document = JsonDocument.Parse(preview);
        Assert.Equal(
            ["alreadyMember", "inviterDisplayName", "memberCount", "spaceName", "type"],
            document.RootElement.EnumerateObject().Select(property => property.Name).Order().ToArray());
    }

    [Fact]
    public async Task A_post_edited_or_deleted_by_a_member_is_not_reachable_by_id_afterwards()
    {
        var world = await BuildWorld();
        var delete = await world.Victim.Client.DeleteAsync(Space(world.SpaceId, $"/feed/posts/{world.PostId}"));
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        await AssertNotFoundProblem(await world.Owner.Client.GetAsync(Space(world.SpaceId, $"/feed/posts/{world.PostId}")), "deleted post");
        await AssertNotFoundProblem(await world.Owner.Client.GetAsync(Space(world.SpaceId, $"/feed/posts/{world.PostId}/comments")), "comments of deleted post");

        var deleteMedia = await world.Victim.Client.DeleteAsync(Space(world.SpaceId, $"/memories/media/{world.MediaId}"));
        Assert.Equal(HttpStatusCode.NoContent, deleteMedia.StatusCode);
        await AssertNotFoundProblem(await world.Owner.Client.GetAsync(Space(world.SpaceId, $"/memories/media/{world.MediaId}")), "deleted media");
        Assert.DoesNotContain(world.MediaKey, Factory.Storage.Keys);
    }
}
