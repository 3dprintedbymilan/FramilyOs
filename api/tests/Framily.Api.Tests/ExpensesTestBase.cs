using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Framily.Api.Tests;

public sealed record ExpensesWorld(TestUser Owner, TestUser Admin, TestUser Member, TestUser Other, Guid SpaceId);

public abstract class ExpensesTestBase : SecurityTestBase
{
    protected static string Today => DateTime.UtcNow.ToString("yyyy-MM-dd");

    protected static string DaysFromToday(int days) => DateTime.UtcNow.AddDays(days).ToString("yyyy-MM-dd");

    protected static string Url(Guid spaceId, string path) => $"/api/spaces/{spaceId}{path}";

    protected async Task<ExpensesWorld> ExpensesSpace()
    {
        var owner = await NewUser();
        var admin = await NewUser();
        var member = await NewUser();
        var other = await NewUser();
        var spaceId = await CreateSpace(owner, name: "Trip money");
        await JoinSpace(owner, spaceId, admin, "Admin");
        await JoinSpace(owner, spaceId, member);
        await JoinSpace(owner, spaceId, other);
        return new ExpensesWorld(owner, admin, member, other, spaceId);
    }

    protected static object EqualSplit(params Guid[] users) =>
        new { type = "Equal", participants = users.Select(user => new { userId = user }).ToArray() };

    protected static object PercentSplit(params (Guid User, int BasisPoints)[] shares) =>
        new { type = "Percentage", participants = shares.Select(share => new { userId = share.User, percentBasisPoints = share.BasisPoints }).ToArray() };

    protected static object ExactSplit(params (Guid User, long Amount)[] shares) =>
        new { type = "Exact", participants = shares.Select(share => new { userId = share.User, amountMinor = share.Amount }).ToArray() };

    protected static Dictionary<string, object?> Expense(
        Guid paidBy, object split, long amountMinor = 1000, string currency = "EUR", string description = "Dinner", string? date = null) =>
        new()
        {
            ["description"] = description,
            ["amountMinor"] = amountMinor,
            ["currency"] = currency,
            ["date"] = date ?? Today,
            ["paidByUserId"] = paidBy,
            ["split"] = split,
        };

    protected static Task<JsonElement> AddExpense(TestUser user, Guid spaceId, Dictionary<string, object?> body) =>
        CreatedBody(user, Url(spaceId, "/expenses"), body);

    protected static async Task<Guid> AddExpenseId(TestUser user, Guid spaceId, Dictionary<string, object?> body) =>
        (await AddExpense(user, spaceId, body)).GetProperty("id").GetGuid();

    protected static Task<JsonElement> AddSettlement(TestUser user, Guid spaceId, Guid from, Guid to, long amount, string currency = "EUR") =>
        CreatedBody(user, Url(spaceId, "/settlements"), SettlementPayload(from, to, amount, currency));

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

    protected static Task<JsonElement> Balances(TestUser user, Guid spaceId) => GetOk(user, Url(spaceId, "/balances"));

    protected static JsonElement CurrencyEntry(JsonElement balances, string currency) =>
        balances.GetProperty("currencies").EnumerateArray().Single(entry => entry.GetProperty("currency").GetString() == currency);

    protected static JsonElement? FindBalance(JsonElement balances, string currency, Guid user) =>
        CurrencyEntry(balances, currency).GetProperty("balances").EnumerateArray()
            .Where(row => row.GetProperty("user").GetProperty("userId").ValueKind != JsonValueKind.Null && row.GetProperty("user").GetProperty("userId").GetGuid() == user)
            .Select(row => (JsonElement?)row)
            .FirstOrDefault();

    protected static long Net(JsonElement balances, string currency, Guid user) =>
        FindBalance(balances, currency, user)?.GetProperty("netMinor").GetInt64() ?? 0;

    protected static long Mine(JsonElement balances, string currency) =>
        balances.GetProperty("me").EnumerateArray().Single(entry => entry.GetProperty("currency").GetString() == currency).GetProperty("netMinor").GetInt64();

    protected static long TotalNet(JsonElement balances, string currency) =>
        CurrencyEntry(balances, currency).GetProperty("balances").EnumerateArray().Sum(row => row.GetProperty("netMinor").GetInt64());

    protected static List<(Guid From, Guid To, long Amount)> Suggestions(JsonElement balances, string currency) =>
        CurrencyEntry(balances, currency).GetProperty("settleUp").EnumerateArray()
            .Select(row => (row.GetProperty("from").GetProperty("userId").GetGuid(), row.GetProperty("to").GetProperty("userId").GetGuid(), row.GetProperty("amountMinor").GetInt64()))
            .ToList();

    protected static List<long> ShareAmounts(JsonElement expense) =>
        expense.GetProperty("shares").EnumerateArray().Select(share => share.GetProperty("amountMinor").GetInt64()).ToList();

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
}
