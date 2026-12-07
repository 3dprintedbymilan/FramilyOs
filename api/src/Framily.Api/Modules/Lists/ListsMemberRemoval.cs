using Framily.Api.Shared.Persistence;
using Framily.Api.Shared.Spaces;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Modules.Lists;

public sealed class ListsMemberRemoval(FramilyDbContext db, TimeProvider clock) : ISpaceMemberRemovalHook
{
    public async Task OnMemberRemovedAsync(Guid spaceId, Guid userId, CancellationToken cancellationToken)
    {
        await db.ListReservations
            .Where(reservation => reservation.UserId == userId
                && db.ListItems.Any(item => item.Id == reservation.ItemId
                    && db.Lists.Any(list => list.Id == item.ListId && list.SpaceId == spaceId)))
            .ExecuteDeleteAsync(cancellationToken);

        var now = clock.GetUtcNow();
        await db.Lists
            .Where(list => list.SpaceId == spaceId && list.WishlistOwnerId == userId && list.ArchivedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(list => list.ArchivedAt, now), cancellationToken);
    }
}
