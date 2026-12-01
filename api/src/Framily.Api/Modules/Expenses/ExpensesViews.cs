using System.Buffers.Text;
using System.Globalization;
using System.Text;
using Framily.Api.Modules.Spaces;
using Framily.Api.Shared.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Modules.Expenses;

public sealed record ParticipantRequest(Guid? UserId, int? PercentBasisPoints, long? AmountMinor);

public sealed record SplitRequest(string? Type, List<ParticipantRequest>? Participants);

public sealed record ExpenseRequest(
    string? Description,
    long? AmountMinor,
    string? Currency,
    string? Date,
    Guid? PaidByUserId,
    SplitRequest? Split);

public sealed record SettlementRequest(
    Guid? FromUserId,
    Guid? ToUserId,
    long? AmountMinor,
    string? Currency,
    string? Date,
    string? Note);

public sealed record ExpenseAuthor(Guid? UserId, string DisplayName, bool HasAvatar, bool IsFormerMember);

public sealed record ShareView(ExpenseAuthor User, long AmountMinor, int? PercentBasisPoints);

public sealed record ExpenseView(
    Guid Id,
    Guid SpaceId,
    string Description,
    long AmountMinor,
    string Currency,
    DateOnly Date,
    ExpenseAuthor PaidBy,
    string SplitType,
    IReadOnlyList<ShareView> Shares,
    ExpenseAuthor CreatedBy,
    DateTimeOffset CreatedAt,
    DateTimeOffset? UpdatedAt,
    bool CanManage);

public sealed record SettlementView(
    Guid Id,
    Guid SpaceId,
    ExpenseAuthor From,
    ExpenseAuthor To,
    long AmountMinor,
    string Currency,
    DateOnly Date,
    string? Note,
    ExpenseAuthor CreatedBy,
    DateTimeOffset CreatedAt,
    bool CanManage);

public sealed record BalanceView(ExpenseAuthor User, long NetMinor);

public sealed record TransferView(ExpenseAuthor From, ExpenseAuthor To, long AmountMinor);

public sealed record CurrencyBalancesView(string Currency, IReadOnlyList<BalanceView> Balances, IReadOnlyList<TransferView> SettleUp);

public sealed record MyBalanceView(string Currency, long NetMinor);

public sealed record BalancesView(IReadOnlyList<CurrencyBalancesView> Currencies, IReadOnlyList<MyBalanceView> Me);

public sealed record ExpensesPage<T>(IReadOnlyList<T> Items, string? NextCursor);

public sealed record ExpenseNotificationPayload(Guid ExpenseId, string Description, long AmountMinor, string Currency, string SpaceName, string AddedBy);

public sealed record SettlementNotificationPayload(Guid SettlementId, long AmountMinor, string Currency, string SpaceName, string FromName, string ToName);

public static class ExpenseCursor
{
    public static string Encode(DateOnly date, DateTimeOffset createdAt, Guid id) =>
        Base64Url.EncodeToString(Encoding.UTF8.GetBytes(
            string.Create(CultureInfo.InvariantCulture, $"{date.DayNumber}.{createdAt.UtcTicks}.{id:N}")));

