using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Tests;

public sealed class SpaceInvitePreviewTests : SpacesTestBase
{
    private static string PreviewUrl(string code) => $"/api/spaces/invites/{code}";

    private async Task<(TestUser Owner, Guid SpaceId, Guid InviteId, string Code, TestUser Registrant, JsonElement Registered)> RegisterThroughSingleUseInvite()
    {
        var owner = await NewUser();
        var spaceId = await CreateSpace(owner);
        var (inviteId, code) = await CreateSpaceInvite(owner, spaceId);
        var client = NewClient();
        var email = NewEmail();
        var response = await Register(client, email, code);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var registered = await Body(response);
        Assert.Equal(HttpStatusCode.NoContent, (await Login(client, email)).StatusCode);
        var profile = await client.GetFromJsonAsync<JsonElement>("/api/accounts/me");
        return (owner, spaceId, inviteId, code, new TestUser(client, email, profile.GetProperty("id").GetGuid()), registered);
    }

    [Fact]
    public async Task Registering_with_a_space_invite_returns_the_id_and_the_joined_space()
    {
        var world = await RegisterThroughSingleUseInvite();

        Assert.Equal(world.SpaceId, world.Registered.GetProperty("spaceId").GetGuid());
        Assert.Equal(world.Registrant.Id, world.Registered.GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task Registering_with_a_platform_or_bootstrap_invite_returns_a_null_space()
    {
        var bootstrap = await Register(NewClient(), NewEmail(), BootstrapCode);
        var bootstrapBody = await Body(bootstrap);
        Assert.Equal(JsonValueKind.Null, bootstrapBody.GetProperty("spaceId").ValueKind);
        Assert.NotEqual(Guid.Empty, bootstrapBody.GetProperty("id").GetGuid());

        var creator = await NewUser();
        var code = await CreateInvite(creator.Client);
        var platform = await Body(await Register(NewClient(), NewEmail(), code));
        Assert.Equal(JsonValueKind.Null, platform.GetProperty("spaceId").ValueKind);
    }

    [Fact]
    public async Task A_consumed_single_use_invite_is_invalid_for_anonymous_callers_and_signed_in_non_members()
    {
        var world = await RegisterThroughSingleUseInvite();
        var stranger = await NewUser();

        var anonymous = await NewClient().GetAsync(PreviewUrl(world.Code));
        Assert.Equal(HttpStatusCode.NotFound, anonymous.StatusCode);
        Assert.Equal("invite_invalid", await ErrorCode(anonymous));
        var nonMember = await stranger.Client.GetAsync(PreviewUrl(world.Code));
        Assert.Equal(HttpStatusCode.NotFound, nonMember.StatusCode);
        Assert.Equal("invite_invalid", await ErrorCode(nonMember));
    }

    [Fact]
    public async Task A_member_still_sees_the_preview_of_a_used_up_invite_flagged_as_already_member_without_consuming_anything()
    {
        var world = await RegisterThroughSingleUseInvite();

        var response = await world.Registrant.Client.GetAsync(PreviewUrl(world.Code));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await Body(response);
        Assert.True(body.GetProperty("alreadyMember").GetBoolean());
        Assert.Equal("Test space", body.GetProperty("spaceName").GetString());
        Assert.Equal(2, body.GetProperty("memberCount").GetInt32());
        var invites = await Body(await world.Owner.Client.GetAsync($"/api/spaces/{world.SpaceId}/invites"));
        Assert.Equal(1, invites[0].GetProperty("usedCount").GetInt32());
    }

    [Fact]
    public async Task A_member_sees_the_preview_of_an_expired_invite()
    {
        var owner = await NewUser();
        var member = await NewUser();
        var spaceId = await CreateSpace(owner);
        var (inviteId, code) = await CreateSpaceInvite(owner, spaceId, maxUses: 5);
        Assert.Equal(HttpStatusCode.OK, (await JoinWith(member, code)).StatusCode);
        await WithDb(db => db.SpaceInvites
            .Where(invite => invite.Id == inviteId)
            .ExecuteUpdateAsync(set => set.SetProperty(invite => invite.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1))));

        Assert.Equal(HttpStatusCode.NotFound, (await NewClient().GetAsync(PreviewUrl(code))).StatusCode);
        var response = await member.Client.GetAsync(PreviewUrl(code));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True((await Body(response)).GetProperty("alreadyMember").GetBoolean());
    }

    [Fact]
    public async Task Usable_invites_report_already_member_only_to_members()
    {
        var owner = await NewUser();
        var member = await NewUser();
        var stranger = await NewUser();
        var spaceId = await CreateSpace(owner);
        var (_, code) = await CreateSpaceInvite(owner, spaceId, maxUses: 5);
        Assert.Equal(HttpStatusCode.OK, (await JoinWith(member, code)).StatusCode);

        Assert.True((await Body(await member.Client.GetAsync(PreviewUrl(code)))).GetProperty("alreadyMember").GetBoolean());
        Assert.True((await Body(await owner.Client.GetAsync(PreviewUrl(code)))).GetProperty("alreadyMember").GetBoolean());
        Assert.False((await Body(await stranger.Client.GetAsync(PreviewUrl(code)))).GetProperty("alreadyMember").GetBoolean());
        Assert.False((await Body(await NewClient().GetAsync(PreviewUrl(code)))).GetProperty("alreadyMember").GetBoolean());
    }

    [Fact]
    public async Task A_revoked_invite_stays_invalid_even_for_members()
    {
        var world = await RegisterThroughSingleUseInvite();
        Assert.Equal(HttpStatusCode.NoContent, (await world.Owner.Client.DeleteAsync($"/api/spaces/{world.SpaceId}/invites/{world.InviteId}")).StatusCode);

        var member = await world.Registrant.Client.GetAsync(PreviewUrl(world.Code));
        Assert.Equal(HttpStatusCode.NotFound, member.StatusCode);
        Assert.Equal("invite_invalid", await ErrorCode(member));
        Assert.Equal(HttpStatusCode.NotFound, (await world.Owner.Client.GetAsync(PreviewUrl(world.Code))).StatusCode);
    }

    [Fact]
    public async Task An_unknown_code_is_invalid_for_members_too()
    {
        var user = await NewUser();

        Assert.Equal(HttpStatusCode.NotFound, (await user.Client.GetAsync(PreviewUrl("no-such-code"))).StatusCode);
    }
}
