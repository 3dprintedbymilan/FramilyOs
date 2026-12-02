using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Framily.Api.Modules.Spaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Framily.Api.Tests;

public sealed class RouteSecurityTests : SecurityTestBase
{
    private const string AddingEndpoints =
        "Add one RouteRule per endpoint to RouteRegistry (see docs/security-testing.md). " +
        "Choose Anonymous only when the endpoint must work without a session and document why.";

    private List<(string Method, string Pattern, RouteEndpoint Endpoint)> Discover()
    {
        var source = Factory.Services.GetRequiredService<EndpointDataSource>();
        var found = new List<(string, string, RouteEndpoint)>();
        foreach (var endpoint in source.Endpoints.OfType<RouteEndpoint>())
        {
            var methods = endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? ["GET"];
            var pattern = RouteRegistry.Normalize(endpoint.RoutePattern.RawText ?? "");
            foreach (var method in methods)
            {
                found.Add((method.ToUpperInvariant(), pattern, endpoint));
            }
        }

        return found;
    }

    private static RouteRule? RuleFor(string method, string pattern) =>
        RouteRegistry.All.FirstOrDefault(rule => rule.Method == method && rule.Pattern == pattern);

    private static async Task<HttpResponseMessage> Call(HttpClient client, RouteRule rule, RouteIds ids)
    {
        using var request = rule.BuildRequest(ids);
        return await client.SendAsync(request);
    }