    public static bool TryDecode(string? cursor, out DateOnly date, out DateTimeOffset createdAt, out Guid id)
    {
        date = default;
        createdAt = default;
        id = default;
        try
        {
            var parts = Encoding.UTF8.GetString(Base64Url.DecodeFromChars(cursor)).Split('.');
            if (parts.Length != 3
                || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var dayNumber)
                || !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
                || !Guid.TryParseExact(parts[2], "N", out id)
                || dayNumber > DateOnly.MaxValue.DayNumber
                || ticks > DateTime.MaxValue.Ticks)
            {
                return false;
            }

            date = DateOnly.FromDayNumber(dayNumber);
            createdAt = new DateTimeOffset(ticks, TimeSpan.Zero);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    public static int ClampLimit(int? limit) => Math.Clamp(limit ?? ExpenseRules.DefaultPageSize, 1, ExpenseRules.MaxPageSize);
}

public sealed class ExpenseViews(FramilyDbContext db)
{
    public async Task<Func<Guid?, ExpenseAuthor>> AuthorsAsync(Guid spaceId, IEnumerable<Guid?> userIds, CancellationToken cancellationToken)
    {
        var ids = userIds.Where(id => id is not null).Select(id => id!.Value).Distinct().ToList();
        var users = await db.Users
            .AsNoTracking()
            .Where(user => ids.Contains(user.Id))
            .Select(user => new { user.Id, user.DisplayName, HasAvatar = user.AvatarKey != null })
            .ToDictionaryAsync(user => user.Id, cancellationToken);
        var members = (await db.SpaceMembers
            .AsNoTracking()
            .Where(member => member.SpaceId == spaceId && ids.Contains(member.UserId))
            .Select(member => member.UserId)
            .ToListAsync(cancellationToken)).ToHashSet();

        return userId =>
        {
            if (userId is { } id && users.TryGetValue(id, out var user))
            {
                return new ExpenseAuthor(id, user.DisplayName, user.HasAvatar, !members.Contains(id));
            }

            return new ExpenseAuthor(null, ExpenseRules.FormerMemberName, false, true);
        };
    }

    public async Task<List<ExpenseView>> ExpensesAsync(IReadOnlyList<Expense> expenses, SpaceMembership membership, CancellationToken cancellationToken)
    {
        if (expenses.Count == 0)
        {
            return [];
        }

        var author = await AuthorsAsync(
            membership.SpaceId,
            expenses.SelectMany(expense => expense.Shares.Select(share => share.UserId).Append(expense.PaidById).Append(expense.CreatedById)),
            cancellationToken);

        return expenses.Select(expense => new ExpenseView(
            expense.Id,
            expense.SpaceId,
            expense.Description,
            expense.AmountMinor,
            expense.Currency,
            expense.Date,
            author(expense.PaidById),
            expense.SplitType.ToString(),
            expense.Shares
                .OrderBy(share => share.UserId is { } shareUser ? shareUser.ToString() : "~", StringComparer.Ordinal)
                .ThenBy(share => share.Id)
                .Select(share => new ShareView(author(share.UserId), share.AmountMinor, share.PercentBasisPoints))
                .ToList(),
            author(expense.CreatedById),
            expense.CreatedAt,
            expense.UpdatedAt,
            ExpenseAccess.CanManage(expense.CreatedById, membership))).ToList();
    }

    public async Task<ExpenseView> ExpenseAsync(Expense expense, SpaceMembership membership, CancellationToken cancellationToken) =>
        (await ExpensesAsync([expense], membership, cancellationToken))[0];

    public async Task<List<SettlementView>> SettlementsAsync(IReadOnlyList<Settlement> settlements, SpaceMembership membership, CancellationToken cancellationToken)
    {
        if (settlements.Count == 0)
        {
            return [];
        }

        var author = await AuthorsAsync(
            membership.SpaceId,
            settlements.SelectMany(settlement => new[] { settlement.FromUserId, settlement.ToUserId, settlement.CreatedById }),
            cancellationToken);

        return settlements.Select(settlement => new SettlementView(
            settlement.Id,
            settlement.SpaceId,
            author(settlement.FromUserId),
            author(settlement.ToUserId),
            settlement.AmountMinor,
            settlement.Currency,
            settlement.Date,
            settlement.Note,
            author(settlement.CreatedById),
            settlement.CreatedAt,
            ExpenseAccess.CanManage(settlement.CreatedById, membership))).ToList();
    }

    public async Task<SettlementView> SettlementAsync(Settlement settlement, SpaceMembership membership, CancellationToken cancellationToken) =>
        (await SettlementsAsync([settlement], membership, cancellationToken))[0];

