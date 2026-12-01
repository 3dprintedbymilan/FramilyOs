using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Tests;

public sealed class ExpensesCreateTests : ExpensesTestBase
{
    [Fact]
    public async Task Creating_an_expense_returns_the_computed_shares_for_every_split_type()
    {
        var world = await ExpensesSpace();
        var (owner, member, other) = (world.Owner, world.Member, world.Other);

        var equal = await AddExpense(member, world.SpaceId, Expense(owner.Id, EqualSplit(owner.Id, member.Id, other.Id), 10_000));
        Assert.Equal("Equal", equal.GetProperty("splitType").GetString());
        Assert.Equal(world.SpaceId, equal.GetProperty("spaceId").GetGuid());
        Assert.Equal("Dinner", equal.GetProperty("description").GetString());
        Assert.Equal(10_000, equal.GetProperty("amountMinor").GetInt64());
        Assert.Equal("EUR", equal.GetProperty("currency").GetString());
        Assert.Equal(Today, equal.GetProperty("date").GetString());
        Assert.Equal(owner.Id, equal.GetProperty("paidBy").GetProperty("userId").GetGuid());
        Assert.False(equal.GetProperty("paidBy").GetProperty("isFormerMember").GetBoolean());
        Assert.Equal(member.Id, equal.GetProperty("createdBy").GetProperty("userId").GetGuid());
        Assert.Equal(JsonValueKind.Null, equal.GetProperty("updatedAt").ValueKind);
        Assert.True(equal.GetProperty("canManage").GetBoolean());
        var equalShares = equal.GetProperty("shares").EnumerateArray().ToList();
        Assert.Equal(3, equalShares.Count);
        Assert.Equal(10_000, equalShares.Sum(share => share.GetProperty("amountMinor").GetInt64()));
        Assert.Equal(new[] { 3333L, 3333L, 3334L }, equalShares.Select(share => share.GetProperty("amountMinor").GetInt64()).Order());
        Assert.All(equalShares, share => Assert.Equal(JsonValueKind.Null, share.GetProperty("percentBasisPoints").ValueKind));
        var firstByUserId = new[] { owner.Id, member.Id, other.Id }.OrderBy(id => id.ToString(), StringComparer.Ordinal).First();
        Assert.Equal(firstByUserId, equalShares[0].GetProperty("user").GetProperty("userId").GetGuid());
        Assert.Equal(3334, equalShares[0].GetProperty("amountMinor").GetInt64());

        var percent = await AddExpense(owner, world.SpaceId, Expense(owner.Id, PercentSplit((owner.Id, 3333), (member.Id, 3333), (other.Id, 3334)), 100));
        Assert.Equal("Percentage", percent.GetProperty("splitType").GetString());
        var percentShares = percent.GetProperty("shares").EnumerateArray().ToDictionary(
            share => share.GetProperty("user").GetProperty("userId").GetGuid(),
            share => (Amount: share.GetProperty("amountMinor").GetInt64(), Points: share.GetProperty("percentBasisPoints").GetInt32()));
        Assert.Equal(100, percentShares.Values.Sum(share => share.Amount));
        Assert.Equal(34, percentShares[other.Id].Amount);
        Assert.Equal(3334, percentShares[other.Id].Points);
        Assert.Equal(3333, percentShares[owner.Id].Points);

        var exact = await AddExpense(other, world.SpaceId, Expense(other.Id, ExactSplit((owner.Id, 700), (member.Id, 300), (other.Id, 0)), 1000, "USD", "Taxi"));
        Assert.Equal("Exact", exact.GetProperty("splitType").GetString());
        Assert.Equal(new[] { 0L, 300L, 700L }, ShareAmounts(exact).Order());

        var yen = await AddExpense(owner, world.SpaceId, Expense(owner.Id, EqualSplit(owner.Id, member.Id, other.Id), 1000, "JPY", "Ramen"));
        Assert.Equal(new[] { 333L, 333L, 334L }, ShareAmounts(yen).Order());

        var fetched = await GetOk(world.Admin, Url(world.SpaceId, $"/expenses/{equal.GetProperty("id").GetGuid()}"));
        Assert.Equal(equal.GetProperty("id").GetGuid(), fetched.GetProperty("id").GetGuid());
        Assert.Equal(ShareAmounts(equal), ShareAmounts(fetched));
        var list = await GetOk(world.Admin, Url(world.SpaceId, "/expenses"));
        Assert.Equal(4, list.GetProperty("items").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, list.GetProperty("nextCursor").ValueKind);
    }

