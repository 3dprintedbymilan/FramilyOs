using Framily.Api.Shared.Notifications;
using Framily.Api.Shared.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Modules.Trips;

public sealed class TripNotifier(FramilyDbContext db, INotifier notifier, ILogger<TripNotifier> logger)
{
    public Task InvitedAsync(Trip trip, IReadOnlyCollection<Guid> recipients, Guid actorId, CancellationToken cancellationToken) =>
        SendAsync(trip, recipients.Where(user => user != actorId).ToList(), actorId, TripRules.Types.Invited, null, cancellationToken);

    public async Task UpdatedAsync(Trip trip, string change, Guid actorId, CancellationToken cancellationToken)
    {
        var recipients = await db.TripParticipants
            .AsNoTracking()
            .Where(participant => participant.TripId == trip.Id && participant.UserId != actorId)
            .Select(participant => participant.UserId)
            .ToListAsync(cancellationToken);
        await SendAsync(trip, recipients, actorId, TripRules.Types.Updated, change, cancellationToken);
    }

    private async Task SendAsync(Trip trip, List<Guid> recipients, Guid actorId, string type, string? change, CancellationToken cancellationToken)
    {
        if (recipients.Count == 0)
        {
            return;
        }

        try
        {
            var spaceName = await db.Spaces.AsNoTracking().Where(space => space.Id == trip.SpaceId).Select(space => space.Name).FirstAsync(cancellationToken);
            var by = await db.Users.AsNoTracking().Where(user => user.Id == actorId).Select(user => user.DisplayName).FirstAsync(cancellationToken);
            await notifier.NotifyAsync(
                recipients,
                type,
                new TripNotificationPayload(trip.SpaceId, spaceName, trip.Id, trip.Name, type == TripRules.Types.Invited ? null : by, change, InvitedBy: type == TripRules.Types.Invited ? by : null),
                trip.SpaceId,
                cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "Could not send trip notifications");
        }
    }
}
