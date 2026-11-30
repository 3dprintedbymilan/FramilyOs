using System.Net;
using System.Net.Http.Json;

namespace Framily.Api.Tests;

public sealed class SpacesRolesTests : SpacesTestBase
{
    private sealed record Scenario(
        Guid SpaceId, Guid InviteId, TestUser Owner, TestUser Admin, TestUser OtherAdmin, TestUser Member, TestUser OtherMember, TestUser Outsider)
    {
        public TestUser For(string role) => role switch
        {
            "Owner" => Owner,
            "Admin" => Admin,
            "Member" => Member,
            _ => Outsider,
        };
    }

    private static readonly string[] Roles = ["Owner", "Admin", "Member", "NonMember"];

    private sealed record Cell(string Name, Func<Scenario, TestUser, Task<HttpResponseMessage>> Run, int Owner, int Admin, int Member, int NonMember);

    private static string Url(Scenario s, string path = "") => $"/api/spaces/{s.SpaceId}{path}";

    private static readonly Cell[] Cells =
    [
        new("view space", (s, u) => u.Client.GetAsync(Url(s)), 200, 200, 200, 404),
        new("view members", (s, u) => u.Client.GetAsync(Url(s, "/members")), 200, 200, 200, 404),
        new("view modules", (s, u) => u.Client.GetAsync(Url(s, "/modules")), 200, 200, 200, 404),
        new("edit details", (s, u) => u.Client.PutAsJsonAsync(Url(s), new { name = "Renamed", description = "x" }), 200, 200, 403, 404),
        new("toggle module", (s, u) => u.Client.PutAsJsonAsync(Url(s, "/modules/polls"), new { enabled = true }), 204, 204, 403, 404),
        new("create invite", (s, u) => u.Client.PostAsJsonAsync(Url(s, "/invites"), new { maxUses = 2 }), 201, 201, 403, 404),
        new("list invites", (s, u) => u.Client.GetAsync(Url(s, "/invites")), 200, 200, 403, 404),
        new("revoke invite", (s, u) => u.Client.DeleteAsync(Url(s, $"/invites/{s.InviteId}")), 204, 204, 403, 404),
        new("remove member", (s, u) => u.Client.DeleteAsync(Url(s, $"/members/{s.OtherMember.Id}")), 204, 204, 403, 404),
        new("remove admin", (s, u) => u.Client.DeleteAsync(Url(s, $"/members/{s.OtherAdmin.Id}")), 204, 403, 403, 404),
        new("change role", (s, u) => u.Client.PutAsJsonAsync(Url(s, $"/members/{s.OtherMember.Id}/role"), new { role = "Admin" }), 204, 403, 403, 404),
        new("transfer ownership", (s, u) => u.Client.PostAsJsonAsync(Url(s, "/transfer-ownership"), new { userId = s.OtherMember.Id }), 204, 403, 403, 404),
        new("leave", (s, u) => u.Client.PostAsync(Url(s, "/leave"), null), 409, 204, 204, 404),
    ];

    private async Task<Scenario> BuildScenario(TestUser owner, TestUser admin, TestUser otherAdmin, TestUser member, TestUser otherMember, TestUser outsider)
    {
        var spaceId = await CreateSpace(owner);
        await JoinSpace(owner, spaceId, admin, "Admin");
        await JoinSpace(owner, spaceId, otherAdmin, "Admin");
        await JoinSpace(owner, spaceId, member);
        await JoinSpace(owner, spaceId, otherMember);
        var (inviteId, _) = await CreateSpaceInvite(owner, spaceId);
        return new Scenario(spaceId, inviteId, owner, admin, otherAdmin, member, otherMember, outsider);
    }