    [Fact]
    public async Task A_lowercase_currency_is_normalised_and_the_description_is_trimmed()
    {
        var world = await ExpensesSpace();

        var created = await AddExpense(world.Member, world.SpaceId, Expense(world.Member.Id, EqualSplit(world.Member.Id), 500, " eur ", "  Coffee  "));

        Assert.Equal("EUR", created.GetProperty("currency").GetString());
        Assert.Equal("Coffee", created.GetProperty("description").GetString());
    }

    [Fact]
    public async Task Validation_errors_carry_the_contract_error_codes()
    {
        var world = await ExpensesSpace();
        var (owner, member, other) = (world.Owner, world.Member, world.Other);
        var outsider = await NewUser();
        var all = EqualSplit(owner.Id, member.Id);
        var cases = new List<(string Label, Dictionary<string, object?> Body, string Code, string Field)>();

        Dictionary<string, object?> With(string key, object? value, object? split = null)
        {
            var body = Expense(owner.Id, split ?? all);
            body[key] = value;
            return body;
        }

        cases.Add(("unsupported currency", With("currency", "BTC"), "unsupported_currency", "currency"));
        cases.Add(("empty currency", With("currency", ""), "unsupported_currency", "currency"));
        cases.Add(("missing currency", With("currency", null), "unsupported_currency", "currency"));
        cases.Add(("currency with inner space", With("currency", "E UR"), "unsupported_currency", "currency"));
        cases.Add(("percentages too low", Expense(owner.Id, PercentSplit((owner.Id, 5000), (member.Id, 4999))), "percentages_must_sum_to_100", "split"));
        cases.Add(("percentages too high", Expense(owner.Id, PercentSplit((owner.Id, 5000), (member.Id, 5001))), "percentages_must_sum_to_100", "split"));
        cases.Add(("amounts too low", Expense(owner.Id, ExactSplit((owner.Id, 500), (member.Id, 499))), "amounts_must_sum_to_total", "split"));
        cases.Add(("amounts too high", Expense(owner.Id, ExactSplit((owner.Id, 500), (member.Id, 501))), "amounts_must_sum_to_total", "split"));
        cases.Add(("one amount larger than the total", Expense(owner.Id, ExactSplit((owner.Id, long.MaxValue), (member.Id, 1))), "amounts_must_sum_to_total", "split"));
        cases.Add(("non member participant", Expense(owner.Id, EqualSplit(owner.Id, outsider.Id)), "invalid_participant", "split.participants"));
        cases.Add(("duplicate participant", Expense(owner.Id, EqualSplit(owner.Id, owner.Id)), "invalid_participant", "split.participants"));
        cases.Add(("no participants", Expense(owner.Id, EqualSplit()), "invalid_participant", "split.participants"));
        cases.Add(("unknown participant", Expense(owner.Id, EqualSplit(Guid.NewGuid())), "invalid_participant", "split.participants"));
        cases.Add(("non member payer", Expense(outsider.Id, all), "invalid_participant", "paidByUserId"));
        cases.Add(("missing payer", With("paidByUserId", null), "validation_failed", "paidByUserId"));
        cases.Add(("unknown split type", Expense(owner.Id, new { type = "Weird", participants = new[] { new { userId = owner.Id } } }), "validation_failed", "split.type"));
        cases.Add(("numeric split type", Expense(owner.Id, new { type = "1", participants = new[] { new { userId = owner.Id } } }), "validation_failed", "split.type"));
        cases.Add(("missing split", With("split", null), "validation_failed", "split.type"));
        cases.Add(("percentage without points", Expense(owner.Id, new { type = "Percentage", participants = new[] { new { userId = owner.Id } } }), "validation_failed", "split.participants"));
        cases.Add(("percentage zero points", Expense(owner.Id, PercentSplit((owner.Id, 0), (member.Id, 10_000))), "validation_failed", "split.participants"));
        cases.Add(("percentage above 100 percent", Expense(owner.Id, PercentSplit((owner.Id, 10_001))), "validation_failed", "split.participants"));
        cases.Add(("exact without amount", Expense(owner.Id, new { type = "Exact", participants = new[] { new { userId = owner.Id } } }), "validation_failed", "split.participants"));
        cases.Add(("exact negative amount", Expense(owner.Id, ExactSplit((owner.Id, 1500), (member.Id, -500))), "validation_failed", "split.participants"));
        cases.Add(("participant without id", Expense(owner.Id, new { type = "Equal", participants = new[] { new { userId = (Guid?)null } } }), "invalid_participant", "split.participants"));

        var failures = new List<string>();
        foreach (var (label, body, code, field) in cases)
        {
            using var response = await owner.Client.PostAsJsonAsync(Url(world.SpaceId, "/expenses"), body);
            try
            {
                await AssertProblem(response, HttpStatusCode.BadRequest, code, field);
            }
            catch (Exception exception) when (exception is Xunit.Sdk.XunitException or KeyNotFoundException)
            {
                failures.Add($"{label}: {exception.Message}");
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
        var list = await GetOk(owner, Url(world.SpaceId, "/expenses"));
        Assert.Equal(0, list.GetProperty("items").GetArrayLength());
        _ = other;
    }

    [Fact]
    public async Task Amount_description_and_date_bounds_are_enforced()
    {
        var world = await ExpensesSpace();
        var owner = world.Owner;
        var split = EqualSplit(owner.Id);
        Dictionary<string, object?> With(string key, object? value)
        {
            var body = Expense(owner.Id, split);
            body[key] = value;
            return body;
        }

        var accepted = new List<Dictionary<string, object?>>
        {
            With("amountMinor", 1), With("amountMinor", 1_000_000_000), With("description", new string('x', 120)),
            With("date", DaysFromToday(1)), With("date", "2000-01-01"), With("date", DaysFromToday(-3000)),
        };
        foreach (var body in accepted)
        {
            var response = await owner.Client.PostAsJsonAsync(Url(world.SpaceId, "/expenses"), body);
            Assert.True(response.StatusCode == HttpStatusCode.Created, $"{JsonSerializer.Serialize(body)} answered {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        }

        var rejected = new List<(Dictionary<string, object?> Body, string Field)>
        {
            (With("amountMinor", 0), "amountMinor"), (With("amountMinor", -5), "amountMinor"), (With("amountMinor", 1_000_000_001), "amountMinor"),
            (With("amountMinor", long.MaxValue), "amountMinor"), (With("amountMinor", null), "amountMinor"),
            (With("description", ""), "description"), (With("description", "   "), "description"), (With("description", null), "description"),
            (With("description", new string('x', 121)), "description"),
            (With("date", DaysFromToday(2)), "date"), (With("date", "1999-12-31"), "date"), (With("date", "2026-02-30"), "date"),
            (With("date", "01/02/2026"), "date"), (With("date", ""), "date"), (With("date", null), "date"), (With("date", "2026-1-5"), "date"),
            (With("date", "9999-12-31"), "date"), (With("date", "0001-01-01"), "date"), (With("date", DateTime.UtcNow.ToString("o")), "date"),
        };
        foreach (var (body, field) in rejected)
        {
            using var response = await owner.Client.PostAsJsonAsync(Url(world.SpaceId, "/expenses"), body);
            await AssertProblem(response, HttpStatusCode.BadRequest, "validation_failed", field);
        }

        var list = await GetOk(owner, Url(world.SpaceId, "/expenses?limit=50"));
        Assert.Equal(accepted.Count, list.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task Updating_replaces_the_expense_and_recomputes_the_shares_and_balances()
    {
        var world = await ExpensesSpace();
        var (owner, admin, member) = (world.Owner, world.Admin, world.Member);
        var created = await AddExpense(member, world.SpaceId, Expense(member.Id, EqualSplit(owner.Id, member.Id), 1000));
        var id = created.GetProperty("id").GetGuid();
        var before = await Balances(owner, world.SpaceId);
        Assert.Equal(-500, Net(before, "EUR", owner.Id));
        Assert.Equal(500, Net(before, "EUR", member.Id));

        var update = Expense(admin.Id, PercentSplit((owner.Id, 2500), (member.Id, 2500), (admin.Id, 5000)), 1234, "USD", "Groceries", DaysFromToday(-1));
        var response = await member.Client.PutAsJsonAsync(Url(world.SpaceId, $"/expenses/{id}"), update);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var updated = await Body(response);

        Assert.Equal(id, updated.GetProperty("id").GetGuid());
        Assert.Equal("Groceries", updated.GetProperty("description").GetString());
        Assert.Equal(1234, updated.GetProperty("amountMinor").GetInt64());
        Assert.Equal("USD", updated.GetProperty("currency").GetString());
        Assert.Equal(DaysFromToday(-1), updated.GetProperty("date").GetString());
        Assert.Equal(admin.Id, updated.GetProperty("paidBy").GetProperty("userId").GetGuid());
        Assert.Equal("Percentage", updated.GetProperty("splitType").GetString());
        Assert.Equal(member.Id, updated.GetProperty("createdBy").GetProperty("userId").GetGuid());
        Assert.NotEqual(JsonValueKind.Null, updated.GetProperty("updatedAt").ValueKind);
        Assert.Equal(3, updated.GetProperty("shares").GetArrayLength());
        Assert.Equal(1234, ShareAmounts(updated).Sum());
        Assert.True(Math.Abs((created.GetProperty("createdAt").GetDateTimeOffset() - updated.GetProperty("createdAt").GetDateTimeOffset()).TotalMilliseconds) < 1);

        var after = await Balances(owner, world.SpaceId);
        Assert.Throws<InvalidOperationException>(() => CurrencyEntry(after, "EUR"));
        Assert.Equal(1234 - 617, Net(after, "USD", admin.Id));
        Assert.Equal(0, TotalNet(after, "USD"));
        var rows = await WithDb(db => db.ExpenseShares.AsNoTracking().CountAsync(share => share.ExpenseId == id));
        Assert.Equal(3, rows);

        var shrink = await member.Client.PutAsJsonAsync(Url(world.SpaceId, $"/expenses/{id}"), Expense(member.Id, EqualSplit(member.Id), 700));
        Assert.Equal(HttpStatusCode.OK, shrink.StatusCode);
        Assert.Equal(1, await WithDb(db => db.ExpenseShares.AsNoTracking().CountAsync(share => share.ExpenseId == id)));

        var invalid = await member.Client.PutAsJsonAsync(Url(world.SpaceId, $"/expenses/{id}"), Expense(member.Id, PercentSplit((member.Id, 9000))));
        await AssertProblem(invalid, HttpStatusCode.BadRequest, "percentages_must_sum_to_100", "split");
        var unchanged = await GetOk(member, Url(world.SpaceId, $"/expenses/{id}"));
        Assert.Equal("Equal", unchanged.GetProperty("splitType").GetString());
        Assert.Equal(700, unchanged.GetProperty("amountMinor").GetInt64());
    }

    [Fact]
    public async Task Deleting_is_a_soft_delete_and_balances_update_immediately()
    {
        var world = await ExpensesSpace();
        var (owner, member) = (world.Owner, world.Member);
        var keep = await AddExpenseId(owner, world.SpaceId, Expense(owner.Id, EqualSplit(owner.Id, member.Id), 400));
        var id = await AddExpenseId(member, world.SpaceId, Expense(member.Id, EqualSplit(owner.Id, member.Id), 1000));
        Assert.Equal(300, Net(await Balances(owner, world.SpaceId), "EUR", member.Id));

        var response = await member.Client.DeleteAsync(Url(world.SpaceId, $"/expenses/{id}"));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var row = await WithDb(db => db.Expenses.AsNoTracking().SingleAsync(expense => expense.Id == id));
        Assert.NotNull(row.DeletedAt);
        Assert.Equal(2, await WithDb(db => db.ExpenseShares.AsNoTracking().CountAsync(share => share.ExpenseId == id)));
        Assert.Equal(HttpStatusCode.NotFound, (await member.Client.GetAsync(Url(world.SpaceId, $"/expenses/{id}"))).StatusCode);
        var ids = (await GetOk(owner, Url(world.SpaceId, "/expenses"))).GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetGuid()).ToList();
        Assert.Equal([keep], ids);
        var balances = await Balances(owner, world.SpaceId);
        Assert.Equal(-200, Net(balances, "EUR", member.Id));
        Assert.Equal(200, Net(balances, "EUR", owner.Id));
        Assert.Equal(200, Mine(balances, "EUR"));

        await AssertProblem(await member.Client.DeleteAsync(Url(world.SpaceId, $"/expenses/{id}")), HttpStatusCode.NotFound, "not_found");
        var put = await member.Client.PutAsJsonAsync(Url(world.SpaceId, $"/expenses/{id}"), Expense(member.Id, EqualSplit(member.Id)));
        await AssertProblem(put, HttpStatusCode.NotFound, "not_found");

        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.DeleteAsync(Url(world.SpaceId, $"/expenses/{keep}"))).StatusCode);
        var empty = await Balances(owner, world.SpaceId);
        Assert.Equal(0, empty.GetProperty("currencies").GetArrayLength());
        Assert.Equal(0, empty.GetProperty("me").GetArrayLength());
    }

    [Fact]
    public async Task Only_the_creator_and_admins_can_change_or_delete_an_expense()
    {
        var world = await ExpensesSpace();
        var (owner, admin, member, other) = (world.Owner, world.Admin, world.Member, world.Other);
        var outsider = await NewUser();
        var id = await AddExpenseId(member, world.SpaceId, Expense(member.Id, EqualSplit(owner.Id, member.Id, other.Id), 900));
        var url = Url(world.SpaceId, $"/expenses/{id}");
        var body = Expense(member.Id, EqualSplit(member.Id), 100);

        await AssertProblem(await other.Client.PutAsJsonAsync(url, body), HttpStatusCode.Forbidden, "forbidden");
        await AssertProblem(await other.Client.DeleteAsync(url), HttpStatusCode.Forbidden, "forbidden");
        await AssertProblem(await outsider.Client.GetAsync(url), HttpStatusCode.NotFound, "not_found");
        await AssertProblem(await outsider.Client.PutAsJsonAsync(url, body), HttpStatusCode.NotFound, "not_found");
        await AssertProblem(await outsider.Client.DeleteAsync(url), HttpStatusCode.NotFound, "not_found");
        await AssertProblem(await outsider.Client.PostAsJsonAsync(Url(world.SpaceId, "/expenses"), body), HttpStatusCode.NotFound, "not_found");
        await AssertProblem(await outsider.Client.GetAsync(Url(world.SpaceId, "/expenses")), HttpStatusCode.NotFound, "not_found");
        await AssertProblem(await outsider.Client.GetAsync(Url(world.SpaceId, "/balances")), HttpStatusCode.NotFound, "not_found");
        Assert.Equal(HttpStatusCode.Unauthorized, (await NewClient().GetAsync(url)).StatusCode);

        Assert.False((await GetOk(other, url)).GetProperty("canManage").GetBoolean());
        Assert.True((await GetOk(member, url)).GetProperty("canManage").GetBoolean());
        Assert.True((await GetOk(admin, url)).GetProperty("canManage").GetBoolean());
        Assert.True((await GetOk(owner, url)).GetProperty("canManage").GetBoolean());
        var listed = (await GetOk(other, Url(world.SpaceId, "/expenses"))).GetProperty("items")[0];
        Assert.False(listed.GetProperty("canManage").GetBoolean());

        Assert.Equal(HttpStatusCode.OK, (await admin.Client.PutAsJsonAsync(url, Expense(member.Id, EqualSplit(member.Id, other.Id), 200))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.Client.PutAsJsonAsync(url, Expense(member.Id, EqualSplit(member.Id, other.Id), 300))).StatusCode);
        var afterAdminEdit = await GetOk(member, url);
        Assert.Equal(member.Id, afterAdminEdit.GetProperty("createdBy").GetProperty("userId").GetGuid());
        Assert.Equal(HttpStatusCode.OK, (await member.Client.PutAsJsonAsync(url, Expense(member.Id, EqualSplit(member.Id), 400))).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.Client.DeleteAsync(url)).StatusCode);
        var second = await AddExpenseId(member, world.SpaceId, Expense(member.Id, EqualSplit(member.Id)));
        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.DeleteAsync(Url(world.SpaceId, $"/expenses/{second}"))).StatusCode);
        var third = await AddExpenseId(member, world.SpaceId, Expense(member.Id, EqualSplit(member.Id)));
        Assert.Equal(HttpStatusCode.NoContent, (await member.Client.DeleteAsync(Url(world.SpaceId, $"/expenses/{third}"))).StatusCode);
    }

