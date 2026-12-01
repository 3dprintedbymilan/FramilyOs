using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Tests;

public sealed class ExpensesBalancesTests : ExpensesTestBase
{
    [Fact]
    public async Task Recording_a_settlement_validates_the_parties_the_amount_and_the_caller()
    {
        var world = await ExpensesSpace();
        var (owner, admin, member, other) = (world.Owner, world.Admin, world.Member, world.Other);
        var outsider = await NewUser();
        var url = Url(world.SpaceId, "/settlements");

        var created = await AddSettlement(member, world.SpaceId, member.Id, other.Id, 2500);
        Assert.Equal(member.Id, created.GetProperty("from").GetProperty("userId").GetGuid());
        Assert.Equal(other.Id, created.GetProperty("to").GetProperty("userId").GetGuid());
        Assert.Equal(member.Id, created.GetProperty("createdBy").GetProperty("userId").GetGuid());
        Assert.Equal(2500, created.GetProperty("amountMinor").GetInt64());
        Assert.Equal("EUR", created.GetProperty("currency").GetString());
        Assert.Equal(Today, created.GetProperty("date").GetString());
        Assert.Equal(JsonValueKind.Null, created.GetProperty("note").ValueKind);
        Assert.True(created.GetProperty("canManage").GetBoolean());

        var asReceiver = await CreatedBody(other, url, SettlementPayload(member.Id, other.Id, 100));
        Assert.Equal(other.Id, asReceiver.GetProperty("createdBy").GetProperty("userId").GetGuid());
        await CreatedBody(admin, url, SettlementPayload(member.Id, other.Id, 100));
        await CreatedBody(owner, url, SettlementPayload(other.Id, member.Id, 100));
        await CreatedBody(admin, url, SettlementPayload(admin.Id, owner.Id, 100));

        await AssertProblem(await member.Client.PostAsJsonAsync(url, SettlementPayload(other.Id, owner.Id, 100)), HttpStatusCode.Forbidden, "forbidden");
        await AssertProblem(await member.Client.PostAsJsonAsync(url, SettlementPayload(owner.Id, admin.Id, 100)), HttpStatusCode.Forbidden, "forbidden");
        await AssertProblem(await outsider.Client.PostAsJsonAsync(url, SettlementPayload(outsider.Id, member.Id, 100)), HttpStatusCode.NotFound, "not_found");
        await AssertProblem(await member.Client.PostAsJsonAsync(url, SettlementPayload(member.Id, member.Id, 100)), HttpStatusCode.BadRequest, "validation_failed", "toUserId");
        await AssertProblem(await member.Client.PostAsJsonAsync(url, SettlementPayload(member.Id, outsider.Id, 100)), HttpStatusCode.BadRequest, "invalid_participant", "toUserId");
        await AssertProblem(await owner.Client.PostAsJsonAsync(url, SettlementPayload(outsider.Id, member.Id, 100)), HttpStatusCode.BadRequest, "invalid_participant", "fromUserId");
        await AssertProblem(await owner.Client.PostAsJsonAsync(url, SettlementPayload(Guid.NewGuid(), Guid.NewGuid(), 100)), HttpStatusCode.BadRequest, "invalid_participant");
        await AssertProblem(await member.Client.PostAsJsonAsync(url, SettlementPayload(member.Id, other.Id, 100, "BTC")), HttpStatusCode.BadRequest, "unsupported_currency", "currency");

        foreach (var amount in new long[] { 0, -1, 1_000_000_001, long.MaxValue })
        {
            await AssertProblem(await member.Client.PostAsJsonAsync(url, SettlementPayload(member.Id, other.Id, amount)), HttpStatusCode.BadRequest, "validation_failed", "amountMinor");
        }

        foreach (var amount in new long[] { 1, 1_000_000_000 })
        {
            Assert.Equal(HttpStatusCode.Created, (await member.Client.PostAsJsonAsync(url, SettlementPayload(member.Id, other.Id, amount))).StatusCode);
        }

        await AssertProblem(await member.Client.PostAsJsonAsync(url, new { toUserId = other.Id, amountMinor = 5, currency = "EUR" }), HttpStatusCode.BadRequest, "validation_failed", "fromUserId");
        await AssertProblem(await member.Client.PostAsJsonAsync(url, new { fromUserId = member.Id, amountMinor = 5, currency = "EUR" }), HttpStatusCode.BadRequest, "validation_failed", "toUserId");

        var dated = SettlementPayload(member.Id, other.Id, 100);
        dated["date"] = DaysFromToday(-30);
        dated["note"] = "  Cash at the bar  ";
        var withDate = await CreatedBody(member, url, dated);
        Assert.Equal(DaysFromToday(-30), withDate.GetProperty("date").GetString());
        Assert.Equal("Cash at the bar", withDate.GetProperty("note").GetString());
        var blankNote = SettlementPayload(member.Id, other.Id, 100);
        blankNote["note"] = "   ";
        Assert.Equal(JsonValueKind.Null, (await CreatedBody(member, url, blankNote)).GetProperty("note").ValueKind);
        var longNote = SettlementPayload(member.Id, other.Id, 100);
        longNote["note"] = new string('n', 200);
        Assert.Equal(HttpStatusCode.Created, (await member.Client.PostAsJsonAsync(url, longNote)).StatusCode);

        foreach (var (label, key, value, field) in new (string, string, object?, string)[]
        {
            ("note too long", "note", new string('n', 201), "note"),
            ("future date", "date", DaysFromToday(2), "date"),
            ("ancient date", "date", "1999-12-31", "date"),
            ("bad date", "date", "2026-02-30", "date"),
            ("slash date", "date", "01/02/2026", "date"),
        })
        {
            var body = SettlementPayload(member.Id, other.Id, 100);
            body[key] = value;
            using var response = await member.Client.PostAsJsonAsync(url, body);
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, label);
            await AssertProblem(response, HttpStatusCode.BadRequest, "validation_failed", field);
        }