    [Fact]
    public async Task Role_matrix_holds_for_every_action_and_role()
    {
        var owner = await NewUser();
        var admin = await NewUser();
        var otherAdmin = await NewUser();
        var member = await NewUser();
        var otherMember = await NewUser();
        var outsider = await NewUser();
        var failures = new List<string>();

        foreach (var cell in Cells)
        {
            foreach (var role in Roles)
            {
                var scenario = await BuildScenario(owner, admin, otherAdmin, member, otherMember, outsider);
                var expected = role switch { "Owner" => cell.Owner, "Admin" => cell.Admin, "Member" => cell.Member, _ => cell.NonMember };

                var response = await cell.Run(scenario, scenario.For(role));

                if ((int)response.StatusCode != expected)
                {
                    failures.Add($"{cell.Name} as {role}: expected {expected}, got {(int)response.StatusCode}");
                }
                else if (expected == 403 && await ErrorCode(response) != "forbidden")
                {
                    failures.Add($"{cell.Name} as {role}: 403 without code forbidden");
                }
                else if (expected == 404 && role == "NonMember" && await ErrorCode(response) != "not_found")
                {
                    failures.Add($"{cell.Name} as {role}: 404 without code not_found");
                }
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public async Task Non_members_get_404_on_every_space_scoped_url_and_anonymous_callers_get_401()
    {
        var owner = await NewUser();
        var target = await NewUser();
        var outsider = await NewUser();
        var spaceId = await CreateSpace(owner);
        await JoinSpace(owner, spaceId, target);
        var (inviteId, _) = await CreateSpaceInvite(owner, spaceId);
        var s = $"/api/spaces/{spaceId}";
        var requests = new List<Func<HttpClient, Task<HttpResponseMessage>>>
        {
            c => c.GetAsync(s),
            c => c.PutAsJsonAsync(s, new { name = "x" }),
            c => c.GetAsync($"{s}/modules"),
            c => c.PutAsJsonAsync($"{s}/modules/feed", new { enabled = false }),
            c => c.PutAsJsonAsync($"{s}/modules/not-a-module", new { enabled = false }),
            c => c.GetAsync($"{s}/members"),
            c => c.PutAsJsonAsync($"{s}/members/{target.Id}/role", new { role = "Admin" }),
            c => c.DeleteAsync($"{s}/members/{target.Id}"),
            c => c.PostAsync($"{s}/leave", null),
            c => c.PostAsJsonAsync($"{s}/transfer-ownership", new { userId = target.Id }),
            c => c.PostAsJsonAsync($"{s}/invites", new { maxUses = 1 }),
            c => c.GetAsync($"{s}/invites"),
            c => c.DeleteAsync($"{s}/invites/{inviteId}"),
        };

        foreach (var send in requests)
        {
            var response = await send(outsider.Client);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal("not_found", await ErrorCode(response));

            Assert.Equal(HttpStatusCode.Unauthorized, (await send(NewClient())).StatusCode);
        }

        Assert.Equal(HttpStatusCode.NotFound, (await outsider.Client.GetAsync($"/api/spaces/{Guid.NewGuid()}")).StatusCode);
        var list = await Body(await outsider.Client.GetAsync("/api/spaces"));
        Assert.Equal(0, list.GetArrayLength());
    }

    [Fact]
    public async Task A_removed_member_loses_access_immediately()
    {
        var owner = await NewUser();
        var member = await NewUser();
        var spaceId = await CreateSpace(owner);
        await JoinSpace(owner, spaceId, member);
        Assert.Equal(HttpStatusCode.OK, (await member.Client.GetAsync($"/api/spaces/{spaceId}")).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.DeleteAsync($"/api/spaces/{spaceId}/members/{member.Id}")).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await member.Client.GetAsync($"/api/spaces/{spaceId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await member.Client.GetAsync($"/api/spaces/{spaceId}/members")).StatusCode);
        Assert.Equal(0, (await Body(await member.Client.GetAsync("/api/spaces"))).GetArrayLength());
    }

    [Fact]
    public async Task A_demoted_admin_loses_admin_rights_immediately()
    {
        var owner = await NewUser();
        var admin = await NewUser();
        var spaceId = await CreateSpace(owner);
        await JoinSpace(owner, spaceId, admin, "Admin");
        Assert.Equal(HttpStatusCode.OK, (await admin.Client.GetAsync($"/api/spaces/{spaceId}/invites")).StatusCode);

        await owner.Client.PutAsJsonAsync($"/api/spaces/{spaceId}/members/{admin.Id}/role", new { role = "Member" });

        Assert.Equal(HttpStatusCode.Forbidden, (await admin.Client.GetAsync($"/api/spaces/{spaceId}/invites")).StatusCode);
    }
}