    [Fact]
    public async Task Expenses_of_another_space_never_resolve_and_a_disabled_module_answers_404()
    {
        var world = await ExpensesSpace();
        var otherSpace = await CreateSpace(world.Owner, name: "Elsewhere");
        var id = await AddExpenseId(world.Member, world.SpaceId, Expense(world.Member.Id, EqualSplit(world.Member.Id)));
        await AssertProblem(await world.Owner.Client.GetAsync(Url(otherSpace, $"/expenses/{id}")), HttpStatusCode.NotFound, "not_found");
        await AssertProblem(await world.Owner.Client.DeleteAsync(Url(otherSpace, $"/expenses/{id}")), HttpStatusCode.NotFound, "not_found");

        await SetModule(world.Owner, world.SpaceId, "expenses", false);

        foreach (var (method, path) in new[] { (HttpMethod.Get, "/expenses"), (HttpMethod.Get, $"/expenses/{id}"), (HttpMethod.Get, "/balances"), (HttpMethod.Get, "/settlements") })
        {
            await AssertProblem(await Send(world.Owner.Client, method, Url(world.SpaceId, path)), HttpStatusCode.NotFound, "module_disabled");
        }

        await AssertProblem(await Send(world.Member.Client, HttpMethod.Post, Url(world.SpaceId, "/expenses"), Expense(world.Member.Id, EqualSplit(world.Member.Id))), HttpStatusCode.NotFound, "module_disabled");
        await AssertProblem(await Send(world.Member.Client, HttpMethod.Delete, Url(world.SpaceId, $"/expenses/{id}")), HttpStatusCode.NotFound, "module_disabled");

        await SetModule(world.Owner, world.SpaceId, "expenses", true);
        Assert.Equal(HttpStatusCode.OK, (await world.Member.Client.GetAsync(Url(world.SpaceId, $"/expenses/{id}"))).StatusCode);
    }

