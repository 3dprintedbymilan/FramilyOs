using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Framily.Api.Modules.Spaces;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace Framily.Api.Tests;

public sealed class SpacesApiTests : SpacesTestBase
{
    private static readonly Dictionary<string, string[]> DefaultModules = new()
    {
        ["Personal"] = ["memories", "calendar", "lists", "quotes", "trips"],
        ["Couple"] = ["feed", "events", "memories", "calendar", "expenses", "lists", "quotes", "trips", "wrapped", "couple"],
        ["Friends"] = ["feed", "events", "memories", "calendar", "expenses", "polls", "lists", "quotes", "trips", "games", "wrapped"],
        ["Family"] = ["feed", "events", "memories", "calendar", "expenses", "lists", "quotes", "trips"],
        ["Festival"] = ["feed", "events", "memories", "calendar", "expenses", "polls", "trips", "games"],
    };

    private static readonly string[] AllKeys =
        ["feed", "events", "memories", "calendar", "expenses", "polls", "lists", "quotes", "trips", "games", "wrapped", "couple"];

    private static string[] EnabledKeys(JsonElement modules) =>
        modules.EnumerateArray().Where(m => m.GetProperty("enabled").GetBoolean()).Select(m => m.GetProperty("key").GetString()!).ToArray();

    [Fact]
    public async Task Creating_a_space_makes_the_creator_owner_and_applies_default_modules_per_type()
    {
        var user = await NewUser();

        foreach (var (type, expected) in DefaultModules)
        {
            var response = await user.Client.PostAsJsonAsync("/api/spaces", new { name = $"  My {type}  ", type, description = "About" });

            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            var detail = await Body(response);
            Assert.Equal($"My {type}", detail.GetProperty("name").GetString());
            Assert.Equal("About", detail.GetProperty("description").GetString());
            Assert.Equal(type, detail.GetProperty("type").GetString());
            Assert.Equal("Owner", detail.GetProperty("myRole").GetString());
            Assert.Equal(1, detail.GetProperty("memberCount").GetInt32());
            var modules = detail.GetProperty("modules");
            Assert.Equal(AllKeys, modules.EnumerateArray().Select(m => m.GetProperty("key").GetString()).ToArray());
            Assert.Equal(expected.OrderBy(k => k), EnabledKeys(modules).OrderBy(k => k));
            var spaceId = detail.GetProperty("id").GetGuid();
            Assert.True(await AuditContains("space.created", spaceId));
        }
    }

