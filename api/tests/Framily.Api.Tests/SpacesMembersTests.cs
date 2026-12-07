using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Tests;

public sealed class SpacesMembersTests : SpacesTestBase
{
    [Fact]
    public async Task Members_are_listed_owner_first_then_admins_then_by_join_date()
    {
        var owner = await NewUser();
        var member = await NewUser();
        var admin = await NewUser();
        var laterMember = await NewUser();
        var spaceId = await CreateSpace(owner);
        await JoinSpace(owner, spaceId, member);
        await JoinSpace(owner, spaceId, admin, "Admin");
        await JoinSpace(owner, spaceId, laterMember);

        var members = await Body(await member.Client.GetAsync($"/api/spaces/{spaceId}/members"));

        Assert.Equal(
            [owner.Id, admin.Id, member.Id, laterMember.Id],
            members.EnumerateArray().Select(m => m.GetProperty("userId").GetGuid()).ToArray());
        Assert.Equal(["Owner", "Admin", "Member", "Member"], members.EnumerateArray().Select(m => m.GetProperty("role").GetString()!).ToArray());
        Assert.True(members[0].TryGetProperty("joinedAt", out _));
        Assert.True(members[0].TryGetProperty("hasAvatar", out _));
    }

    [Fact]
    public async Task Role_changes_are_restricted_to_the_owner_and_cannot_target_self_or_set_owner()
    {
        var owner = await NewUser();
        var member = await NewUser();
        var outsider = await NewUser();
        var spaceId = await CreateSpace(owner);
        await JoinSpace(owner, spaceId, member);
        var url = $"/api/spaces/{spaceId}/members/{member.Id}/role";

        Assert.Equal(HttpStatusCode.BadRequest, (await owner.Client.PutAsJsonAsync(url, new { role = "Owner" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.Client.PutAsJsonAsync(url, new { role = "Banana" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.Client.PutAsJsonAsync($"/api/spaces/{spaceId}/members/{owner.Id}/role", new { role = "Admin" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.Client.PutAsJsonAsync($"/api/spaces/{spaceId}/members/{outsider.Id}/role", new { role = "Admin" })).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.PutAsJsonAsync(url, new { role = "Admin" })).StatusCode);
        Assert.Equal("Admin", await RoleOf(owner, spaceId, member.Id));
        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.PutAsJsonAsync(url, new { role = "Member" })).StatusCode);
        Assert.Equal("Member", await RoleOf(owner, spaceId, member.Id));
        Assert.True(await AuditContains("space.role_changed", spaceId));
    }

    [Fact]
    public async Task Owner_cannot_remove_themselves_and_removal_is_audited()
    {
        var owner = await NewUser();
        var member = await NewUser();
        var spaceId = await CreateSpace(owner);
        await JoinSpace(owner, spaceId, member);

        Assert.Equal(HttpStatusCode.BadRequest, (await owner.Client.DeleteAsync($"/api/spaces/{spaceId}/members/{owner.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.Client.DeleteAsync($"/api/spaces/{spaceId}/members/{Guid.NewGuid()}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.DeleteAsync($"/api/spaces/{spaceId}/members/{member.Id}")).StatusCode);
        Assert.True(await AuditContains("space.member_removed", spaceId));
    }

    [Fact]
    public async Task Admins_cannot_remove_the_owner_or_other_admins()
    {
        var owner = await NewUser();
        var admin = await NewUser();
        var otherAdmin = await NewUser();
        var spaceId = await CreateSpace(owner);
        await JoinSpace(owner, spaceId, admin, "Admin");
        await JoinSpace(owner, spaceId, otherAdmin, "Admin");

        Assert.Equal(HttpStatusCode.Forbidden, (await admin.Client.DeleteAsync($"/api/spaces/{spaceId}/members/{owner.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.Client.DeleteAsync($"/api/spaces/{spaceId}/members/{otherAdmin.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.Client.GetAsync($"/api/spaces/{spaceId}")).StatusCode);
    }

    [Fact]
    public async Task A_member_can_leave_and_then_has_no_access()
    {
        var owner = await NewUser();
        var member = await NewUser();
        var spaceId = await CreateSpace(owner);
        await JoinSpace(owner, spaceId, member);

        Assert.Equal(HttpStatusCode.NoContent, (await member.Client.PostAsync($"/api/spaces/{spaceId}/leave", null)).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await member.Client.GetAsync($"/api/spaces/{spaceId}")).StatusCode);
        Assert.True(await AuditContains("space.member_left", spaceId));
    }

    [Fact]
    public async Task An_owner_with_other_members_must_transfer_before_leaving()
    {
        var owner = await NewUser();
        var member = await NewUser();
        var spaceId = await CreateSpace(owner);
        await JoinSpace(owner, spaceId, member);

        var leave = await owner.Client.PostAsync($"/api/spaces/{spaceId}/leave", null);

        Assert.Equal(HttpStatusCode.Conflict, leave.StatusCode);
        Assert.Equal("last_owner", await ErrorCode(leave));
        Assert.Equal("Owner", await RoleOf(owner, spaceId, owner.Id));
    }

    [Fact]
    public async Task The_sole_owner_leaving_deletes_the_space()
    {
        var owner = await NewUser();
        var spaceId = await CreateSpace(owner);

        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.PostAsync($"/api/spaces/{spaceId}/leave", null)).StatusCode);

        Assert.Equal(0, (await Body(await owner.Client.GetAsync("/api/spaces"))).GetArrayLength());
        Assert.False(await WithDb(db => db.Spaces.AnyAsync(space => space.Id == spaceId)));
        Assert.Equal(0, await WithDb(db => db.SpaceModuleSettings.CountAsync(setting => setting.SpaceId == spaceId)));
    }

    [Fact]
    public async Task Ownership_transfer_makes_the_old_owner_admin_and_then_allows_leaving()
    {
        var owner = await NewUser();
        var member = await NewUser();
        var outsider = await NewUser();
        var spaceId = await CreateSpace(owner);
        await JoinSpace(owner, spaceId, member);
        var url = $"/api/spaces/{spaceId}/transfer-ownership";

        Assert.Equal(HttpStatusCode.NotFound, (await owner.Client.PostAsJsonAsync(url, new { userId = outsider.Id })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.Client.PostAsJsonAsync(url, new { userId = owner.Id })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.PostAsJsonAsync(url, new { userId = member.Id })).StatusCode);

        Assert.Equal("Owner", await RoleOf(member, spaceId, member.Id));
        Assert.Equal("Admin", await RoleOf(member, spaceId, owner.Id));
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.Client.PostAsJsonAsync(url, new { userId = member.Id })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.PostAsync($"/api/spaces/{spaceId}/leave", null)).StatusCode);
        Assert.True(await AuditContains("space.ownership_transferred", spaceId));
    }

    [Fact]
    public async Task A_couple_space_holds_two_members_and_a_personal_space_only_one()
    {
        var owner = await NewUser();
        var partner = await NewUser();
        var third = await NewUser();
        var couple = await CreateSpace(owner, "Couple");
        var personal = await CreateSpace(owner, "Personal");
        await JoinSpace(owner, couple, partner);

        var (_, coupleCode) = await CreateSpaceInvite(owner, couple);
        var full = await JoinWith(third, coupleCode);
        var (_, personalCode) = await CreateSpaceInvite(owner, personal);
        var personalFull = await JoinWith(third, personalCode);

        Assert.Equal(HttpStatusCode.Conflict, full.StatusCode);
        Assert.Equal("couple_full", await ErrorCode(full));
        Assert.Equal(HttpStatusCode.Conflict, personalFull.StatusCode);
        Assert.Equal("space_full", await ErrorCode(personalFull));
        Assert.Equal(2, (await Body(await owner.Client.GetAsync($"/api/spaces/{couple}"))).GetProperty("memberCount").GetInt32());
        Assert.Equal(0, (await Body(await third.Client.GetAsync("/api/spaces"))).GetArrayLength());
        var invites = await Body(await owner.Client.GetAsync($"/api/spaces/{couple}/invites"));
        Assert.Equal(1, invites.EnumerateArray().Count(i => i.GetProperty("usedCount").GetInt32() == 0));
    }

    [Fact]
    public async Task Deleting_an_account_hands_over_or_removes_owned_spaces()
    {
        var owner = await NewUser();
        var member = await NewUser();
        var shared = await CreateSpace(owner);
        var alone = await CreateSpace(owner, "Personal");
        await JoinSpace(owner, shared, member);

        var response = await owner.Client.SendAsync(new HttpRequestMessage(HttpMethod.Delete, "/api/accounts/me")
        {
            Content = JsonContent.Create(new { password = StrongPassword }),
        });

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal("Owner", await RoleOf(member, shared, member.Id));
        Assert.False(await WithDb(db => db.Spaces.AnyAsync(space => space.Id == alone)));
    }
}