    [Fact]
    public async Task Creating_expenses_writes_audit_entries()
    {
        var world = await ExpensesSpace();
        var id = await AddExpenseId(world.Member, world.SpaceId, Expense(world.Member.Id, EqualSplit(world.Member.Id)));
        await world.Member.Client.PutAsJsonAsync(Url(world.SpaceId, $"/expenses/{id}"), Expense(world.Member.Id, EqualSplit(world.Member.Id), 5));
        await world.Member.Client.DeleteAsync(Url(world.SpaceId, $"/expenses/{id}"));
        var settlement = (await AddSettlement(world.Member, world.SpaceId, world.Member.Id, world.Other.Id, 5)).GetProperty("id").GetGuid();
        await world.Member.Client.DeleteAsync(Url(world.SpaceId, $"/settlements/{settlement}"));

        foreach (var action in new[] { "expense.created", "expense.updated", "expense.deleted", "settlement.created", "settlement.deleted" })
        {
            Assert.True(await AuditContains(action, world.SpaceId), action);
        }
    }

    [Fact]
    public async Task Expenses_are_paged_by_date_then_creation_time_with_a_keyset_cursor()
    {
        var world = await ExpensesSpace();
        var (owner, member) = (world.Owner, world.Member);
        var created = new List<(Guid Id, string Date)>();
        var dates = new[] { Today, DaysFromToday(-5), Today, DaysFromToday(-1), DaysFromToday(-5), Today, DaysFromToday(-20) };
        foreach (var date in dates)
        {
            created.Add((await AddExpenseId(member, world.SpaceId, Expense(owner.Id, EqualSplit(owner.Id, member.Id), 100, date: date)), date));
        }

        var expected = created
            .Select((item, index) => (item.Id, item.Date, Index: index))
            .OrderByDescending(item => item.Date, StringComparer.Ordinal)
            .ThenByDescending(item => item.Index)
            .Select(item => item.Id)
            .ToList();

        var seen = new List<Guid>();
        string? cursor = null;
        var pages = 0;
        do
        {
            var url = Url(world.SpaceId, "/expenses?limit=3" + (cursor is null ? "" : "&cursor=" + Uri.EscapeDataString(cursor)));
            var page = await GetOk(world.Other, url);
            var items = page.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetGuid()).ToList();
            Assert.True(items.Count <= 3);
            seen.AddRange(items);
            cursor = page.GetProperty("nextCursor").ValueKind == JsonValueKind.Null ? null : page.GetProperty("nextCursor").GetString();
            pages++;
        }
        while (cursor is not null && pages < 10);

