using Framily.Api.Modules.Accounts;
using Framily.Api.Shared.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Modules.Expenses;

public sealed class ExpensesPersonalData(FramilyDbContext db) : IPersonalDataSource
{
    public string Name => "Expenses";

    public async Task<object?> ExportAsync(Guid userId, CancellationToken cancellationToken)
    {
        var expenses = await db.Expenses
            .AsNoTracking()
            .Where(expense => expense.DeletedAt == null && (expense.CreatedById == userId || expense.PaidById == userId))
            .OrderBy(expense => expense.Date)
            .ThenBy(expense => expense.CreatedAt)
            .Select(expense => new
            {
                expense.Id,
                expense.SpaceId,
                expense.Description,
                expense.AmountMinor,
                expense.Currency,
                expense.Date,
                SplitType = expense.SplitType.ToString(),
                PaidByMe = expense.PaidById == userId,
                CreatedByMe = expense.CreatedById == userId,
                expense.CreatedAt,
            })
            .ToListAsync(cancellationToken);
        var shares = await (
                from share in db.ExpenseShares.AsNoTracking()
                join expense in db.Expenses.AsNoTracking() on share.ExpenseId equals expense.Id
                where share.UserId == userId && expense.DeletedAt == null
                orderby expense.Date, expense.CreatedAt
                select new { ExpenseId = expense.Id, expense.SpaceId, expense.Currency, share.AmountMinor, share.PercentBasisPoints })
            .ToListAsync(cancellationToken);
        var settlements = await db.Settlements
            .AsNoTracking()
            .Where(settlement => settlement.DeletedAt == null
                && (settlement.FromUserId == userId || settlement.ToUserId == userId || settlement.CreatedById == userId))
            .OrderBy(settlement => settlement.Date)
            .ThenBy(settlement => settlement.CreatedAt)
            .Select(settlement => new
            {
                settlement.Id,
                settlement.SpaceId,
                settlement.AmountMinor,
                settlement.Currency,
                settlement.Date,
                settlement.Note,
                PaidByMe = settlement.FromUserId == userId,
                ReceivedByMe = settlement.ToUserId == userId,
                CreatedByMe = settlement.CreatedById == userId,
                settlement.CreatedAt,
            })
            .ToListAsync(cancellationToken);
        return new { Expenses = expenses, Shares = shares, Settlements = settlements };
    }

    public async Task DeleteAsync(Guid userId, CancellationToken cancellationToken)
    {
        await db.ExpenseShares.Where(share => share.UserId == userId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(share => share.UserId, (Guid?)null), cancellationToken);
        await db.Expenses.Where(expense => expense.PaidById == userId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(expense => expense.PaidById, (Guid?)null), cancellationToken);
        await db.Expenses.Where(expense => expense.CreatedById == userId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(expense => expense.CreatedById, (Guid?)null), cancellationToken);
        await db.Settlements.Where(settlement => settlement.FromUserId == userId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(settlement => settlement.FromUserId, (Guid?)null), cancellationToken);
        await db.Settlements.Where(settlement => settlement.ToUserId == userId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(settlement => settlement.ToUserId, (Guid?)null), cancellationToken);
        await db.Settlements.Where(settlement => settlement.CreatedById == userId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(settlement => settlement.CreatedById, (Guid?)null), cancellationToken);
    }
}