        var tomorrow = SettlementPayload(member.Id, other.Id, 100);
        tomorrow["date"] = DaysFromToday(1);
        Assert.Equal(HttpStatusCode.Created, (await member.Client.PostAsJsonAsync(url, tomorrow)).StatusCode);
    }

    [Fact]
    public async Task Settlements_can_be_deleted_by_their_creator_and_admins_and_balances_follow()
    {
        var world = await ExpensesSpace();
        var (owner, admin, member, other) = (world.Owner, world.Admin, world.Member, world.Other);
        var outsider = await NewUser();
        await AddExpense(owner, world.SpaceId, Expense(owner.Id, EqualSplit(owner.Id, member.Id), 1000));
        Assert.Equal(-500, Net(await Balances(owner, world.SpaceId), "EUR", member.Id));

        var id = (await AddSettlement(member, world.SpaceId, member.Id, owner.Id, 500)).GetProperty("id").GetGuid();
        var url = Url(world.SpaceId, $"/settlements/{id}");
        var settled = await Balances(owner, world.SpaceId);
        Assert.Equal(0, Net(settled, "EUR", member.Id));
        Assert.Equal(0, Net(settled, "EUR", owner.Id));
        Assert.Empty(Suggestions(settled, "EUR"));

        await AssertProblem(await other.Client.DeleteAsync(url), HttpStatusCode.Forbidden, "forbidden");
        await AssertProblem(await owner.Client.DeleteAsync(Url(world.SpaceId, $"/settlements/{Guid.NewGuid()}")), HttpStatusCode.NotFound, "not_found");
        await AssertProblem(await outsider.Client.DeleteAsync(url), HttpStatusCode.NotFound, "not_found");
        var listed = (await GetOk(owner, Url(world.SpaceId, "/settlements"))).GetProperty("items")[0];
        Assert.True(listed.GetProperty("canManage").GetBoolean());
        Assert.False((await GetOk(other, Url(world.SpaceId, "/settlements"))).GetProperty("items")[0].GetProperty("canManage").GetBoolean());

        Assert.Equal(HttpStatusCode.NoContent, (await member.Client.DeleteAsync(url)).StatusCode);
        var row = await WithDb(db => db.Settlements.AsNoTracking().SingleAsync(settlement => settlement.Id == id));
        Assert.NotNull(row.DeletedAt);
        Assert.Equal(0, (await GetOk(owner, Url(world.SpaceId, "/settlements"))).GetProperty("items").GetArrayLength());
        Assert.Equal(-500, Net(await Balances(owner, world.SpaceId), "EUR", member.Id));
        await AssertProblem(await member.Client.DeleteAsync(url), HttpStatusCode.NotFound, "not_found");

        var byAdmin = (await AddSettlement(member, world.SpaceId, member.Id, owner.Id, 200)).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await admin.Client.DeleteAsync(Url(world.SpaceId, $"/settlements/{byAdmin}"))).StatusCode);
        var byOwner = (await AddSettlement(member, world.SpaceId, member.Id, owner.Id, 200)).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.DeleteAsync(Url(world.SpaceId, $"/settlements/{byOwner}"))).StatusCode);
        var otherSpace = await CreateSpace(owner, name: "Elsewhere");
        var third = (await AddSettlement(member, world.SpaceId, member.Id, owner.Id, 200)).GetProperty("id").GetGuid();
        await AssertProblem(await owner.Client.DeleteAsync(Url(otherSpace, $"/settlements/{third}")), HttpStatusCode.NotFound, "not_found");
    }

    [Fact]
    public async Task Settlements_are_listed_newest_first_across_pages()
    {
        var world = await ExpensesSpace();
        var (member, other) = (world.Member, world.Other);
        var ids = new List<Guid>();
        foreach (var day in new[] { 0, -2, 0, -10, -2 })
        {
            var body = SettlementPayload(member.Id, other.Id, 100 + ids.Count);
            body["date"] = DaysFromToday(day);
            ids.Add((await CreatedBody(member, Url(world.SpaceId, "/settlements"), body)).GetProperty("id").GetGuid());
        }

        var expected = new[] { ids[2], ids[0], ids[4], ids[1], ids[3] };
        var seen = new List<Guid>();
        string? cursor = null;
        var pages = 0;
        do
        {
            var page = await GetOk(other, Url(world.SpaceId, "/settlements?limit=2" + (cursor is null ? "" : "&cursor=" + Uri.EscapeDataString(cursor))));
            seen.AddRange(page.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetGuid()));
            cursor = page.GetProperty("nextCursor").ValueKind == JsonValueKind.Null ? null : page.GetProperty("nextCursor").GetString();
            pages++;
        }
        while (cursor is not null && pages < 10);

        Assert.Equal(3, pages);
        Assert.Equal(expected, seen);
    }

    [Fact]
    public async Task Balances_report_every_member_per_currency_with_settle_up_suggestions()
    {
        var world = await ExpensesSpace();
        var (owner, admin, member, other) = (world.Owner, world.Admin, world.Member, world.Other);
        var empty = await Balances(member, world.SpaceId);
        Assert.Equal(0, empty.GetProperty("currencies").GetArrayLength());
        Assert.Equal(0, empty.GetProperty("me").GetArrayLength());

        await AddExpense(owner, world.SpaceId, Expense(owner.Id, EqualSplit(owner.Id, member.Id, other.Id), 9000));
        await AddExpense(member, world.SpaceId, Expense(member.Id, ExactSplit((owner.Id, 1000)), 1000, "USD", "Cab"));
        var yen = await AddExpense(other, world.SpaceId, Expense(other.Id, EqualSplit(owner.Id, member.Id, other.Id), 100, "JPY", "Snack"));
        var yenShare = yen.GetProperty("shares").EnumerateArray().ToDictionary(
            share => share.GetProperty("user").GetProperty("userId").GetGuid(), share => share.GetProperty("amountMinor").GetInt64());

        var balances = await Balances(admin, world.SpaceId);

        Assert.Equal(["EUR", "JPY", "USD"], balances.GetProperty("currencies").EnumerateArray().Select(entry => entry.GetProperty("currency").GetString()));
        foreach (var currency in new[] { "EUR", "JPY", "USD" })
        {
            Assert.Equal(0, TotalNet(balances, currency));
            var rows = CurrencyEntry(balances, currency).GetProperty("balances").EnumerateArray().ToList();
            Assert.Equal(4, rows.Count);
            Assert.Equal(rows.Select(row => row.GetProperty("netMinor").GetInt64()).Order(), rows.Select(row => row.GetProperty("netMinor").GetInt64()));
            Assert.All(rows, row => Assert.False(row.GetProperty("user").GetProperty("isFormerMember").GetBoolean()));
            Assert.All(rows, row => Assert.False(string.IsNullOrEmpty(row.GetProperty("user").GetProperty("displayName").GetString())));
            Assert.Equal(0, Net(balances, currency, admin.Id));
        }

        Assert.Equal(6000, Net(balances, "EUR", owner.Id));
        Assert.Equal(-3000, Net(balances, "EUR", member.Id));
        Assert.Equal(-3000, Net(balances, "EUR", other.Id));
        Assert.Equal(-1000, Net(balances, "USD", owner.Id));
        Assert.Equal(1000, Net(balances, "USD", member.Id));
        Assert.Equal(100 - yenShare[other.Id], Net(balances, "JPY", other.Id));
        Assert.Equal(-yenShare[owner.Id], Net(balances, "JPY", owner.Id));

        Assert.Equal(0, Mine(balances, "EUR"));
        Assert.Equal(0, Mine(balances, "USD"));
        var mine = (await Balances(owner, world.SpaceId)).GetProperty("me").EnumerateArray().ToDictionary(
            entry => entry.GetProperty("currency").GetString()!, entry => entry.GetProperty("netMinor").GetInt64());
        Assert.Equal(6000, mine["EUR"]);
        Assert.Equal(-1000, mine["USD"]);
        Assert.Equal(3, mine.Count);

        var eur = Suggestions(balances, "EUR");
        Assert.Equal(2, eur.Count);
        Assert.All(eur, transfer => Assert.Equal(owner.Id, transfer.To));
        Assert.Equal(new[] { member.Id, other.Id }.OrderBy(id => id.ToString(), StringComparer.Ordinal), eur.Select(transfer => transfer.From));
        Assert.All(eur, transfer => Assert.Equal(3000, transfer.Amount));
        Assert.Equal([(owner.Id, member.Id, 1000L)], Suggestions(balances, "USD"));

        var currencyOrder = CurrencyEntry(balances, "EUR").GetProperty("balances").EnumerateArray().First();
        Assert.Equal(-3000, currencyOrder.GetProperty("netMinor").GetInt64());
    }

    [Fact]
    public async Task Following_the_suggestions_settles_everyone_and_deleted_expenses_and_payments_are_ignored()
    {
        var world = await ExpensesSpace();
        var (owner, admin, member, other) = (world.Owner, world.Admin, world.Member, world.Other);
        await AddExpense(owner, world.SpaceId, Expense(owner.Id, EqualSplit(owner.Id, member.Id, other.Id, admin.Id), 10_001));
        await AddExpense(other, world.SpaceId, Expense(other.Id, PercentSplit((owner.Id, 1234), (member.Id, 3333), (other.Id, 5433)), 7777));
        await AddExpense(member, world.SpaceId, Expense(member.Id, ExactSplit((admin.Id, 20), (owner.Id, 30)), 50));
        var ghost = await AddExpenseId(admin, world.SpaceId, Expense(admin.Id, EqualSplit(owner.Id), 999_999));
        await owner.Client.DeleteAsync(Url(world.SpaceId, $"/expenses/{ghost}"));

        var balances = await Balances(owner, world.SpaceId);
        Assert.Equal(0, TotalNet(balances, "EUR"));
        var transfers = Suggestions(balances, "EUR");
        Assert.True(transfers.Count is > 0 and <= 3);

        var users = new[] { owner, admin, member, other }.ToDictionary(user => user.Id);
        foreach (var (from, to, amount) in transfers)
        {
            await AddSettlement(users[from], world.SpaceId, from, to, amount);
        }

        var settled = await Balances(owner, world.SpaceId);
        Assert.All(new[] { owner, admin, member, other }, user => Assert.Equal(0, Net(settled, "EUR", user.Id)));
        Assert.Empty(Suggestions(settled, "EUR"));
        Assert.Equal(0, Mine(settled, "EUR"));
        Assert.Equal(4, CurrencyEntry(settled, "EUR").GetProperty("balances").GetArrayLength());
    }

    [Fact]
    public async Task Balances_ordering_is_deterministic_for_equal_nets()
    {
        var world = await ExpensesSpace();
        var (owner, member, other, admin) = (world.Owner, world.Member, world.Other, world.Admin);
        await AddExpense(owner, world.SpaceId, Expense(owner.Id, ExactSplit((member.Id, 300), (other.Id, 300), (admin.Id, 300)), 900));

        var first = await Balances(owner, world.SpaceId);
        var second = await Balances(member, world.SpaceId);

        var order = CurrencyEntry(first, "EUR").GetProperty("balances").EnumerateArray().Select(row => row.GetProperty("user").GetProperty("userId").GetGuid()).ToList();
        Assert.Equal(order, CurrencyEntry(second, "EUR").GetProperty("balances").EnumerateArray().Select(row => row.GetProperty("user").GetProperty("userId").GetGuid()));
        var debtors = order.Take(3).ToList();
        Assert.Equal(debtors.OrderBy(id => id.ToString(), StringComparer.Ordinal), debtors);
        Assert.Equal(owner.Id, order[3]);
        var transfers = Suggestions(first, "EUR");
        Assert.Equal(debtors, transfers.Select(transfer => transfer.From));
    }
}