        Assert.Equal(3, pages);
        Assert.Equal(expected, seen);
        Assert.Equal(created.Count, seen.Distinct().Count());

        var all = await GetOk(owner, Url(world.SpaceId, "/expenses?limit=500"));
        Assert.Equal(7, all.GetProperty("items").GetArrayLength());
        var one = await GetOk(owner, Url(world.SpaceId, "/expenses?limit=0"));
        Assert.Equal(1, one.GetProperty("items").GetArrayLength());
        Assert.NotEqual(JsonValueKind.Null, one.GetProperty("nextCursor").ValueKind);
        var exactFit = await GetOk(owner, Url(world.SpaceId, "/expenses?limit=7"));
        Assert.Equal(JsonValueKind.Null, exactFit.GetProperty("nextCursor").ValueKind);
    }

    [Fact]
    public async Task Pagination_is_stable_when_expenses_are_added_or_deleted_between_pages()
    {
        var world = await ExpensesSpace();
        var (owner, member) = (world.Owner, world.Member);
        var ids = new List<Guid>();
        for (var index = 0; index < 5; index++)
        {
            ids.Add(await AddExpenseId(member, world.SpaceId, Expense(owner.Id, EqualSplit(owner.Id), 100 + index)));
        }

        var first = await GetOk(owner, Url(world.SpaceId, "/expenses?limit=2"));
        var cursor = first.GetProperty("nextCursor").GetString()!;
        await AddExpenseId(member, world.SpaceId, Expense(owner.Id, EqualSplit(owner.Id), 999));
        await owner.Client.DeleteAsync(Url(world.SpaceId, $"/expenses/{ids[1]}"));

        var second = await GetOk(owner, Url(world.SpaceId, "/expenses?limit=10&cursor=" + Uri.EscapeDataString(cursor)));
        var rest = second.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetGuid()).ToList();

        Assert.Equal([ids[2], ids[0]], rest);
    }

    [Fact]
    public async Task Malformed_cursors_and_limits_never_cause_a_server_error()
    {
        var world = await ExpensesSpace();
        await AddExpense(world.Member, world.SpaceId, Expense(world.Member.Id, EqualSplit(world.Member.Id)));
        await AddSettlement(world.Member, world.SpaceId, world.Member.Id, world.Other.Id, 5);
        var cursors = new[] { "", "!!!", "abc", "====", "bm90LWEtY3Vyc29y", new string('A', 5000), "%00", "\u0000", "\U0001F600", "MC4w", "LS4tLQ" };
        var failures = new List<string>();
        foreach (var path in new[] { "/expenses", "/settlements" })
        {
            foreach (var cursor in cursors)
            {
                using var response = await world.Member.Client.GetAsync(Url(world.SpaceId, $"{path}?cursor={Uri.EscapeDataString(cursor)}"));
                if (response.StatusCode != HttpStatusCode.BadRequest || response.Content.Headers.ContentType?.MediaType != "application/problem+json")
                {
                    failures.Add($"{path} cursor '{cursor}' answered {(int)response.StatusCode}");
                }
            }

            foreach (var limit in new[] { "-1", "0", "1", "50", "51", "999999999999", "2147483648", "abc", "", "1.5", "%00" })
            {
                using var response = await world.Member.Client.GetAsync(Url(world.SpaceId, $"{path}?limit={Uri.EscapeDataString(limit)}"));
                if ((int)response.StatusCode >= 500)
                {
                    failures.Add($"{path} limit '{limit}' answered {(int)response.StatusCode}");
                }
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public async Task Hostile_nested_input_never_causes_a_server_error()
    {
        var world = await ExpensesSpace();
        var owner = world.Owner;
        var valid = Expense(owner.Id, EqualSplit(owner.Id, world.Member.Id));
        var splits = new object?[]
        {
            null, 5, "x", true, new object[0], new { }, new { type = 5, participants = 5 }, new { type = "Equal", participants = "x" },
            new { type = "Equal", participants = new object?[] { null } }, new { type = "Equal", participants = new object?[] { 5, "x" } },
            new { type = "Equal", participants = new[] { new { userId = "not-a-guid" } } },
            new { type = "Percentage", participants = new[] { new { userId = owner.Id, percentBasisPoints = int.MaxValue } } },
            new { type = "Percentage", participants = new[] { new { userId = owner.Id, percentBasisPoints = -1 } } },
            new { type = "Exact", participants = new[] { new { userId = owner.Id, amountMinor = long.MaxValue }, new { userId = world.Member.Id, amountMinor = long.MaxValue } } },
            new { type = "Exact", participants = new[] { new { userId = owner.Id, amountMinor = long.MinValue }, new { userId = world.Member.Id, amountMinor = long.MaxValue } } },
            new { type = "Exact", participants = new[] { new { userId = owner.Id, amountMinor = 1e308 } } },
            new { type = "Equal", participants = new[] { new { userId = owner.Id, percentBasisPoints = "x", amountMinor = "y" } } },
            new { type = "A\u0000B", participants = new[] { new { userId = owner.Id } } },
            new { type = new string('x', 5000), participants = new[] { new { userId = owner.Id } } },
        };
        var failures = new List<string>();
        foreach (var split in splits)
        {
            var body = new Dictionary<string, object?>(valid) { ["split"] = split };
            foreach (var (method, url) in new[] { (HttpMethod.Post, Url(world.SpaceId, "/expenses")) })
            {
                using var response = await Send(owner.Client, method, url, body);
                var status = (int)response.StatusCode;
                if (status != 400 || response.Content.Headers.ContentType?.MediaType != "application/problem+json")
                {
                    failures.Add($"{JsonSerializer.Serialize(split)} answered {status}: {await response.Content.ReadAsStringAsync()}");
                }
            }
        }

        foreach (var text in new[] { "a\u0000b", "<script>alert(1)</script>", "'; DROP TABLE expenses; --", "\U0001F468‍\U0001F469‍\U0001F467", "‮evil" })
        {
            using var response = await Send(owner.Client, HttpMethod.Post, Url(world.SpaceId, "/expenses"), Expense(owner.Id, EqualSplit(owner.Id), 100, "EUR", text));
            Assert.True((int)response.StatusCode is 201 or 400, $"description '{text}' answered {(int)response.StatusCode}");
            if (response.StatusCode == HttpStatusCode.Created)
            {
                Assert.Equal(text, (await Body(response)).GetProperty("description").GetString());
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }
}
