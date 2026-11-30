using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Framily.Api.Modules.Spaces;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Tests;

public sealed class SpacesInvitesTests : SpacesTestBase
{
    protected override Dictionary<string, string?> Settings => new() { ["Accounts:WebBaseUrl"] = "https://framily.test" };

    [Fact]
    public async Task Creating_an_invite_returns_the_code_once_a_link_and_stores_only_a_hash()
    {
        var owner = await NewUser();
        var spaceId = await CreateSpace(owner);

        var response = await owner.Client.PostAsJsonAsync($"/api/spaces/{spaceId}/invites", new { maxUses = 5, expiresInDays = 3 });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await Body(response);
        var code = body.GetProperty("code").GetString()!;
        Assert.Equal($"https://framily.test/join/{code}", body.GetProperty("link").GetString());
        Assert.Equal(5, body.GetProperty("maxUses").GetInt32());
        var expires = body.GetProperty("expiresAt").GetDateTimeOffset();
        Assert.InRange((expires - DateTimeOffset.UtcNow).TotalDays, 2.9, 3.1);

        var stored = await WithDb(db => db.SpaceInvites.Select(invite => invite.CodeHash).ToListAsync());
        Assert.DoesNotContain(code, stored);
        Assert.Contains(SpaceInviteService.Hash(code), stored);
        var list = await Body(await owner.Client.GetAsync($"/api/spaces/{spaceId}/invites"));
        Assert.False(list[0].TryGetProperty("code", out _));
        Assert.Equal("Test User", list[0].GetProperty("createdByDisplayName").GetString());
        Assert.True(await AuditContains("space.invite_created", spaceId));
    }

