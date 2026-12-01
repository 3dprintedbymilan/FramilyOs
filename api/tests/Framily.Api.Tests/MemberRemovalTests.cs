using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Tests;

public sealed class MemberRemovalTests : SecurityTestBase
{
    private static string Space(Guid id, string path = "") => $"/api/spaces/{id}{path}";

    private static async Task<JsonElement> Page(TestUser user, string url) =>
        await user.Client.GetFromJsonAsync<JsonElement>(url);

    [Fact]
    public async Task A_removed_member_immediately_loses_feed_events_and_memories_without_signing_in_again()
    {
        var world = await BuildWorld();
        var victim = world.Victim;
        Assert.Equal(HttpStatusCode.OK, (await victim.Client.GetAsync(Space(world.SpaceId, "/feed/posts"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await victim.Client.GetAsync(Space(world.SpaceId, "/events"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await victim.Client.GetAsync(Space(world.SpaceId, "/memories/media"))).StatusCode);

        await RemoveFromSpace(world.Admin, world.SpaceId, victim);

        await AssertNotFoundProblem(await victim.Client.GetAsync(Space(world.SpaceId)), "space detail");
        await AssertNotFoundProblem(await victim.Client.GetAsync(Space(world.SpaceId, "/members")), "members");
        await AssertNotFoundProblem(await victim.Client.GetAsync(Space(world.SpaceId, "/feed/posts")), "read feed");
        await AssertNotFoundProblem(await victim.Client.GetAsync(Space(world.SpaceId, $"/feed/posts/{world.PostId}")), "read own old post");
        await AssertNotFoundProblem(await victim.Client.PostAsJsonAsync(Space(world.SpaceId, "/feed/posts"), new { text = "still here?" }), "write feed");
        await AssertNotFoundProblem(await victim.Client.PostAsJsonAsync(Space(world.SpaceId, $"/feed/posts/{world.PostId}/comments"), new { text = "hello" }), "comment");
        await AssertNotFoundProblem(await victim.Client.GetAsync(Space(world.SpaceId, "/events")), "events");
        await AssertNotFoundProblem(await victim.Client.PutAsJsonAsync(Space(world.SpaceId, $"/events/{world.EventId}/rsvp"), new { status = "Going" }), "rsvp");
        await AssertNotFoundProblem(await victim.Client.GetAsync(Space(world.SpaceId, "/memories/media")), "media");
        await AssertNotFoundProblem(await victim.Client.GetAsync(Space(world.SpaceId, $"/memories/albums/{world.AlbumId}")), "own album");
        await AssertNotFoundProblem(await victim.Client.DeleteAsync(Space(world.SpaceId, $"/memories/media/{world.MediaId}")), "delete own media");
        await AssertNotFoundProblem(
            await victim.Client.PostAsJsonAsync(Space(world.SpaceId, "/media/upload-url"), new { contentType = "image/jpeg", sizeBytes = 100 }), "upload url");
        Assert.Contains(world.MediaKey, Factory.Storage.Keys);

        Assert.DoesNotContain(
            (await Page(victim, "/api/spaces")).EnumerateArray(), space => space.GetProperty("id").GetGuid() == world.SpaceId);
        Assert.DoesNotContain(SecretText, await victim.Client.GetStringAsync("/api/feed/updates"));
        Assert.Equal(0, (await Page(victim, "/api/events/upcoming")).GetArrayLength());
        Assert.DoesNotContain(
            (await Page(world.Owner, Space(world.SpaceId, "/members"))).EnumerateArray(), member => member.GetProperty("userId").GetGuid() == victim.Id);
    }

    [Fact]
    public async Task A_removed_members_notifications_for_that_space_disappear_while_other_spaces_stay()
    {
        var world = await BuildWorld();
        var victim = world.Victim;
        var otherSpace = await CreateSpace(world.Owner, name: "Other space");
        await JoinSpace(world.Owner, otherSpace, victim);
        await CreatedBody(world.Owner, Space(otherSpace, "/events"), EventPayload("Other space event"));

        var before = await Page(victim, "/api/notifications");
        var spaceNotifications = before.GetProperty("items").EnumerateArray().Where(item => item.GetProperty("spaceId").GetGuid() == world.SpaceId).ToList();
        Assert.True(spaceNotifications.Count >= 2, "the victim should have notifications from the space before removal");
        var notificationId = spaceNotifications[0].GetProperty("id").GetGuid();
        var unreadBefore = (await Page(victim, "/api/notifications/unread-count")).GetProperty("count").GetInt32();

        await RemoveFromSpace(world.Owner, world.SpaceId, victim);

        var after = await Page(victim, "/api/notifications");
        var items = after.GetProperty("items").EnumerateArray().ToList();
        Assert.DoesNotContain(items, item => item.GetProperty("spaceId").GetGuid() == world.SpaceId);
        Assert.Contains(items, item => item.GetProperty("spaceId").GetGuid() == otherSpace);
        Assert.DoesNotContain(SecretText, after.ToString());
        Assert.Equal(unreadBefore - spaceNotifications.Count, (await Page(victim, "/api/notifications/unread-count")).GetProperty("count").GetInt32());

        await AssertNotFoundProblem(await victim.Client.PostAsync($"/api/notifications/{notificationId}/read", null), "mark read", null);
        await AssertNotFoundProblem(await victim.Client.DeleteAsync($"/api/notifications/{notificationId}"), "delete", null);
        Assert.Equal(HttpStatusCode.NoContent, (await victim.Client.PostAsync("/api/notifications/read-all", null)).StatusCode);
        Assert.NotEmpty(await NotificationRows(victim.Id, world.SpaceId));

        var comment = await world.Owner.Client.PostAsJsonAsync(Space(world.SpaceId, $"/feed/posts/{world.PostId}/comments"), new { text = "after removal" });
        Assert.Equal(HttpStatusCode.Created, comment.StatusCode);
        await CreatedBody(world.Owner, Space(world.SpaceId, "/events"), EventPayload("After removal"));
        var latest = (await Page(victim, "/api/notifications")).GetProperty("items").EnumerateArray().Where(item => item.GetProperty("spaceId").GetGuid() == world.SpaceId);
        Assert.Empty(latest);
    }

    [Fact]
    public async Task Rejoining_restores_access_to_the_space_which_proves_the_404_was_membership_and_not_deleted_data()
    {
        var world = await BuildWorld();
        await RemoveFromSpace(world.Owner, world.SpaceId, world.Victim);
        await AssertNotFoundProblem(await world.Victim.Client.GetAsync(Space(world.SpaceId, "/feed/posts")), "removed");

        var (_, code) = await CreateSpaceInvite(world.Owner, world.SpaceId);
        Assert.Equal(HttpStatusCode.OK, (await JoinWith(world.Victim, code)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await world.Victim.Client.GetAsync(Space(world.SpaceId, "/feed/posts"))).StatusCode);
    }

    [Fact]
    public async Task Leaving_a_space_has_the_same_effect_as_being_removed()
    {
        var world = await BuildWorld();
        Assert.Equal(HttpStatusCode.NoContent, (await world.Victim.Client.PostAsync(Space(world.SpaceId, "/leave"), null)).StatusCode);
        await AssertNotFoundProblem(await world.Victim.Client.GetAsync(Space(world.SpaceId, "/feed/posts")), "feed");
        await AssertNotFoundProblem(await world.Victim.Client.GetAsync(Space(world.SpaceId, "/events")), "events");
        await AssertNotFoundProblem(await world.Victim.Client.GetAsync(Space(world.SpaceId, "/memories/media")), "memories");
        Assert.DoesNotContain(
            (await Page(world.Victim, "/api/notifications")).GetProperty("items").EnumerateArray(), item => item.GetProperty("spaceId").GetGuid() == world.SpaceId);
    }

    [Fact]
    public async Task A_demoted_admin_loses_admin_routes_on_the_next_request()
    {
        var world = await BuildWorld();
        var before = await world.Admin.Client.PostAsJsonAsync(Space(world.SpaceId, "/invites"), new { maxUses = 1, expiresInDays = 1 });
        Assert.Equal(HttpStatusCode.Created, before.StatusCode);

        var demote = await world.Owner.Client.PutAsJsonAsync(Space(world.SpaceId, $"/members/{world.Admin.Id}/role"), new { role = "Member" });
        Assert.Equal(HttpStatusCode.NoContent, demote.StatusCode);

        var after = await world.Admin.Client.PostAsJsonAsync(Space(world.SpaceId, "/invites"), new { maxUses = 1, expiresInDays = 1 });
        Assert.Equal(HttpStatusCode.Forbidden, after.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await world.Admin.Client.GetAsync(Space(world.SpaceId, "/invites"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await world.Admin.Client.DeleteAsync(Space(world.SpaceId, $"/members/{world.Member.Id}"))).StatusCode);
    }

    [Fact]
    public async Task Once_the_last_member_leaves_the_space_and_all_its_content_are_gone_for_everyone()
    {
        var owner = await NewUser();
        var spaceId = await CreateSpace(owner);
        var post = await CreatedBody(owner, Space(spaceId, "/feed/posts"), new { text = "solo" });
        var postId = post.GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.PostAsync(Space(spaceId, "/leave"), null)).StatusCode);

        await AssertNotFoundProblem(await owner.Client.GetAsync(Space(spaceId, $"/feed/posts/{postId}")), "post of deleted space");
        Assert.Empty(await WithDb(db => db.Posts.Where(row => row.SpaceId == spaceId).ToListAsync()));
    }

    [Fact]
    public async Task A_deleted_account_cannot_use_its_old_session_cookie()
    {
        var user = await NewUser();
        Assert.Equal(HttpStatusCode.OK, (await user.Client.GetAsync("/api/accounts/me")).StatusCode);
        var delete = await SendRaw(user.Client, HttpMethod.Delete, "/api/accounts/me", $"{{\"password\":\"{StrongPassword}\"}}");
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await user.Client.GetAsync("/api/accounts/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await user.Client.GetAsync("/api/spaces")).StatusCode);
    }

    [Fact]
    public async Task A_password_reset_ends_sessions_that_were_signed_in_before_it()
    {
        var user = await NewUser();
        var stolen = NewClient();
        Assert.Equal(HttpStatusCode.NoContent, (await Login(stolen, user.Email)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await stolen.GetAsync("/api/accounts/me")).StatusCode);

        var forgot = await NewClient().PostAsJsonAsync("/api/accounts/password/forgot", new { email = user.Email });
        Assert.Equal(HttpStatusCode.Accepted, forgot.StatusCode);
        var token = QueryValue(Factory.Emails.LastLink(user.Email, "reset"), "token");
        var reset = await NewClient().PostAsJsonAsync("/api/accounts/password/reset", new { email = user.Email, token, newPassword = "a brand new password" });
        Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await stolen.GetAsync("/api/accounts/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await user.Client.GetAsync("/api/accounts/me")).StatusCode);
    }
}
