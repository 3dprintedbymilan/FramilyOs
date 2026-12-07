using Framily.Api.Shared.Persistence;
using Framily.Api.Shared.Spaces;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Modules.Trips;

public sealed class TripsMemberRemoval(FramilyDbContext db) : ISpaceMemberRemovalHook
{
    public async Task OnMemberRemovedAsync(Guid spaceId, Guid userId, CancellationToken cancellationToken)
    {
        await db.TripParticipants
            .Where(participant => participant.UserId == userId
                && db.Trips.Any(trip => trip.Id == participant.TripId && trip.SpaceId == spaceId))
            .ExecuteDeleteAsync(cancellationToken);
        await db.RestaurantFavorites
            .Where(favorite => favorite.UserId == userId
                && db.Restaurants.Any(restaurant => restaurant.Id == favorite.RestaurantId && restaurant.SpaceId == spaceId))
            .ExecuteDeleteAsync(cancellationToken);
        await db.FestivalActWants
            .Where(want => want.UserId == userId
                && db.FestivalActs.Any(act => act.Id == want.ActId
                    && db.Festivals.Any(festival => festival.Id == act.FestivalId && festival.SpaceId == spaceId)))
            .ExecuteDeleteAsync(cancellationToken);
    }
}