    private static string? CodeOf(string text)
    {
        if (!text.StartsWith('{'))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(text);
            return document.RootElement.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.String ? code.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static async Task Expect(List<string> failures, HttpClient client, RouteRule rule, RouteIds ids, HttpStatusCode status, string? code)
    {
        using var response = await Call(client, rule, ids);
        var text = await response.Content.ReadAsStringAsync();
        var actual = CodeOf(text);
        if (response.StatusCode != status || (code is not null && actual != code))
        {
            failures.Add($"{rule.Key} answered {(int)response.StatusCode} {actual} but must answer {(int)status} {code}: {Truncate(text)}");
        }
    }

    private static void AssertNoFailures(List<string> failures, string title) =>
        Assert.True(failures.Count == 0, title + Environment.NewLine + string.Join(Environment.NewLine, failures));

    private static IEnumerable<RouteRule> SpaceRules => RouteRegistry.All.Where(rule => rule.Access == Access.Space);

    [Fact]
    public void Every_endpoint_that_exists_has_a_security_rule_and_every_rule_points_at_a_real_endpoint()
    {
        var discovered = Discover();
        var unregistered = discovered
            .Where(item => RuleFor(item.Method, item.Pattern) is null)
            .Select(item => $"{item.Method} {item.Pattern}")
            .Distinct()
            .ToList();
        Assert.True(
            unregistered.Count == 0,
            "These endpoints have no security rule: " + string.Join(", ", unregistered) + ". " + AddingEndpoints);

        var keys = discovered.Select(item => $"{item.Method} {item.Pattern}").ToHashSet();
        var stale = RouteRegistry.All.Where(rule => !rule.Optional && !keys.Contains(rule.Key)).Select(rule => rule.Key).ToList();
        Assert.True(stale.Count == 0, "These rules no longer match a mapped endpoint, remove or fix them: " + string.Join(", ", stale));

        var duplicates = RouteRegistry.All.GroupBy(rule => rule.Key).Where(group => group.Count() > 1).Select(group => group.Key).ToList();
        Assert.True(duplicates.Count == 0, "Duplicate rules: " + string.Join(", ", duplicates));
        Assert.True(discovered.Count >= 70, $"Only {discovered.Count} endpoints were discovered; endpoint discovery looks broken.");
    }

    [Fact]
    public void Only_the_documented_anonymous_endpoints_skip_authorization_and_all_of_them_are_justified()
    {
        var failures = new List<string>();
        foreach (var (method, pattern, endpoint) in Discover())
        {
            var rule = RuleFor(method, pattern);
            if (rule is null)
            {
                continue;
            }

            var hasAuthorization = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Count > 0;
            if (rule.Access == Access.Anonymous)
            {
                if (string.IsNullOrWhiteSpace(rule.Note))
                {
                    failures.Add($"{rule.Key} is anonymous but has no documented reason.");
                }

                if (hasAuthorization)
                {
                    failures.Add($"{rule.Key} is listed as anonymous but requires authorization; fix the rule.");
                }

                if (rule.RateLimited && endpoint.Metadata.GetMetadata<EnableRateLimitingAttribute>() is null)
                {
                    failures.Add($"{rule.Key} is an anonymous endpoint that must be rate limited but is not.");
                }
            }
            else if (!hasAuthorization)
            {
                failures.Add($"{rule.Key} is not on the anonymous allow-list but has no RequireAuthorization().");
            }
        }

        AssertNoFailures(failures, "Authorization metadata does not match the registry:");
    }

    [Fact]
    public async Task Without_a_session_every_endpoint_outside_the_anonymous_allow_list_answers_401()
    {
        var failures = new List<string>();
        var anonymous = NewClient();
        var ids = new RouteIds();
        foreach (var rule in RouteRegistry.All.Where(rule => rule.Access != Access.Anonymous))
        {
            await Expect(failures, anonymous, rule, ids, HttpStatusCode.Unauthorized, null);
        }

        AssertNoFailures(failures, "Endpoints reachable without signing in:");
    }

    [Fact]
    public async Task Allow_listed_anonymous_endpoints_do_not_reveal_whether_an_account_or_space_exists()
    {
        var client = NewClient();
        var unknown = await client.PostAsJsonAsync("/api/accounts/password/forgot", new { email = "nobody@example.test" });
        var (_, email) = await SignedInUser();
        var known = await client.PostAsJsonAsync("/api/accounts/password/forgot", new { email });
        Assert.Equal(HttpStatusCode.Accepted, unknown.StatusCode);
        Assert.Equal(unknown.StatusCode, known.StatusCode);
        Assert.Equal(StripTrace(await unknown.Content.ReadAsStringAsync()), StripTrace(await known.Content.ReadAsStringAsync()));

        var resendUnknown = await client.PostAsJsonAsync("/api/accounts/email/resend", new { email = "nobody@example.test" });
        var resendKnown = await client.PostAsJsonAsync("/api/accounts/email/resend", new { email });
        Assert.Equal(resendUnknown.StatusCode, resendKnown.StatusCode);

        var wrongPassword = await Login(client, email, "wrong password entirely");
        var wrongEmail = await Login(client, "nobody@example.test", "wrong password entirely");
        Assert.Equal(HttpStatusCode.Unauthorized, wrongPassword.StatusCode);
        Assert.Equal(StripTrace(await wrongPassword.Content.ReadAsStringAsync()), StripTrace(await wrongEmail.Content.ReadAsStringAsync()));
    }

    [Fact]
    public async Task A_signed_in_user_who_is_not_a_member_gets_404_for_every_space_route_and_it_looks_like_a_space_that_does_not_exist()
    {
        var world = await BuildWorld();
        var outsider = await NewUser();
        var failures = new List<string>();
        foreach (var rule in SpaceRules)
        {
            var real = world.Ids();
            await Expect(failures, outsider.Client, rule, real, HttpStatusCode.NotFound, "not_found");

            using var realResponse = await Call(outsider.Client, rule, real);
            using var unknownResponse = await Call(outsider.Client, rule, real.Copy().With("id", Guid.NewGuid()));
            var realText = await realResponse.Content.ReadAsStringAsync();
            var unknownText = await unknownResponse.Content.ReadAsStringAsync();
            if (realResponse.StatusCode != unknownResponse.StatusCode || StripTrace(realText) != StripTrace(unknownText))
            {
                failures.Add($"{rule.Key} answers differently for an existing space ({(int)realResponse.StatusCode} {Truncate(realText)}) and an unknown one ({(int)unknownResponse.StatusCode} {Truncate(unknownText)}); that lets outsiders probe which spaces exist.");
            }

            Assert.DoesNotContain(SecretText, realText);
        }

        AssertNoFailures(failures, "Non-member access to space routes:");

        var content = await world.Owner.Client.GetFromJsonAsync<JsonElement>($"/api/spaces/{world.SpaceId}/feed/posts");
        Assert.Equal(1, content.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task Resource_ids_of_one_space_never_resolve_under_another_space_even_for_someone_who_is_in_both()
    {
        var spaceA = await BuildWorld("Space A");
        var spaceB = await BuildWorld("Space B");
        var both = spaceA.Owner;
        var inviteB = (await CreateSpaceInvite(spaceB.Owner, spaceB.SpaceId, 5)).Code;
        Assert.Equal(HttpStatusCode.OK, (await JoinWith(both, inviteB)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await spaceB.Owner.Client.PostAsJsonAsync($"/api/spaces/{spaceB.SpaceId}/transfer-ownership", new { userId = both.Id })).StatusCode);

        var failures = new List<string>();
        foreach (var rule in SpaceRules.Where(rule => rule.HasResourceParameter))
        {
            var mixed = spaceA.Ids().With("id", spaceB.SpaceId);
            await Expect(failures, both.Client, rule, mixed, HttpStatusCode.NotFound, null);
        }

        AssertNoFailures(failures, "Ids of space A answered under space B:");

        var postStillThere = await spaceA.Victim.Client.GetAsync($"/api/spaces/{spaceA.SpaceId}/feed/posts/{spaceA.PostId}");
        Assert.Equal(HttpStatusCode.OK, postStillThere.StatusCode);
    }

    [Fact]
    public async Task A_member_whose_role_is_too_low_gets_403_and_the_registry_roles_match_the_code()
    {
        var world = await BuildWorld();
        var failures = new List<string>();
        foreach (var rule in SpaceRules.Where(rule => rule.MinRole > SpaceRole.Member))
        {
            await Expect(failures, world.Member.Client, rule, world.Ids(), HttpStatusCode.Forbidden, "forbidden");
            if (rule.MinRole == SpaceRole.Owner)
            {
                await Expect(failures, world.Admin.Client, rule, world.Ids(), HttpStatusCode.Forbidden, "forbidden");
            }
        }

        AssertNoFailures(failures, "Role checks:");
        Assert.Equal("Member", await RoleOf(world.Owner, world.SpaceId, world.Member.Id));
    }

    [Fact]
    public async Task Registry_requests_are_well_formed_because_the_owner_can_read_every_GET_route()
    {
        var world = await BuildWorld();
        var failures = new List<string>();
        foreach (var rule in SpaceRules.Where(rule => rule.Method == "GET" && !rule.CoupleOnly))
        {
            await Expect(failures, world.Owner.Client, rule, world.Ids(), HttpStatusCode.OK, null);
        }

        AssertNoFailures(failures, "Positive control failed, the 404 expectations elsewhere would prove nothing:");
    }

    [Fact]
    public async Task When_a_module_is_disabled_even_the_owner_gets_404_module_disabled_on_every_route_of_that_module()
    {
        var world = await BuildWorld();
        foreach (var module in new[] { "feed", "events", "memories", "calendar", "expenses", "polls", "lists", "quotes", "trips" })
        {
            await SetModule(world.Owner, world.SpaceId, module, false);
        }

        var failures = new List<string>();
        foreach (var rule in SpaceRules.Where(rule => rule.Module is not null))
        {
            await Expect(failures, world.Member.Client, rule, world.Ids(), HttpStatusCode.NotFound, "module_disabled");
            await Expect(failures, world.Owner.Client, rule, world.Ids(), HttpStatusCode.NotFound, "module_disabled");
        }

        AssertNoFailures(failures, "Disabled modules still answer:");

        var updates = await world.Member.Client.GetFromJsonAsync<JsonElement>("/api/feed/updates");
        Assert.DoesNotContain(updates.GetProperty("items").EnumerateArray(), item => item.GetProperty("post").GetProperty("id").GetGuid() == world.PostId);
        var upcoming = await world.Member.Client.GetFromJsonAsync<JsonElement>("/api/events/upcoming");
        Assert.DoesNotContain(upcoming.EnumerateArray(), item => item.GetProperty("event").GetProperty("spaceId").GetGuid() == world.SpaceId);

        await SetModule(world.Owner, world.SpaceId, "feed", true);
        Assert.Equal(HttpStatusCode.OK, (await world.Member.Client.GetAsync($"/api/spaces/{world.SpaceId}/feed/posts/{world.PostId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await world.Member.Client.GetAsync($"/api/spaces/{world.SpaceId}/events/{world.EventId}")).StatusCode);
    }

    [Fact]
    public async Task A_removed_member_gets_404_on_every_space_route_with_the_very_same_session()
    {
        var world = await BuildWorld();
        foreach (var rule in SpaceRules.Where(rule => rule.Method == "GET" && rule.MinRole == SpaceRole.Member && !rule.CoupleOnly))
        {
            var before = await Call(world.Victim.Client, rule, world.Ids());
            Assert.True(before.StatusCode == HttpStatusCode.OK, $"{rule.Key} must work for a member before removal but answered {(int)before.StatusCode}");
        }

        await RemoveFromSpace(world.Owner, world.SpaceId, world.Victim);

        var failures = new List<string>();
        foreach (var rule in SpaceRules)
        {
            await Expect(failures, world.Victim.Client, rule, world.Ids(), HttpStatusCode.NotFound, "not_found");
        }

        AssertNoFailures(failures, "A removed member still reaches the space:");
        Assert.Equal(HttpStatusCode.OK, (await world.Owner.Client.GetAsync($"/api/spaces/{world.SpaceId}/feed/posts/{world.PostId}")).StatusCode);
    }

    [Fact]
    public async Task Routes_that_take_an_own_resource_id_answer_404_for_other_peoples_ids()
    {
        var owner = await NewUser();
        var other = await NewUser();
        var spaceId = await CreateSpace(owner);
        var invite = await CreatedBody(owner, "/api/accounts/invites", new { maxUses = 1 });
        var inviteId = invite.GetProperty("id").GetGuid();
        await Seed(owner.Id, spaceId);
        var notificationId = (await NotificationRows(owner.Id, spaceId)).Single().Id;

        var failures = new List<string>();
        foreach (var rule in RouteRegistry.All.Where(rule => rule.Access == Access.OwnResource))
        {
            var ids = new RouteIds().With("id", rule.Pattern.Contains("notifications", StringComparison.Ordinal) ? notificationId : inviteId);
            await Expect(failures, other.Client, rule, ids, HttpStatusCode.NotFound, null);
        }

        AssertNoFailures(failures, "Own-resource routes leaked or acted on someone else's resource:");
        Assert.True((await owner.Client.GetFromJsonAsync<JsonElement>("/api/accounts/invites")).EnumerateArray().Single().GetProperty("revoked").GetBoolean() == false);
        Assert.Equal(1, (await owner.Client.GetFromJsonAsync<JsonElement>("/api/notifications/unread-count")).GetProperty("count").GetInt32());
    }

    private Task<Guid> Seed(Guid userId, Guid spaceId) =>
        WithDb(async db =>
        {
            var row = new Shared.Notifications.Notification
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                Type = "space.member_joined",
                SpaceId = spaceId,
                PayloadJson = "{\"spaceName\":\"x\",\"memberName\":\"y\"}",
                CreatedAt = DateTimeOffset.UtcNow,
            };
            db.Notifications.Add(row);
            await db.SaveChangesAsync();
            return row.Id;
        });
}
