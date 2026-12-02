using Framily.Api.Modules.Accounts;
using Framily.Api.Shared.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Modules.Lists;

public sealed class ListsPersonalData(FramilyDbContext db) : IPersonalDataSource
{
    public string Name => "Lists";

    public async Task<object?> ExportAsync(Guid userId, CancellationToken cancellationToken)
    {
        var lists = await db.Lists
            .AsNoTracking()
            .Where(list => list.DeletedAt == null && (list.CreatedById == userId || list.WishlistOwnerId == userId))
            .OrderBy(list => list.CreatedAt)
            .Select(list => new
            {
                list.Id,
                list.SpaceId,
                list.Title,
                list.Description,
                Kind = list.Kind.ToString(),
                OwnedByMe = list.WishlistOwnerId == userId,
                CreatedByMe = list.CreatedById == userId,
                list.CreatedAt,
                list.ArchivedAt,
            })
            .ToListAsync(cancellationToken);
        var items = await (
                from item in db.ListItems.AsNoTracking()
                join list in db.Lists.AsNoTracking() on item.ListId equals list.Id
                where list.DeletedAt == null && (item.CreatedById == userId || list.WishlistOwnerId == userId || item.AssigneeId == userId)
                orderby list.CreatedAt, item.Position
                select new
                {
                    item.Id,
                    ListId = list.Id,
                    list.SpaceId,
                    item.Text,
                    item.Note,
                    item.Url,
                    item.PriceCents,
                    item.Currency,
                    item.Done,
                    item.DoneAt,
                    item.DueDate,
                    CreatedByMe = item.CreatedById == userId,
                    AssignedToMe = item.AssigneeId == userId,
                    item.CreatedAt,
                })
            .ToListAsync(cancellationToken);
        var reservations = await (
                from reservation in db.ListReservations.AsNoTracking()
                join item in db.ListItems.AsNoTracking() on reservation.ItemId equals item.Id
                join list in db.Lists.AsNoTracking() on item.ListId equals list.Id
                where reservation.UserId == userId && list.DeletedAt == null
                orderby reservation.CreatedAt
                select new { ItemId = item.Id, ListId = list.Id, list.SpaceId, ItemText = item.Text, ReservedAt = reservation.CreatedAt })
            .ToListAsync(cancellationToken);
        return new { Lists = lists, Items = items, Reservations = reservations };
    }

    public async Task DeleteAsync(Guid userId, CancellationToken cancellationToken)
    {
        await db.ListReservations.Where(reservation => reservation.UserId == userId).ExecuteDeleteAsync(cancellationToken);
        await db.Lists.Where(list => list.WishlistOwnerId == userId).ExecuteDeleteAsync(cancellationToken);
        await db.ListItems.Where(item => item.AssigneeId == userId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.AssigneeId, (Guid?)null), cancellationToken);
        await db.ListItems.Where(item => item.DoneById == userId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.DoneById, (Guid?)null), cancellationToken);
        await db.ListItems.Where(item => item.CreatedById == userId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.CreatedById, (Guid?)null), cancellationToken);
        await db.Lists.Where(list => list.CreatedById == userId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(list => list.CreatedById, (Guid?)null), cancellationToken);
    }
}
