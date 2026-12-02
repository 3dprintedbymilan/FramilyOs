using System.Text.Json;
using Framily.Api.Shared.Audit;
using Framily.Api.Shared.Notifications;
using Framily.Api.Shared.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Modules.Expenses;

public sealed record NewExpense(
    Guid SpaceId,
    Guid ActorId,
    Guid PaidById,
    string Description,
    long AmountMinor,
    string Currency,
    DateOnly Date,
    SplitType SplitType,
    IReadOnlyList<ShareAllocation> Shares);

public sealed class ExpenseWriter(
    FramilyDbContext db, IAuditLog audit, INotifier notifier, TimeProvider clock, ILogger<ExpenseWriter> logger)
{
    public async Task<Expense> CreateAsync(NewExpense request, CancellationToken cancellationToken)
    {
        var expense = new Expense
        {
            Id = Guid.NewGuid(),
            SpaceId = request.SpaceId,
            CreatedById = request.ActorId,
            PaidById = request.PaidById,
            Description = request.Description,
            AmountMinor = request.AmountMinor,
            Currency = request.Currency,
            Date = request.Date,
            SplitType = request.SplitType,
            CreatedAt = clock.GetUtcNow(),
        };
        expense.Shares.AddRange(request.Shares.Select(share => new ExpenseShare
        {
            Id = Guid.NewGuid(),
            ExpenseId = expense.Id,
            UserId = share.UserId,
            AmountMinor = share.AmountMinor,
            PercentBasisPoints = share.PercentBasisPoints,
        }));
        db.Expenses.Add(expense);
        await db.SaveChangesAsync(cancellationToken);

        await audit.RecordAsync(
            new AuditRecord(
                "expense.created",
                ActorUserId: request.ActorId,
                SpaceId: request.SpaceId,
                TargetType: "Expense",
                TargetId: expense.Id.ToString(),
                DetailsJson: JsonSerializer.Serialize(new { expense.Description, expense.AmountMinor, expense.Currency }, JsonSerializerOptions.Web)),
            cancellationToken);

        try
        {
            var spaceName = await db.Spaces.Where(space => space.Id == request.SpaceId).Select(space => space.Name).FirstAsync(cancellationToken);
            var addedBy = await db.Users.Where(user => user.Id == request.ActorId).Select(user => user.DisplayName).FirstAsync(cancellationToken);
            var recipients = expense.Shares.Select(share => share.UserId).OfType<Guid>().Where(user => user != request.ActorId).ToList();
            await notifier.NotifyAsync(
                recipients,
                ExpenseRules.Types.ExpenseAdded,
                new ExpenseNotificationPayload(expense.Id, expense.Description, expense.AmountMinor, expense.Currency, spaceName, addedBy),
                request.SpaceId,
                cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "Could not send expense notifications");
        }

        return expense;
    }
}
