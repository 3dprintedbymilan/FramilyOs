using Framily.Api.Shared.Persistence;
using Framily.Api.Shared.Spaces;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Modules.Events;

public sealed class EventsMemberRemoval(FramilyDbContext db) : ISpaceMemberRemovalHook
{
    public async Task OnMemberRemovedAsync(Guid spaceId, Guid userId, CancellationToken cancellationToken)
    {
        await db.EventRsvps
            .Where(rsvp => rsvp.UserId == userId && db.Events.Any(item => item.Id == rsvp.EventId && item.SpaceId == spaceId))
            .ExecuteDeleteAsync(cancellationToken);
        await db.EventExclusions
            .Where(exclusion => exclusion.UserId == userId && db.Events.Any(item => item.Id == exclusion.EventId && item.SpaceId == spaceId))
            .ExecuteDeleteAsync(cancellationToken);
    }
}