    [Fact]
    public async Task Invite_defaults_and_limits_are_enforced()
    {
        var owner = await NewUser();
        var spaceId = await CreateSpace(owner);

        var defaults = await Body(await owner.Client.PostAsync($"/api/spaces/{spaceId}/invites", null));
        Assert.Equal(1, defaults.GetProperty("maxUses").GetInt32());
        Assert.InRange((defaults.GetProperty("expiresAt").GetDateTimeOffset() - DateTimeOffset.UtcNow).TotalDays, 6.9, 7.1);

        foreach (var bad in new object[] { new { maxUses = 0 }, new { maxUses = 51 }, new { expiresInDays = 0 }, new { expiresInDays = 31 } })
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await owner.Client.PostAsJsonAsync($"/api/spaces/{spaceId}/invites", bad)).StatusCode);
        }
    }

    [Fact]
    public async Task Preview_is_anonymous_and_every_invalid_state_looks_the_same()
    {
        var owner = await NewUser();
        var joiner = await NewUser();
        var spaceId = await CreateSpace(owner, "Family", "The Smiths");
        var (_, validCode) = await CreateSpaceInvite(owner, spaceId);
        var (revokedId, revokedCode) = await CreateSpaceInvite(owner, spaceId);
        var (_, usedCode) = await CreateSpaceInvite(owner, spaceId);
        var (expiredId, expiredCode) = await CreateSpaceInvite(owner, spaceId);
        await owner.Client.DeleteAsync($"/api/spaces/{spaceId}/invites/{revokedId}");
        await JoinWith(joiner, usedCode);
        await WithDb(db => db.SpaceInvites.Where(invite => invite.Id == expiredId)
            .ExecuteUpdateAsync(set => set.SetProperty(invite => invite.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1))));

        var preview = await NewClient().GetAsync($"/api/spaces/invites/{validCode}");

        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        var body = await Body(preview);
        Assert.Equal("The Smiths", body.GetProperty("spaceName").GetString());
        Assert.Equal("Family", body.GetProperty("type").GetString());
        Assert.Equal(2, body.GetProperty("memberCount").GetInt32());
        Assert.Equal("Test User", body.GetProperty("inviterDisplayName").GetString());
        var anonymous = NewClient();
        var bodies = new List<string>();
        foreach (var code in new[] { revokedCode, usedCode, expiredCode, "does-not-exist" })
        {
            var response = await anonymous.GetAsync($"/api/spaces/invites/{code}");
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            var problem = await Body(response);
            Assert.Equal("invite_invalid", problem.GetProperty("code").GetString());
            bodies.Add(problem.GetProperty("detail").GetString()!);
        }

        Assert.Single(bodies.Distinct());
    }

    [Fact]
    public async Task Joining_adds_a_member_and_consumes_one_use()
    {
        var owner = await NewUser();
        var joiner = await NewUser();
        var spaceId = await CreateSpace(owner);
        var (_, code) = await CreateSpaceInvite(owner, spaceId, maxUses: 3);

        var response = await JoinWith(joiner, code);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var summary = await Body(response);
        Assert.Equal(spaceId, summary.GetProperty("id").GetGuid());
        Assert.Equal("Member", summary.GetProperty("myRole").GetString());
        Assert.Equal(2, summary.GetProperty("memberCount").GetInt32());
        Assert.Equal(1, await WithDb(db => db.SpaceInvites.Select(invite => invite.UsedCount).SingleAsync()));
        Assert.True(await AuditContains("space.member_joined", spaceId));
    }

    [Fact]
    public async Task Joining_when_already_a_member_succeeds_without_consuming()
    {
        var owner = await NewUser();
        var joiner = await NewUser();
        var spaceId = await CreateSpace(owner);
        var (_, code) = await CreateSpaceInvite(owner, spaceId, maxUses: 1);
        await JoinWith(joiner, code);

        var again = await JoinWith(joiner, code);
        var ownerJoins = await JoinWith(owner, code);

        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(HttpStatusCode.OK, ownerJoins.StatusCode);
        Assert.Equal("Owner", (await Body(ownerJoins)).GetProperty("myRole").GetString());
        Assert.Equal(1, await WithDb(db => db.SpaceInvites.Select(invite => invite.UsedCount).SingleAsync()));
    }

    [Fact]
    public async Task Used_up_revoked_expired_and_unknown_codes_cannot_be_joined()
    {
        var owner = await NewUser();
        var first = await NewUser();
        var second = await NewUser();
        var spaceId = await CreateSpace(owner);
        var (_, usedUp) = await CreateSpaceInvite(owner, spaceId, maxUses: 1);
        var (revokedId, revoked) = await CreateSpaceInvite(owner, spaceId);
        var (expiredId, expired) = await CreateSpaceInvite(owner, spaceId);
        await JoinWith(first, usedUp);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.DeleteAsync($"/api/spaces/{spaceId}/invites/{revokedId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.DeleteAsync($"/api/spaces/{spaceId}/invites/{revokedId}")).StatusCode);
        await WithDb(db => db.SpaceInvites.Where(invite => invite.Id == expiredId)
            .ExecuteUpdateAsync(set => set.SetProperty(invite => invite.ExpiresAt, DateTimeOffset.UtcNow.AddSeconds(-5))));

        foreach (var code in new[] { usedUp, revoked, expired, "nope" })
        {
            var response = await JoinWith(second, code);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal("invite_invalid", await ErrorCode(response));
        }

        Assert.Equal(0, (await Body(await second.Client.GetAsync("/api/spaces"))).GetArrayLength());
        var list = await Body(await owner.Client.GetAsync($"/api/spaces/{spaceId}/invites"));
        Assert.Equal(1, list.EnumerateArray().Count(invite => invite.GetProperty("revoked").GetBoolean()));
        Assert.True(await AuditContains("space.invite_revoked", spaceId));
        Assert.Equal(HttpStatusCode.NotFound, (await owner.Client.DeleteAsync($"/api/spaces/{spaceId}/invites/{Guid.NewGuid()}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await NewClient().PostAsync($"/api/spaces/invites/{usedUp}/join", null)).StatusCode);
    }

    [Fact]
    public async Task Parallel_joins_never_exceed_max_uses()
    {
        var owner = await NewUser();
        var spaceId = await CreateSpace(owner);
        var (_, code) = await CreateSpaceInvite(owner, spaceId, maxUses: 3);
        var joiners = new List<TestUser>();
        for (var i = 0; i < 10; i++)
        {
            joiners.Add(await NewUser());
        }

        var responses = await Task.WhenAll(joiners.Select(user => Task.Run(() => JoinWith(user, code))));

        Assert.Equal(3, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.Equal(7, responses.Count(r => r.StatusCode == HttpStatusCode.NotFound));
        Assert.Equal(3, await WithDb(db => db.SpaceInvites.Select(invite => invite.UsedCount).SingleAsync()));
        Assert.Equal(4, await WithDb(db => db.SpaceMembers.CountAsync(member => member.SpaceId == spaceId)));
    }

    [Fact]
    public async Task Parallel_joins_into_a_couple_space_never_exceed_two_members()
    {
        var owner = await NewUser();
        var spaceId = await CreateSpace(owner, "Couple");
        var (_, code) = await CreateSpaceInvite(owner, spaceId, maxUses: 10);
        var joiners = new List<TestUser>();
        for (var i = 0; i < 6; i++)
        {
            joiners.Add(await NewUser());
        }

        var responses = await Task.WhenAll(joiners.Select(user => Task.Run(() => JoinWith(user, code))));

        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.Equal(5, responses.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        Assert.Equal(2, await WithDb(db => db.SpaceMembers.CountAsync(member => member.SpaceId == spaceId)));
        Assert.Equal(1, await WithDb(db => db.SpaceInvites.Select(invite => invite.UsedCount).SingleAsync()));
    }

    [Fact]
    public async Task Registering_with_a_space_invite_joins_the_new_user_and_consumes_it_once()
    {
        var owner = await NewUser();
        var spaceId = await CreateSpace(owner);
        var (_, code) = await CreateSpaceInvite(owner, spaceId, maxUses: 1);
        var email = NewEmail();
        var client = NewClient();

        Assert.Equal(HttpStatusCode.Created, (await Register(client, email, code)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Login(client, email)).StatusCode);

        var list = await Body(await client.GetAsync("/api/spaces"));
        Assert.Equal(1, list.GetArrayLength());
        Assert.Equal(spaceId, list[0].GetProperty("id").GetGuid());
        Assert.Equal("Member", list[0].GetProperty("myRole").GetString());
        Assert.Equal(1, await WithDb(db => db.SpaceInvites.Select(invite => invite.UsedCount).SingleAsync()));
        var second = await Register(NewClient(), NewEmail(), code);
        Assert.Equal(HttpStatusCode.BadRequest, second.StatusCode);
        Assert.Contains("inviteCode", await second.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Registering_with_an_invite_to_a_full_space_creates_no_account()
    {
        var owner = await NewUser();
        var spaceId = await CreateSpace(owner, "Personal");
        var (_, code) = await CreateSpaceInvite(owner, spaceId);
        var email = NewEmail();
        var client = NewClient();

        var response = await Register(client, email, code);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Login(client, email)).StatusCode);
        Assert.Equal(0, await WithDb(db => db.SpaceInvites.Select(invite => invite.UsedCount).SingleAsync()));
    }

    [Fact]
    public async Task Platform_invites_still_register_without_joining_any_space()
    {
        var owner = await NewUser();
        await CreateSpace(owner);
        var platformCode = await CreateInvite(owner.Client);
        var client = NewClient();
        var email = NewEmail();

        Assert.Equal(HttpStatusCode.Created, (await Register(client, email, platformCode)).StatusCode);
        await Login(client, email);

        Assert.Equal(0, (await Body(await client.GetAsync("/api/spaces"))).GetArrayLength());
    }
}
