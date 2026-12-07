using System.Text.Json.Serialization;
using Framily.Api.Modules.Spaces;
using Framily.Api.Shared.Persistence;
using Framily.Api.Shared.Web;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Modules.Lists;

public sealed record ListRequest(string? Title, string? Description, string? Kind, Guid? WishlistOwnerUserId);

public sealed record ListUpdateRequest(string? Title, string? Description);

public sealed record ListItemRequest(
    string? Text, string? Note, string? Url, long? PriceCents, string? Currency, Guid? AssigneeUserId, string? DueDate);

public sealed record ListItemDoneRequest(bool? Done);

public sealed record ListReorderRequest(List<string?>? ItemIds);

public sealed record ListView(
    Guid Id,
    Guid SpaceId,
    string Title,
    string? Description,
    string Kind,
    int ItemCount,
    int DoneCount,
    string Currency,
    bool OwnerOnlyView,
    MemberAuthor? WishlistOwner,
    MemberAuthor CreatedBy,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? ArchivedAt,
    bool CanManage,
    Guid? TripId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ListItemView>? Items = null);

public sealed record ListItemView(
    Guid Id,
    Guid ListId,
    string Text,
    string? Note,
    string? Url,
    long? PriceCents,
    string? Currency,
    bool Done,
    DateTimeOffset? DoneAt,
    MemberAuthor? DoneBy,
    int Position,
    MemberAuthor? Assignee,
    DateOnly? DueDate,
    MemberAuthor? ReservedBy,
    bool ReservedByMe,
    MemberAuthor CreatedBy,
    DateTimeOffset CreatedAt,
    bool CanManage);

public sealed record ListNotificationPayload(Guid SpaceId, string SpaceName, Guid ListId, string ListTitle, string ItemText, string By);

public static class ListCursor
{
    public static string Encode(DateTimeOffset createdAt, Guid id) => KeysetCursor.Encode($"{createdAt.UtcTicks}.{id:N}");

    public static bool TryDecode(string? cursor, out DateTimeOffset createdAt, out Guid id)
    {
        createdAt = default;
        id = default;
        var parts = KeysetCursor.Split(cursor, 2);
        return parts is not null && KeysetCursor.TryTicks(parts[0], out createdAt) && Guid.TryParseExact(parts[1], "N", out id);
    }
}

public static class ListAccess
{
    public static bool IsWishlist(SharedList list) => list.Kind == ListKind.Wishlist;

    public static bool IsWishlistOwner(SharedList list, Guid userId) => IsWishlist(list) && list.WishlistOwnerId == userId;

    public static bool CanManageList(SharedList list, SpaceMembership membership) =>
        (list.CreatedById is not null && list.CreatedById == membership.UserId)
        || (list.WishlistOwnerId is not null && list.WishlistOwnerId == membership.UserId)
        || membership.Role >= SpaceRole.Admin;

    public static bool CanManageItem(SharedList list, SharedListItem item, SpaceMembership membership) =>
        (item.CreatedById is not null && item.CreatedById == membership.UserId) || CanManageList(list, membership);
}

public sealed class ListViews(FramilyDbContext db, MemberAuthors authors)
{
    public async Task<List<ListView>> ListsAsync(IReadOnlyList<SharedList> lists, SpaceMembership membership, CancellationToken cancellationToken) =>
        await BuildAsync(lists, null, membership, cancellationToken);

    public async Task<ListView> ListAsync(SharedList list, SpaceMembership membership, CancellationToken cancellationToken) =>
        (await BuildAsync([list], null, membership, cancellationToken))[0];

    public async Task<ListView> DetailAsync(SharedList list, SpaceMembership membership, CancellationToken cancellationToken)
    {
        var items = await db.ListItems
            .AsNoTracking()
            .Where(item => item.ListId == list.Id)
            .OrderBy(item => item.Position)
            .ThenBy(item => item.Id)
            .ToListAsync(cancellationToken);
        var views = await ItemsAsync(list, items, membership, cancellationToken);
        return (await BuildAsync([list], views, membership, cancellationToken))[0];
    }

    public async Task<ListItemView> ItemAsync(SharedList list, SharedListItem item, SpaceMembership membership, CancellationToken cancellationToken) =>
        (await ItemsAsync(list, [item], membership, cancellationToken))[0];

    public async Task<List<ListItemView>> ItemsAsync(
        SharedList list, IReadOnlyList<SharedListItem> items, SpaceMembership membership, CancellationToken cancellationToken)
    {
        if (items.Count == 0)
        {
            return [];
        }

        var me = membership.UserId;
        var reservations = new Dictionary<Guid, Guid>();
        if (ListAccess.IsWishlist(list) && !ListAccess.IsWishlistOwner(list, me))
        {
            var ids = items.Select(item => item.Id).ToList();
            reservations = await db.ListReservations
                .AsNoTracking()
                .Where(reservation => ids.Contains(reservation.ItemId))
                .ToDictionaryAsync(reservation => reservation.ItemId, reservation => reservation.UserId, cancellationToken);
        }

        var author = await authors.ResolveAsync(
            list.SpaceId,
            items.SelectMany(item => new[] { item.CreatedById, item.DoneById, item.AssigneeId }).Concat(reservations.Values.Select(id => (Guid?)id)),
            cancellationToken);

        return items.Select(item =>
        {
            var reserved = reservations.TryGetValue(item.Id, out var reserver);
            return new ListItemView(
                item.Id,
                item.ListId,
                item.Text,
                item.Note,
                item.Url,
                item.PriceCents,
                item.Currency,
                item.Done,
                item.DoneAt,
                item.Done ? author(item.DoneById) : null,
                item.Position,
                item.AssigneeId is null ? null : author(item.AssigneeId),
                item.DueDate,
                reserved ? author(reserver) : null,
                reserved && reserver == me,
                author(item.CreatedById),
                item.CreatedAt,
                ListAccess.CanManageItem(list, item, membership));
        }).ToList();
    }

    private async Task<List<ListView>> BuildAsync(
        IReadOnlyList<SharedList> lists, IReadOnlyList<ListItemView>? items, SpaceMembership membership, CancellationToken cancellationToken)
    {
        if (lists.Count == 0)
        {
            return [];
        }

        var ids = lists.Select(list => list.Id).ToList();
        var counts = await db.ListItems
            .AsNoTracking()
            .Where(item => ids.Contains(item.ListId))
            .GroupBy(item => item.ListId)
            .Select(group => new { ListId = group.Key, Total = group.Count(), Done = group.Count(item => item.Done) })
            .ToDictionaryAsync(row => row.ListId, cancellationToken);
        var author = await authors.ResolveAsync(
            membership.SpaceId,
            lists.SelectMany(list => new[] { list.CreatedById, list.WishlistOwnerId }),
            cancellationToken);

        return lists.Select(list =>
        {
            counts.TryGetValue(list.Id, out var count);
            return new ListView(
                list.Id,
                list.SpaceId,
                list.Title,
                list.Description,
                list.Kind.ToString(),
                count?.Total ?? 0,
                count?.Done ?? 0,
                ListRules.DefaultCurrency,
                ListAccess.IsWishlistOwner(list, membership.UserId),
                ListAccess.IsWishlist(list) ? author(list.WishlistOwnerId) : null,
                author(list.CreatedById),
                list.CreatedAt,
                list.UpdatedAt,
                list.ArchivedAt,
                ListAccess.CanManageList(list, membership),
                list.TripId,
                items);
        }).ToList();
    }
}
