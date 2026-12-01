using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Framily.Api.Tests;

public sealed record GroupWorld(TestUser Owner, TestUser Admin, TestUser Member, TestUser Other, Guid SpaceId);

public abstract class PollsTestBase : SecurityTestBase
{
    protected static string Url(Guid spaceId, string path) => $"/api/spaces/{spaceId}{path}";

    protected static string DaysFromToday(int days) => DateTime.UtcNow.AddDays(days).ToString("yyyy-MM-dd");

    protected async Task<GroupWorld> GroupSpace()
    {
        var owner = await NewUser();
        var admin = await NewUser();
        var member = await NewUser();
        var other = await NewUser();
        var spaceId = await CreateSpace(owner, name: "Game night");
        await JoinSpace(owner, spaceId, admin, "Admin");
        await JoinSpace(owner, spaceId, member);
        await JoinSpace(owner, spaceId, other);
        return new GroupWorld(owner, admin, member, other, spaceId);
    }

    protected static object[] Texts(params string[] texts) => texts.Select(text => (object)new { text }).ToArray();

    protected static object[] Dates(params string[] dates) => dates.Select(date => (object)new { date }).ToArray();

    protected static Dictionary<string, object?> PollBody(
        string question = "Where do we eat?",
        object[]? options = null,
        string kind = "Single",
        string optionType = "Text",
        bool? allowAddOptions = null,
        bool? anonymous = null,
        DateTimeOffset? closesAt = null,
        string? description = null)
    {
        var body = new Dictionary<string, object?>
        {
            ["question"] = question,
            ["kind"] = kind,
            ["optionType"] = optionType,
            ["options"] = options ?? Texts("Pizza", "Pasta", "Sushi"),
        };
        if (allowAddOptions is not null) { body["allowAddOptions"] = allowAddOptions; }
        if (anonymous is not null) { body["anonymous"] = anonymous; }
        if (closesAt is not null) { body["closesAt"] = closesAt; }
        if (description is not null) { body["description"] = description; }
        return body;
    }

    protected static Task<JsonElement> CreatePoll(TestUser user, Guid spaceId, Dictionary<string, object?>? body = null) =>
        CreatedBody(user, Url(spaceId, "/polls"), body ?? PollBody());

    protected static Guid IdOf(JsonElement element) => element.GetProperty("id").GetGuid();

    protected static Guid OptionId(JsonElement poll, int index) => poll.GetProperty("options")[index].GetProperty("id").GetGuid();

    protected static Task<HttpResponseMessage> Send(HttpClient client, HttpMethod method, string url, object? body = null)
    {
        var request = new HttpRequestMessage(method, url);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return client.SendAsync(request);
    }

    protected static async Task<JsonElement> GetOk(TestUser user, string url)
    {
        var response = await user.Client.GetAsync(url);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"GET {url} answered {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return await Body(response);
    }

    protected static Task<JsonElement> GetPoll(TestUser user, Guid spaceId, Guid pollId) => GetOk(user, Url(spaceId, $"/polls/{pollId}"));

    protected static Task<HttpResponseMessage> Vote(TestUser user, Guid spaceId, Guid pollId, params Guid[] optionIds) =>
        user.Client.PutAsJsonAsync(Url(spaceId, $"/polls/{pollId}/vote"), new { optionIds });

    protected static async Task<JsonElement> VoteOk(TestUser user, Guid spaceId, Guid pollId, params Guid[] optionIds)
    {
        var response = await Vote(user, spaceId, pollId, optionIds);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"vote answered {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return await Body(response);
    }

    protected static int Count(JsonElement poll, int optionIndex) => poll.GetProperty("options")[optionIndex].GetProperty("voteCount").GetInt32();

    protected static List<Guid> VoterIds(JsonElement poll, int optionIndex) =>
        poll.GetProperty("options")[optionIndex].GetProperty("voters").EnumerateArray().Select(voter => voter.GetProperty("userId").GetGuid()).ToList();

    protected static Dictionary<string, object?> QuoteBody(
        string text = "Never trust a calendar", string? name = null, Guid? userId = null, string? saidOn = null, string? context = null)
    {
        var body = new Dictionary<string, object?> { ["text"] = text };
        if (name is not null) { body["attributedToName"] = name; }
        if (userId is not null) { body["attributedToUserId"] = userId; }
        if (saidOn is not null) { body["saidOn"] = saidOn; }
        if (context is not null) { body["context"] = context; }
        return body;
    }

    protected static Task<JsonElement> CreateQuote(TestUser user, Guid spaceId, Dictionary<string, object?>? body = null) =>
        CreatedBody(user, Url(spaceId, "/quotes"), body ?? QuoteBody());

    protected static async Task AssertProblem(HttpResponseMessage response, HttpStatusCode status, string code, string? field = null)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == status, $"expected {(int)status} {code} but got {(int)response.StatusCode}: {text}");
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var document = JsonDocument.Parse(text);
        Assert.Equal(code, document.RootElement.GetProperty("code").GetString());
        if (field is not null)
        {
            Assert.True(document.RootElement.GetProperty("errors").TryGetProperty(field, out _), $"errors does not name {field}: {text}");
        }
    }

    protected static async Task<List<JsonElement>> Items(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await Body(response)).GetProperty("items").EnumerateArray().ToList();
    }

    protected static async Task DeleteAccount(TestUser user)
    {
        var response = await Send(user.Client, HttpMethod.Delete, "/api/accounts/me", new { password = StrongPassword });
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    protected static async Task Rename(TestUser user, string name)
    {
        var response = await user.Client.PutAsJsonAsync("/api/accounts/me", new { displayName = name, locale = "en" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