    public async Task<BalancesView> BalancesAsync(SpaceMembership membership, CancellationToken cancellationToken)
    {
        var spaceId = membership.SpaceId;
        var paid = await db.Expenses
            .AsNoTracking()
            .Where(expense => expense.SpaceId == spaceId && expense.DeletedAt == null)
            .GroupBy(expense => new { expense.Currency, expense.PaidById })
            .Select(group => new { group.Key.Currency, User = group.Key.PaidById, Total = group.Sum(expense => expense.AmountMinor) })
            .ToListAsync(cancellationToken);
        var owed = await (
                from share in db.ExpenseShares.AsNoTracking()
                join expense in db.Expenses.AsNoTracking() on share.ExpenseId equals expense.Id
                where expense.SpaceId == spaceId && expense.DeletedAt == null
                group share by new { expense.Currency, share.UserId } into grouped
                select new { grouped.Key.Currency, User = grouped.Key.UserId, Total = grouped.Sum(share => share.AmountMinor) })
            .ToListAsync(cancellationToken);
        var sent = await db.Settlements
            .AsNoTracking()
            .Where(settlement => settlement.SpaceId == spaceId && settlement.DeletedAt == null)
            .GroupBy(settlement => new { settlement.Currency, settlement.FromUserId })
            .Select(group => new { group.Key.Currency, User = group.Key.FromUserId, Total = group.Sum(settlement => settlement.AmountMinor) })
            .ToListAsync(cancellationToken);
        var received = await db.Settlements
            .AsNoTracking()
            .Where(settlement => settlement.SpaceId == spaceId && settlement.DeletedAt == null)
            .GroupBy(settlement => new { settlement.Currency, settlement.ToUserId })
            .Select(group => new { group.Key.Currency, User = group.Key.ToUserId, Total = group.Sum(settlement => settlement.AmountMinor) })
            .ToListAsync(cancellationToken);

        var entries = paid.Select(row => new LedgerEntry(row.Currency, row.User ?? Guid.Empty, row.Total))
            .Concat(owed.Select(row => new LedgerEntry(row.Currency, row.User ?? Guid.Empty, -row.Total)))
            .Concat(sent.Select(row => new LedgerEntry(row.Currency, row.User ?? Guid.Empty, row.Total)))
            .Concat(received.Select(row => new LedgerEntry(row.Currency, row.User ?? Guid.Empty, -row.Total)));
        var nets = BalanceCalculator.Net(entries);

        var memberIds = await db.SpaceMembers
            .AsNoTracking()
            .Where(member => member.SpaceId == spaceId)
            .Select(member => member.UserId)
            .ToListAsync(cancellationToken);
        var author = await AuthorsAsync(
            spaceId,
            nets.Values.SelectMany(currency => currency.Keys).Concat(memberIds).Select(id => id == Guid.Empty ? (Guid?)null : id),
            cancellationToken);

        var currencies = new List<CurrencyBalancesView>();
        var me = new List<MyBalanceView>();
        foreach (var currency in nets.Keys.OrderBy(code => code, StringComparer.Ordinal))
        {
            var net = nets[currency];
            var rows = memberIds.ToDictionary(id => id, id => net.GetValueOrDefault(id));
            foreach (var (user, value) in net)
            {
                if (value != 0)
                {
                    rows[user] = value;
                }
            }

            var balances = rows
                .OrderBy(pair => pair.Value)
                .ThenBy(pair => pair.Key, ExpenseOrdering.Users)
                .Select(pair => new BalanceView(author(pair.Key == Guid.Empty ? null : pair.Key), pair.Value))
                .ToList();
            var transfers = BalanceCalculator.SettleUp(rows.Where(pair => pair.Key != Guid.Empty).ToDictionary())
                .Select(transfer => new TransferView(author(transfer.From), author(transfer.To), transfer.AmountMinor))
                .ToList();
            currencies.Add(new CurrencyBalancesView(currency, balances, transfers));
            me.Add(new MyBalanceView(currency, net.GetValueOrDefault(membership.UserId)));
        }

        return new BalancesView(currencies, me);
    }
}

public static class ExpenseAccess
{
    public static bool CanManage(Guid? createdById, SpaceMembership membership) =>
        (createdById is not null && createdById == membership.UserId) || membership.Role >= SpaceRole.Admin;
}