    [Fact]
    public async Task Creating_a_space_validates_input()
    {
        var user = await NewUser();

        foreach (var body in new object[]
                 {
                     new { name = "", type = "Friends" },
                     new { name = new string('a', 61), type = "Friends" },
                     new { name = "Ok", type = "Unicorn" },
                     new { name = "Ok", type = "3" },
                     new { name = "Ok", type = "Friends", description = new string('a', 301) },
                 })
        {
            var response = await user.Client.PostAsJsonAsync("/api/spaces", body);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.True((await Body(response)).TryGetProperty("errors", out _));
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await NewClient().PostAsJsonAsync("/api/spaces", new { name = "x", type = "Friends" })).StatusCode);
    }

    [Fact]
    public async Task Listing_returns_only_my_spaces_newest_first_with_summary_fields()
    {
        var owner = await NewUser();
        var other = await NewUser();
        var first = await CreateSpace(owner, "Family", "First");
        var second = await CreateSpace(owner, "Friends", "Second");
        await CreateSpace(other, "Friends", "Not mine");
        await JoinSpace(owner, second, other);

        var list = await Body(await owner.Client.GetAsync("/api/spaces"));

        Assert.Equal(2, list.GetArrayLength());
        Assert.Equal(second, list[0].GetProperty("id").GetGuid());
        Assert.Equal(first, list[1].GetProperty("id").GetGuid());
        Assert.Equal(2, list[0].GetProperty("memberCount").GetInt32());
        Assert.Equal("Owner", list[0].GetProperty("myRole").GetString());
        var preview = list[0].GetProperty("memberPreview");
        Assert.Equal(2, preview.GetArrayLength());
        Assert.Equal(owner.Id, preview[0].GetProperty("userId").GetGuid());
        Assert.False(preview[0].GetProperty("hasAvatar").GetBoolean());
        Assert.Equal("Test User", preview[0].GetProperty("displayName").GetString());

        var theirs = await Body(await other.Client.GetAsync("/api/spaces"));
        Assert.Equal(2, theirs.GetArrayLength());
        Assert.Equal("Member", theirs.EnumerateArray().Single(s => s.GetProperty("id").GetGuid() == second).GetProperty("myRole").GetString());
    }

    [Fact]
    public async Task Admins_can_update_details_and_validation_applies()
    {
        var owner = await NewUser();
        var spaceId = await CreateSpace(owner);

        var response = await owner.Client.PutAsJsonAsync($"/api/spaces/{spaceId}", new { name = "Renamed", description = (string?)null });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var detail = await Body(response);
        Assert.Equal("Renamed", detail.GetProperty("name").GetString());
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("description").ValueKind);
        Assert.True(await AuditContains("space.updated", spaceId));
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.Client.PutAsJsonAsync($"/api/spaces/{spaceId}", new { name = "" })).StatusCode);
    }

    [Fact]
    public async Task Modules_can_be_toggled_and_unknown_keys_are_rejected()
    {
        var owner = await NewUser();
        var spaceId = await CreateSpace(owner, "Family");
        var modules = await Body(await owner.Client.GetAsync($"/api/spaces/{spaceId}/modules"));
        Assert.DoesNotContain("polls", EnabledKeys(modules));

        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.PutAsJsonAsync($"/api/spaces/{spaceId}/modules/polls", new { enabled = true })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.PutAsJsonAsync($"/api/spaces/{spaceId}/modules/feed", new { enabled = false })).StatusCode);

        modules = await Body(await owner.Client.GetAsync($"/api/spaces/{spaceId}/modules"));
        Assert.Contains("polls", EnabledKeys(modules));
        Assert.DoesNotContain("feed", EnabledKeys(modules));
        var detail = await Body(await owner.Client.GetAsync($"/api/spaces/{spaceId}"));
        Assert.Equal(EnabledKeys(modules), EnabledKeys(detail.GetProperty("modules")));
        Assert.True(await AuditContains("space.module_changed", spaceId));

        var unknown = await owner.Client.PutAsJsonAsync($"/api/spaces/{spaceId}/modules/nope", new { enabled = true });
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal("unknown_module", await ErrorCode(unknown));
    }

    [Fact]
    public async Task The_module_filter_answers_404_module_disabled_and_passes_enabled_modules()
    {
        var owner = await NewUser();
        var member = await NewUser();
        var outsider = await NewUser();
        var spaceId = await CreateSpace(owner, "Family");
        await JoinSpace(owner, spaceId, member);
        await owner.Client.PutAsJsonAsync($"/api/spaces/{spaceId}/modules/polls", new { enabled = true });
        await owner.Client.PutAsJsonAsync($"/api/spaces/{spaceId}/modules/games", new { enabled = false });

        async Task<object?> Run(TestUser user, string module, SpaceRole minimum = SpaceRole.Member)
        {
            await using var scope = Factory.Services.CreateAsyncScope();
            var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
            http.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user.Id.ToString())], "test"));
            http.Request.RouteValues["id"] = spaceId.ToString();
            var filter = new SpaceAccessFilter(minimum, module);
            return await filter.InvokeAsync(new DefaultEndpointFilterInvocationContext(http), _ => ValueTask.FromResult<object?>("next"));
        }

        async Task AssertProblem(object? result, int status, string code)
        {
            var http = Assert.IsAssignableFrom<IResult>(result);
            Assert.Equal(status, ((IStatusCodeHttpResult)http).StatusCode);
            var problem = Assert.IsType<ProblemDetails>(((IValueHttpResult)http).Value);
            Assert.Equal(code, problem.Extensions["code"]?.ToString());
            await Task.CompletedTask;
        }

        Assert.Equal("next", await Run(member, "polls"));
        await AssertProblem(await Run(member, "games"), 404, "module_disabled");
        await AssertProblem(await Run(member, "feed", SpaceRole.Admin), 403, "forbidden");
        await AssertProblem(await Run(outsider, "polls"), 404, "not_found");
    }
}
