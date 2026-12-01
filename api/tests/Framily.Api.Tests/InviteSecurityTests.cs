using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Tests;

public sealed class InviteSecurityTests : SecurityTestBase
{
    private static string[] WrongCodes(string realCode) =>
    [
        "definitely-not-a-code",
        realCode.ToUpperInvariant() == realCode ? realCode.ToLowerInvariant() : realCode.ToUpperInvariant(),
        realCode[..^1],
        realCode + "x",
        "' OR '1'='1",
        "<script>alert(1)</script>",
        new string('a', 10_000),
        "%00",
        "..%2f..%2fadmin",
    ];

    private Task ExpirePlatformInvite(string code) =>
        WithDb(db => db.RegistrationInvites
            .Where(invite => invite.CodeHash == Modules.Accounts.InviteService.Hash(code))
            .ExecuteUpdateAsync(set => set.SetProperty(invite => invite.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1))));

    private Task ExpireSpaceInvite(Guid inviteId) =>
        WithDb(db => db.SpaceInvites
            .Where(invite => invite.Id == inviteId)
            .ExecuteUpdateAsync(set => set.SetProperty(invite => invite.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1))));

    private static async Task AssertInviteRejectedOnRegister(HttpClient client, string code, string context)
    {
        var response = await Register(client, NewEmail(), code);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{context}: expected 400 but got {(int)response.StatusCode}: {text}");
        using var document = JsonDocument.Parse(text);
        Assert.True(document.RootElement.GetProperty("errors").TryGetProperty("inviteCode", out _), $"{context}: {text}");
    }

    private static async Task AssertInviteInvalid(HttpResponseMessage response, string context) =>
        await AssertNotFoundProblem(response, context, "invite_invalid");

    [Fact]
    public async Task A_revoked_platform_invite_cannot_be_used_to_register()
    {
        var creator = await NewUser();
        var invite = await CreatedBody(creator, "/api/accounts/invites", new { maxUses = 5 });
        var code = invite.GetProperty("code").GetString()!;
        var client = NewClient();
        Assert.Equal(HttpStatusCode.Created, (await Register(client, NewEmail(), code)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await creator.Client.DeleteAsync($"/api/accounts/invites/{invite.GetProperty("id").GetGuid()}")).StatusCode);
        await AssertInviteRejectedOnRegister(NewClient(), code, "revoked platform invite");
    }

    [Fact]
    public async Task An_expired_platform_invite_cannot_be_used_to_register()
    {
        var creator = await NewUser();
        var code = await CreateInvite(creator.Client, 5);
        await ExpirePlatformInvite(code);
        await AssertInviteRejectedOnRegister(NewClient(), code, "expired platform invite");
    }

    [Fact]
    public async Task A_used_up_platform_invite_cannot_be_used_again_and_a_failed_registration_does_not_burn_it()
    {
        var creator = await NewUser();
        var code = await CreateInvite(creator.Client, 2);

        var weak = await Register(NewClient(), NewEmail(), code, password: "short");
        Assert.Equal(HttpStatusCode.BadRequest, weak.StatusCode);

        Assert.Equal(HttpStatusCode.Created, (await Register(NewClient(), NewEmail(), code)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await Register(NewClient(), NewEmail(), code)).StatusCode);
        await AssertInviteRejectedOnRegister(NewClient(), code, "third use of a two-use invite");

        var summary = (await creator.Client.GetFromJsonAsync<JsonElement>("/api/accounts/invites")).EnumerateArray().Single();
        Assert.Equal(2, summary.GetProperty("usedCount").GetInt32());
    }

    [Fact]
    public async Task Wrong_malformed_or_oversized_platform_invite_codes_are_rejected_with_400_and_never_crash()
    {
        var creator = await NewUser();
        var code = await CreateInvite(creator.Client, 5);
        foreach (var wrong in WrongCodes(code).Concat([" ", "", null!]))
        {
            await AssertInviteRejectedOnRegister(NewClient(), wrong, $"wrong code '{(wrong?.Length > 20 ? wrong[..20] : wrong)}'");
        }

        Assert.Equal(HttpStatusCode.Created, (await Register(NewClient(), NewEmail(), code)).StatusCode);
    }

    [Fact]
    public async Task Invites_of_a_deleted_account_stop_working()
    {
        var creator = await NewUser();
        var code = await CreateInvite(creator.Client, 5);
        var delete = await SendRaw(creator.Client, HttpMethod.Delete, "/api/accounts/me", $"{{\"password\":\"{StrongPassword}\"}}");
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        await AssertInviteRejectedOnRegister(NewClient(), code, "invite of a deleted account");
    }

    [Fact]
    public async Task A_revoked_space_invite_cannot_be_joined_previewed_or_used_to_register()
    {
        var owner = await NewUser();
        var spaceId = await CreateSpace(owner);
        var (inviteId, code) = await CreateSpaceInvite(owner, spaceId, 5);
        var newcomer = await NewUser();

        Assert.Equal(HttpStatusCode.OK, (await NewClient().GetAsync($"/api/spaces/invites/{code}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.DeleteAsync($"/api/spaces/{spaceId}/invites/{inviteId}")).StatusCode);

        await AssertInviteInvalid(await NewClient().GetAsync($"/api/spaces/invites/{code}"), "preview");
        await AssertInviteInvalid(await JoinWith(newcomer, code), "join");
        await AssertInviteRejectedOnRegister(NewClient(), code, "register with a revoked space invite");
        Assert.Equal(HttpStatusCode.NotFound, (await newcomer.Client.GetAsync($"/api/spaces/{spaceId}")).StatusCode);
    }

    [Fact]
    public async Task An_expired_space_invite_cannot_be_joined_previewed_or_used_to_register()
    {
        var owner = await NewUser();
        var spaceId = await CreateSpace(owner);
        var (inviteId, code) = await CreateSpaceInvite(owner, spaceId, 5);
        await ExpireSpaceInvite(inviteId);
        var newcomer = await NewUser();

        await AssertInviteInvalid(await NewClient().GetAsync($"/api/spaces/invites/{code}"), "preview");
        await AssertInviteInvalid(await JoinWith(newcomer, code), "join");
        await AssertInviteRejectedOnRegister(NewClient(), code, "register with an expired space invite");
    }

    [Fact]
    public async Task A_used_up_space_invite_stops_working_for_the_next_person()
    {
        var owner = await NewUser();
        var spaceId = await CreateSpace(owner);
        var (_, code) = await CreateSpaceInvite(owner, spaceId, 1);
        var first = await NewUser();
        var second = await NewUser();

        Assert.Equal(HttpStatusCode.OK, (await JoinWith(first, code)).StatusCode);
        await AssertInviteInvalid(await JoinWith(second, code), "second join");
        await AssertInviteInvalid(await NewClient().GetAsync($"/api/spaces/invites/{code}"), "preview");
        await AssertInviteRejectedOnRegister(NewClient(), code, "register with a used-up space invite");
        Assert.Equal(HttpStatusCode.NotFound, (await second.Client.GetAsync($"/api/spaces/{spaceId}")).StatusCode);
    }

    [Fact]
    public async Task Wrong_space_invite_codes_all_look_the_same_as_a_revoked_one()
    {
        var owner = await NewUser();
        var spaceId = await CreateSpace(owner);
        var (inviteId, code) = await CreateSpaceInvite(owner, spaceId, 5);
        await owner.Client.DeleteAsync($"/api/spaces/{spaceId}/invites/{inviteId}");
        var user = await NewUser();

        var revoked = await JoinWith(user, code);
        var revokedText = await revoked.Content.ReadAsStringAsync();
        foreach (var wrong in WrongCodes(code).Where(candidate => !candidate.Contains('%') && candidate.Length < 200))
        {
            var response = await user.Client.PostAsync($"/api/spaces/invites/{Uri.EscapeDataString(wrong)}/join", null);
            await AssertInviteInvalid(response, "join with " + wrong);
            Assert.Equal(StripTrace(revokedText), StripTrace(await response.Content.ReadAsStringAsync()));
            await AssertInviteInvalid(await NewClient().GetAsync($"/api/spaces/invites/{Uri.EscapeDataString(wrong)}"), "preview " + wrong);
        }

        var tooLong = await user.Client.PostAsync($"/api/spaces/invites/{new string('a', 10_000)}/join", null);
        Assert.True((int)tooLong.StatusCode < 500, $"an oversized invite code answered {(int)tooLong.StatusCode}");
    }

    [Fact]
    public async Task Joining_through_an_invite_only_ever_makes_you_a_plain_member_of_that_one_space()
    {
        var owner = await NewUser();
        var spaceA = await CreateSpace(owner, name: "A");
        var spaceB = await CreateSpace(owner, name: "B");
        var (_, code) = await CreateSpaceInvite(owner, spaceA);
        var user = await NewUser();
        Assert.Equal(HttpStatusCode.OK, (await JoinWith(user, code)).StatusCode);

        Assert.Equal("Member", await RoleOf(owner, spaceA, user.Id));
        Assert.Null(await RoleOf(owner, spaceB, user.Id));
        Assert.Equal(HttpStatusCode.NotFound, (await user.Client.GetAsync($"/api/spaces/{spaceB}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await user.Client.PostAsJsonAsync($"/api/spaces/{spaceA}/invites", new { })).StatusCode);
    }

    [Fact]
    public async Task Only_admins_of_the_space_can_list_create_or_revoke_its_invites_and_ids_do_not_work_across_spaces()
    {
        var spaceA = await BuildWorld("A");
        var spaceB = await BuildWorld("B");
        var (inviteA, codeA) = await CreateSpaceInvite(spaceA.Admin, spaceA.SpaceId, 5);

        Assert.Equal(HttpStatusCode.Forbidden, (await spaceA.Member.Client.GetAsync($"/api/spaces/{spaceA.SpaceId}/invites")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await spaceA.Member.Client.DeleteAsync($"/api/spaces/{spaceA.SpaceId}/invites/{inviteA}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await spaceB.Owner.Client.GetAsync($"/api/spaces/{spaceA.SpaceId}/invites")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await spaceB.Owner.Client.DeleteAsync($"/api/spaces/{spaceA.SpaceId}/invites/{inviteA}")).StatusCode);
        await AssertNotFoundProblem(await spaceB.Owner.Client.DeleteAsync($"/api/spaces/{spaceB.SpaceId}/invites/{inviteA}"), "revoke A's invite through space B");

        var newcomer = await NewUser();
        Assert.Equal(HttpStatusCode.OK, (await JoinWith(newcomer, codeA)).StatusCode);

        var listing = await spaceA.Admin.Client.GetStringAsync($"/api/spaces/{spaceA.SpaceId}/invites");
        Assert.DoesNotContain(codeA, listing);
    }

    [Fact]
    public async Task A_removed_member_cannot_come_back_through_an_invite_issued_before_the_removal_but_can_with_a_new_one()
    {
        var owner = await NewUser();
        var spaceId = await CreateSpace(owner);
        var (_, sharedCode) = await CreateSpaceInvite(owner, spaceId, 5);
        var removed = await NewUser();
        var bystander = await NewUser();
        Assert.Equal(HttpStatusCode.OK, (await JoinWith(removed, sharedCode)).StatusCode);
        await RemoveFromSpace(owner, spaceId, removed);

        await AssertInviteInvalid(await JoinWith(removed, sharedCode), "removed member reusing the shared link");
        await AssertNotFoundProblem(await removed.Client.GetAsync($"/api/spaces/{spaceId}/feed/posts"), "still outside");

        Assert.Equal(HttpStatusCode.OK, (await JoinWith(bystander, sharedCode)).StatusCode);

        var (_, freshCode) = await CreateSpaceInvite(owner, spaceId, 1);
        Assert.Equal(HttpStatusCode.OK, (await JoinWith(removed, freshCode)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await removed.Client.GetAsync($"/api/spaces/{spaceId}/feed/posts")).StatusCode);
    }

    [Fact]
    public async Task Someone_who_left_on_their_own_may_rejoin_with_a_still_valid_invite()
    {
        var owner = await NewUser();
        var spaceId = await CreateSpace(owner);
        var (_, code) = await CreateSpaceInvite(owner, spaceId, 5);
        var user = await NewUser();
        Assert.Equal(HttpStatusCode.OK, (await JoinWith(user, code)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await user.Client.PostAsync($"/api/spaces/{spaceId}/leave", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await JoinWith(user, code)).StatusCode);
    }

    [Fact]
    public async Task A_member_who_was_removed_from_one_space_is_unaffected_in_other_spaces_and_invites_of_those_spaces()
    {
        var owner = await NewUser();
        var spaceA = await CreateSpace(owner, name: "A");
        var spaceB = await CreateSpace(owner, name: "B");
        var user = await NewUser();
        await JoinSpace(owner, spaceA, user);
        var (_, codeB) = await CreateSpaceInvite(owner, spaceB, 5);
        await RemoveFromSpace(owner, spaceA, user);

        Assert.Equal(HttpStatusCode.OK, (await JoinWith(user, codeB)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await user.Client.GetAsync($"/api/spaces/{spaceB}")).StatusCode);
    }
}

public sealed class InviteRateLimitTests : SecurityTestBase
{
    protected override Dictionary<string, string?> Settings => new() { ["Accounts:AuthRequestsPerMinute"] = "5" };

    [Fact]
    public async Task Guessing_invite_codes_and_passwords_is_rate_limited()
    {
        var client = NewClient();
        var statuses = new List<HttpStatusCode>();
        for (var attempt = 0; attempt < 12; attempt++)
        {
            statuses.Add((await client.GetAsync($"/api/spaces/invites/guess-{attempt}")).StatusCode);
        }

        Assert.All(statuses.Take(5), status => Assert.Equal(HttpStatusCode.NotFound, status));
        Assert.Contains(HttpStatusCode.TooManyRequests, statuses);
        Assert.DoesNotContain(statuses, status => (int)status >= 500);
    }
}
