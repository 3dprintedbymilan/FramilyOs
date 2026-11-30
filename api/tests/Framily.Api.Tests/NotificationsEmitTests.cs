using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Tests;

public sealed class NotificationsEmitTests : NotificationsTestBase
{
    [Fact]
    public async Task Commenting_on_your_own_post_notifies_nobody()
    {
        var (_, _, member, _, spaceId) = await FeedSpace();
        var post = await CreatePost(member, spaceId);

        await CreateComment(member, spaceId, post.GetProperty("id").GetGuid());

        Assert.Empty(await Rows("feed.comment"));
    }

    [Fact]
    public async Task Commenting_on_someone_elses_post_notifies_only_the_author_with_the_contract_payload()
    {
        var (owner, _, member, other, spaceId) = await FeedSpace();
        var post = await CreatePost(member, spaceId);
        var postId = post.GetProperty("id").GetGuid();

        var comment = await CreateComment(other, spaceId, postId, "Looks great!");
        await CreateComment(owner, spaceId, postId, "Agreed");

        var rows = await Rows("feed.comment");
        Assert.Equal(2, rows.Count);
        Assert.All(rows, row =>
        {
            Assert.Equal(member.Id, row.UserId);
            Assert.Equal(spaceId, row.SpaceId);
            Assert.Null(row.ReadAt);
        });
        var payload = JsonDocument.Parse(rows[0].PayloadJson).RootElement;
        Assert.Equal(postId, payload.GetProperty("postId").GetGuid());
        Assert.Equal(comment.GetProperty("id").GetGuid(), payload.GetProperty("commentId").GetGuid());
        Assert.Equal("Test space", payload.GetProperty("spaceName").GetString());
        Assert.Equal("Test User", payload.GetProperty("commenterName").GetString());
        Assert.Equal("Looks great!", payload.GetProperty("excerpt").GetString());

        var listed = (await ListPage(member)).GetProperty("items")[0];
        Assert.Equal("feed.comment", listed.GetProperty("type").GetString());
        Assert.Equal(1, (await ListPage(member)).GetProperty("items").EnumerateArray().Count(item => item.GetProperty("payload").GetProperty("excerpt").GetString() == "Looks great!"));
    }

    [Fact]
    public async Task Long_comments_are_cut_to_a_140_character_excerpt()
    {
        var (_, _, member, other, spaceId) = await FeedSpace();
        var post = await CreatePost(member, spaceId);

        await CreateComment(other, spaceId, post.GetProperty("id").GetGuid(), new string('a', 600));

        var excerpt = JsonDocument.Parse((await Rows("feed.comment")).Single().PayloadJson).RootElement.GetProperty("excerpt").GetString()!;
        Assert.Equal(140, excerpt.Length);
    }

    [Fact]
    public async Task Rejected_comments_do_not_notify()
    {
        var (_, _, member, other, spaceId) = await FeedSpace();
        var post = await CreatePost(member, spaceId);

        var response = await other.Client.PostAsJsonAsync(FeedUrl(spaceId, $"/posts/{post.GetProperty("id").GetGuid()}/comments"), new { text = "" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(await Rows("feed.comment"));
    }

    [Fact]
    public async Task Joining_notifies_owner_and_admins_but_not_members_or_the_joiner()
    {
        var owner = await NewUser();
        var admin = await NewUser();
        var member = await NewUser();
        var joiner = await NewUser();
        var spaceId = await CreateSpace(owner, name: "Club");
        await JoinSpace(owner, spaceId, admin, "Admin");
        await JoinSpace(owner, spaceId, member);
        var before = (await Rows("space.member_joined")).Count;

        await JoinSpace(owner, spaceId, joiner);

        var rows = (await Rows("space.member_joined")).Skip(before).ToList();
        Assert.Equal(new[] { owner.Id, admin.Id }.Order(), rows.Select(row => row.UserId).Order());
        Assert.All(rows, row =>
        {
            Assert.Equal(spaceId, row.SpaceId);
            var payload = JsonDocument.Parse(row.PayloadJson).RootElement;
            Assert.Equal("Club", payload.GetProperty("spaceName").GetString());
            Assert.Equal("Test User", payload.GetProperty("memberName").GetString());
        });
        Assert.Empty(await Rows("space.member_joined", joiner.Id));
        Assert.Empty(await Rows("space.member_joined", member.Id));
    }

    [Fact]
    public async Task A_repeated_join_by_an_existing_member_creates_no_duplicate()
    {
        var owner = await NewUser();
        var joiner = await NewUser();
        var spaceId = await CreateSpace(owner);
        await JoinSpace(owner, spaceId, joiner);
        var count = (await Rows("space.member_joined")).Count;
        Assert.Equal(1, count);

        var (_, secondCode) = await CreateSpaceInvite(owner, spaceId);
        Assert.Equal(HttpStatusCode.OK, (await JoinWith(joiner, secondCode)).StatusCode);

        Assert.Equal(count, (await Rows("space.member_joined")).Count);
    }

    [Fact]
    public async Task Registering_with_a_space_invite_notifies_the_admins()
    {
        var owner = await NewUser();
        var spaceId = await CreateSpace(owner);
        var (_, code) = await CreateSpaceInvite(owner, spaceId);
        var email = NewEmail();

        Assert.Equal(HttpStatusCode.Created, (await Register(NewClient(), email, code)).StatusCode);

        var row = Assert.Single(await Rows("space.member_joined", owner.Id));
        Assert.Equal(spaceId, row.SpaceId);
        Assert.Equal("Test User", JsonDocument.Parse(row.PayloadJson).RootElement.GetProperty("memberName").GetString());
    }

    [Fact]
    public async Task A_failed_join_creates_no_notification()
    {
        var owner = await NewUser();
        var joiner = await NewUser();
        var spaceId = await CreateSpace(owner);

        Assert.Equal(HttpStatusCode.NotFound, (await JoinWith(joiner, "no-such-code")).StatusCode);

        Assert.Empty(await Rows("space.member_joined"));
        Assert.Equal(0, await WithDb(db => db.Notifications.CountAsync(row => row.SpaceId == spaceId)));
    }
}
