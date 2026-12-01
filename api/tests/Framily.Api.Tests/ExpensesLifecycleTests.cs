using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Tests;

public sealed class ExpensesLifecycleTests : ExpensesTestBase
{
    private static async Task<string> DisplayName(TestUser user) =>
        (await user.Client.GetFromJsonAsync<JsonElement>("/api/accounts/me")).GetProperty("displayName").GetString()!;

    private static async Task Rename(TestUser user, string name)
    {
        var response = await user.Client.PutAsJsonAsync("/api/accounts/me", new { displayName = name, locale = "en" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Former_members_who_left_or_were_removed_keep_counting_in_balances()
    {
        var world = await ExpensesSpace();
        var (owner, admin, member, other) = (world.Owner, world.Admin, world.Member, world.Other);
        var id = await AddExpenseId(member, world.SpaceId, Expense(member.Id, EqualSplit(owner.Id, member.Id, other.Id), 3000));
        await AddSettlement(owner, world.SpaceId, owner.Id, member.Id, 400);

        Assert.Equal(HttpStatusCode.NoContent, (await member.Client.PostAsync(Url(world.SpaceId, "/leave"), null)).StatusCode);
        await RemoveFromSpace(owner, world.SpaceId, other);

        var balances = await Balances(owner, world.SpaceId);
        Assert.Equal(0, TotalNet(balances, "EUR"));
        var memberRow = FindBalance(balances, "EUR", member.Id)!.Value;
        Assert.Equal(1600, memberRow.GetProperty("netMinor").GetInt64());
        Assert.True(memberRow.GetProperty("user").GetProperty("isFormerMember").GetBoolean());
        Assert.False(string.IsNullOrEmpty(memberRow.GetProperty("user").GetProperty("displayName").GetString()));
        var otherRow = FindBalance(balances, "EUR", other.Id)!.Value;
        Assert.Equal(-1000, otherRow.GetProperty("netMinor").GetInt64());
        Assert.True(otherRow.GetProperty("user").GetProperty("isFormerMember").GetBoolean());
        Assert.Equal(-600, Net(balances, "EUR", owner.Id));
        Assert.False(FindBalance(balances, "EUR", owner.Id)!.Value.GetProperty("user").GetProperty("isFormerMember").GetBoolean());
        Assert.Equal(0, Net(balances, "EUR", admin.Id));
        Assert.Equal(4, CurrencyEntry(balances, "EUR").GetProperty("balances").GetArrayLength());
        Assert.Equal(-600, Mine(balances, "EUR"));
        Assert.Equal(2, Suggestions(balances, "EUR").Count);

        var expense = await GetOk(owner, Url(world.SpaceId, $"/expenses/{id}"));
        Assert.Equal(member.Id, expense.GetProperty("paidBy").GetProperty("userId").GetGuid());
        Assert.True(expense.GetProperty("paidBy").GetProperty("isFormerMember").GetBoolean());
        Assert.Equal(3, expense.GetProperty("shares").GetArrayLength());
        Assert.True(expense.GetProperty("canManage").GetBoolean());

        await AssertProblem(
            await owner.Client.PostAsJsonAsync(Url(world.SpaceId, "/settlements"), SettlementPayload(owner.Id, member.Id, 10)),
            HttpStatusCode.BadRequest, "invalid_participant", "toUserId");
        await AssertProblem(
            await admin.Client.PutAsJsonAsync(Url(world.SpaceId, $"/expenses/{id}"), Expense(member.Id, EqualSplit(owner.Id, member.Id, other.Id), 3000)),
            HttpStatusCode.BadRequest, "invalid_participant");

        var rewritten = await admin.Client.PutAsJsonAsync(Url(world.SpaceId, $"/expenses/{id}"), Expense(owner.Id, EqualSplit(owner.Id, admin.Id), 3000));
        Assert.Equal(HttpStatusCode.OK, rewritten.StatusCode);
        var after = await Balances(owner, world.SpaceId);
        Assert.Equal(0, TotalNet(after, "EUR"));
        Assert.Null(FindBalance(after, "EUR", other.Id));
        Assert.Equal(-400, Net(after, "EUR", member.Id));
        Assert.True(FindBalance(after, "EUR", member.Id)!.Value.GetProperty("user").GetProperty("isFormerMember").GetBoolean());
        Assert.Equal(1900, Net(after, "EUR", owner.Id));
        Assert.Equal(-1500, Net(after, "EUR", admin.Id));
    }

    [Fact]
    public async Task Deleting_an_account_anonymises_its_expenses_and_leaves_other_balances_unchanged()
    {
        var world = await ExpensesSpace();
        var (owner, admin, member, other) = (world.Owner, world.Admin, world.Member, world.Other);
        const string memberName = "Zed Quincy";
        await Rename(member, memberName);
        var expenseId = await AddExpenseId(member, world.SpaceId, Expense(member.Id, EqualSplit(owner.Id, member.Id, other.Id), 3000, description: "Pizza night"));
        var ownerExpense = await AddExpenseId(owner, world.SpaceId, Expense(owner.Id, EqualSplit(owner.Id, other.Id), 900, "EUR", "Parking"));
        var settlementId = (await AddSettlement(member, world.SpaceId, member.Id, owner.Id, 500)).GetProperty("id").GetGuid();
        var before = await Balances(owner, world.SpaceId);
        var ownerNet = Net(before, "EUR", owner.Id);
        var otherNet = Net(before, "EUR", other.Id);
        var memberNet = Net(before, "EUR", member.Id);

        var export = await GetOk(member, "/api/accounts/me/export");
        var exported = export.GetProperty("modules").GetProperty("Expenses");
        Assert.Equal(1, exported.GetProperty("expenses").GetArrayLength());
        Assert.Equal("Pizza night", exported.GetProperty("expenses")[0].GetProperty("description").GetString());
        Assert.True(exported.GetProperty("expenses")[0].GetProperty("paidByMe").GetBoolean());
        Assert.Equal(1, exported.GetProperty("shares").GetArrayLength());
        Assert.Equal(1000, exported.GetProperty("shares")[0].GetProperty("amountMinor").GetInt64());
        Assert.Equal(1, exported.GetProperty("settlements").GetArrayLength());
        Assert.Equal(500, exported.GetProperty("settlements")[0].GetProperty("amountMinor").GetInt64());

        var deleted = await member.Client.SendAsync(new HttpRequestMessage(HttpMethod.Delete, "/api/accounts/me") { Content = JsonContent.Create(new { password = StrongPassword }) });
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

        var expense = await WithDb(db => db.Expenses.AsNoTracking().Include(item => item.Shares).SingleAsync(item => item.Id == expenseId));
        Assert.Null(expense.PaidById);
        Assert.Null(expense.CreatedById);
        Assert.Equal("Pizza night", expense.Description);
        Assert.Equal(3, expense.Shares.Count);
        Assert.Equal(1, expense.Shares.Count(share => share.UserId is null));
        var settlement = await WithDb(db => db.Settlements.AsNoTracking().SingleAsync(item => item.Id == settlementId));
        Assert.Null(settlement.FromUserId);
        Assert.Null(settlement.CreatedById);
        Assert.Equal(owner.Id, settlement.ToUserId);
        var untouched = await WithDb(db => db.Expenses.AsNoTracking().SingleAsync(item => item.Id == ownerExpense));
        Assert.Equal(owner.Id, untouched.PaidById);

        var view = await GetOk(admin, Url(world.SpaceId, $"/expenses/{expenseId}"));
        foreach (var author in new[] { view.GetProperty("paidBy"), view.GetProperty("createdBy") })
        {
            Assert.Equal(JsonValueKind.Null, author.GetProperty("userId").ValueKind);
            Assert.Equal("Former member", author.GetProperty("displayName").GetString());
            Assert.True(author.GetProperty("isFormerMember").GetBoolean());
            Assert.False(author.GetProperty("hasAvatar").GetBoolean());
        }

        Assert.DoesNotContain(memberName, view.GetRawText());
        Assert.Equal(1, view.GetProperty("shares").EnumerateArray().Count(share => share.GetProperty("user").GetProperty("userId").ValueKind == JsonValueKind.Null));
        Assert.True(view.GetProperty("canManage").GetBoolean());
        Assert.False((await GetOk(other, Url(world.SpaceId, $"/expenses/{expenseId}"))).GetProperty("canManage").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden, (await other.Client.DeleteAsync(Url(world.SpaceId, $"/expenses/{expenseId}"))).StatusCode);

        var payments = await GetOk(owner, Url(world.SpaceId, "/settlements"));
        Assert.Equal(JsonValueKind.Null, payments.GetProperty("items")[0].GetProperty("from").GetProperty("userId").ValueKind);
        Assert.Equal("Former member", payments.GetProperty("items")[0].GetProperty("from").GetProperty("displayName").GetString());

        var after = await Balances(owner, world.SpaceId);
        Assert.Equal(ownerNet, Net(after, "EUR", owner.Id));
        Assert.Equal(otherNet, Net(after, "EUR", other.Id));
        Assert.Equal(0, TotalNet(after, "EUR"));
        var rows = CurrencyEntry(after, "EUR").GetProperty("balances").EnumerateArray().ToList();
        var anonymous = rows.Single(row => row.GetProperty("user").GetProperty("userId").ValueKind == JsonValueKind.Null);
        Assert.Equal(memberNet, anonymous.GetProperty("netMinor").GetInt64());
        Assert.Equal("Former member", anonymous.GetProperty("user").GetProperty("displayName").GetString());
        Assert.True(anonymous.GetProperty("user").GetProperty("isFormerMember").GetBoolean());
        Assert.All(CurrencyEntry(after, "EUR").GetProperty("settleUp").EnumerateArray(), transfer =>
        {
            Assert.NotEqual(JsonValueKind.Null, transfer.GetProperty("from").GetProperty("userId").ValueKind);
            Assert.NotEqual(JsonValueKind.Null, transfer.GetProperty("to").GetProperty("userId").ValueKind);
        });
    }

    [Fact]
    public async Task Expense_and_payment_notifications_go_to_the_right_people()
    {
        var world = await ExpensesSpace();
        var (owner, admin, member, other) = (world.Owner, world.Admin, world.Member, world.Other);
        await Rename(owner, "Olivia Owner");
        await Rename(member, "Mark Member");
        await Rename(other, "Olga Other");
        var id = await AddExpenseId(owner, world.SpaceId, Expense(owner.Id, EqualSplit(owner.Id, member.Id, other.Id), 4200, "USD", "Boat trip"));

        Assert.DoesNotContain(await NotificationRows(owner.Id, world.SpaceId), row => row.Type == "expense.added");
        Assert.DoesNotContain(await NotificationRows(admin.Id, world.SpaceId), row => row.Type == "expense.added");
        foreach (var user in new[] { member, other })
        {
            var rows = (await NotificationRows(user.Id, world.SpaceId)).Where(row => row.Type == "expense.added").ToList();
            var row = Assert.Single(rows);
            using var payload = JsonDocument.Parse(row.PayloadJson);
            Assert.Equal(id, payload.RootElement.GetProperty("expenseId").GetGuid());
            Assert.Equal("Boat trip", payload.RootElement.GetProperty("description").GetString());
            Assert.Equal(4200, payload.RootElement.GetProperty("amountMinor").GetInt64());
            Assert.Equal("USD", payload.RootElement.GetProperty("currency").GetString());
            Assert.Equal("Trip money", payload.RootElement.GetProperty("spaceName").GetString());
            Assert.Equal(await DisplayName(owner), payload.RootElement.GetProperty("addedBy").GetString());
        }

        var payer = await AddSettlement(member, world.SpaceId, member.Id, other.Id, 700);
        var received = (await NotificationRows(other.Id, world.SpaceId)).Where(row => row.Type == "settlement.recorded").ToList();
        var settlementRow = Assert.Single(received);
        using (var payload = JsonDocument.Parse(settlementRow.PayloadJson))
        {
            Assert.Equal(payer.GetProperty("id").GetGuid(), payload.RootElement.GetProperty("settlementId").GetGuid());
            Assert.Equal(700, payload.RootElement.GetProperty("amountMinor").GetInt64());
            Assert.Equal("EUR", payload.RootElement.GetProperty("currency").GetString());
            Assert.Equal("Trip money", payload.RootElement.GetProperty("spaceName").GetString());
            Assert.Equal(await DisplayName(member), payload.RootElement.GetProperty("fromName").GetString());
            Assert.Equal(await DisplayName(other), payload.RootElement.GetProperty("toName").GetString());
        }

        Assert.DoesNotContain(await NotificationRows(member.Id, world.SpaceId), row => row.Type == "settlement.recorded");

        await AddSettlement(admin, world.SpaceId, member.Id, other.Id, 100);
        Assert.Equal(1, (await NotificationRows(member.Id, world.SpaceId)).Count(row => row.Type == "settlement.recorded"));
        Assert.Equal(2, (await NotificationRows(other.Id, world.SpaceId)).Count(row => row.Type == "settlement.recorded"));
        Assert.DoesNotContain(await NotificationRows(admin.Id, world.SpaceId), row => row.Type == "settlement.recorded");

        await AddSettlement(other, world.SpaceId, member.Id, other.Id, 100);
        Assert.Equal(2, (await NotificationRows(member.Id, world.SpaceId)).Count(row => row.Type == "settlement.recorded"));
        Assert.Equal(2, (await NotificationRows(other.Id, world.SpaceId)).Count(row => row.Type == "settlement.recorded"));

        var before = (await NotificationRows(member.Id, world.SpaceId)).Count;
        await owner.Client.PutAsJsonAsync(Url(world.SpaceId, $"/expenses/{id}"), Expense(owner.Id, EqualSplit(owner.Id, member.Id), 10));
        Assert.Equal(before, (await NotificationRows(member.Id, world.SpaceId)).Count);
    }

    [Fact]
    public async Task Failing_to_notify_never_fails_the_request()
    {
        var world = await ExpensesSpace();
        await WithDb(async db =>
        {
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE notifications ADD CONSTRAINT block_expense_notifications CHECK (\"Type\" NOT LIKE 'expense.%' AND \"Type\" NOT LIKE 'settlement.%')");
            return 0;
        });

        var created = await AddExpense(world.Owner, world.SpaceId, Expense(world.Owner.Id, EqualSplit(world.Owner.Id, world.Member.Id)));
        await AddSettlement(world.Owner, world.SpaceId, world.Owner.Id, world.Member.Id, 10);

        Assert.Equal(HttpStatusCode.OK, (await world.Member.Client.GetAsync(Url(world.SpaceId, $"/expenses/{created.GetProperty("id").GetGuid()}"))).StatusCode);
        Assert.DoesNotContain(await NotificationRows(world.Member.Id, world.SpaceId), row => row.Type.StartsWith("expense.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Parallel_creates_keep_the_balances_consistent()
    {
        var world = await ExpensesSpace();
        var (owner, member, other) = (world.Owner, world.Member, world.Other);
        var senders = new[] { owner, member, other };

        var responses = await Task.WhenAll(Enumerable.Range(0, 30).Select(index =>
            senders[index % 3].Client.PostAsJsonAsync(Url(world.SpaceId, "/expenses"), Expense(owner.Id, EqualSplit(owner.Id, member.Id), 1000 + index))));
        Assert.All(responses, response => Assert.Equal(HttpStatusCode.Created, response.StatusCode));

        var total = Enumerable.Range(0, 30).Sum(index => 1000L + index);
        var balances = await Balances(other, world.SpaceId);
        Assert.Equal(0, TotalNet(balances, "EUR"));
        var memberShare = (await GetOk(owner, Url(world.SpaceId, "/expenses?limit=50"))).GetProperty("items").EnumerateArray()
            .Sum(item => item.GetProperty("shares").EnumerateArray().Where(share => share.GetProperty("user").GetProperty("userId").GetGuid() == member.Id).Sum(share => share.GetProperty("amountMinor").GetInt64()));
        Assert.Equal(-memberShare, Net(balances, "EUR", member.Id));
        Assert.Equal(memberShare, Net(balances, "EUR", owner.Id));
        Assert.True(memberShare > 0 && memberShare < total);

        var settlements = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ =>
            member.Client.PostAsJsonAsync(Url(world.SpaceId, "/settlements"), SettlementPayload(member.Id, owner.Id, 100))));
        Assert.All(settlements, response => Assert.Equal(HttpStatusCode.Created, response.StatusCode));
        var after = await Balances(owner, world.SpaceId);
        Assert.Equal(-memberShare + 1000, Net(after, "EUR", member.Id));
        Assert.Equal(0, TotalNet(after, "EUR"));
    }

    [Fact]
    public async Task Parallel_updates_of_one_expense_never_leave_inconsistent_shares()
    {
        var world = await ExpensesSpace();
        var (owner, member, other) = (world.Owner, world.Member, world.Other);
        var id = await AddExpenseId(owner, world.SpaceId, Expense(owner.Id, EqualSplit(owner.Id, member.Id, other.Id), 900));

        var responses = await Task.WhenAll(Enumerable.Range(1, 12).Select(index =>
            owner.Client.PutAsJsonAsync(
                Url(world.SpaceId, $"/expenses/{id}"),
                index % 2 == 0
                    ? Expense(owner.Id, EqualSplit(owner.Id, member.Id), 1000 + index)
                    : Expense(owner.Id, PercentSplit((owner.Id, 5000), (member.Id, 2500), (other.Id, 2500)), 1000 + index))));

        Assert.All(responses, response => Assert.True(response.StatusCode is HttpStatusCode.OK or HttpStatusCode.Conflict, $"answered {(int)response.StatusCode}"));
        Assert.Contains(responses, response => response.StatusCode == HttpStatusCode.OK);
        var final = await GetOk(owner, Url(world.SpaceId, $"/expenses/{id}"));
        var shares = final.GetProperty("shares").GetArrayLength();
        Assert.Equal(final.GetProperty("splitType").GetString() == "Equal" ? 2 : 3, shares);
        Assert.Equal(final.GetProperty("amountMinor").GetInt64(), ShareAmounts(final).Sum());
        Assert.Equal(shares, await WithDb(db => db.ExpenseShares.AsNoTracking().CountAsync(share => share.ExpenseId == id)));
        Assert.Equal(0, TotalNet(await Balances(owner, world.SpaceId), "EUR"));
    }
}
