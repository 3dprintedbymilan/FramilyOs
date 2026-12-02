using Framily.Api.Modules.Accounts;
using Framily.Api.Shared.Notifications;
using Framily.Api.Shared.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Modules.Spaces;

public sealed record SpaceEndedPayload(Guid SpaceId, string SpaceName);

public sealed class SpacesPersonalData(FramilyDbContext db, INotifier notifier, TimeProvider clock) : IPersonalDataSource
{
    public const string CoupleEndedType = Couple.CoupleRules.Types.Ended;

    public string Name => "Spaces";

    public async Task<object?> ExportAsync(Guid userId, CancellationToken cancellationToken) =>
        await db.SpaceMembers
            .Where(member => member.UserId == userId)
            .Join(db.Spaces, member => member.SpaceId, space => space.Id, (member, space) => new
            {
                SpaceId = space.Id,
                SpaceName = space.Name,
                Type = space.Type.ToString(),
                Role = member.Role.ToString(),
                member.JoinedAt,
            })
            .ToListAsync(cancellationToken);

    public async Task DeleteAsync(Guid userId, CancellationToken cancellationToken)
    {
        await ArchiveCoupleSpacesAsync(userId, cancellationToken);

        var owned = await db.SpaceMembers
            .Where(member => member.UserId == userId && member.Role == SpaceRole.Owner)
            .Select(member => member.SpaceId)
            .ToListAsync(cancellationToken);
        foreach (var spaceId in owned)
        {
            var successor = await db.SpaceMembers
                .Where(member => member.SpaceId == spaceId && member.UserId != userId)
                .OrderByDescending(member => member.Role == SpaceRole.Admin)
                .ThenBy(member => member.JoinedAt)
                .FirstOrDefaultAsync(cancellationToken);
            if (successor is null)
            {
                await db.Spaces.Where(space => space.Id == spaceId).ExecuteDeleteAsync(cancellationToken);
            }
            else
            {
                successor.Role = SpaceRole.Owner;
                await db.SaveChangesAsync(cancellationToken);
            }
        }

        await db.SpaceMembers.Where(member => member.UserId == userId).ExecuteDeleteAsync(cancellationToken);
    }

    private async Task ArchiveCoupleSpacesAsync(Guid userId, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var shared = await db.SpaceMembers
            .AsNoTracking()
            .Where(member => member.UserId == userId)
            .Join(db.Spaces, member => member.SpaceId, space => space.Id, (member, space) => space)
            .Where(space => space.Type == SpaceType.Couple && space.ArchivedAt == null
                && db.SpaceMembers.Any(other => other.SpaceId == space.Id && other.UserId != userId))
            .Select(space => new { space.Id, space.Name })
            .ToListAsync(cancellationToken);
        foreach (var space in shared)
        {
            await db.Spaces.Where(candidate => candidate.Id == space.Id)
                .ExecuteUpdateAsync(setters => setters.SetProperty(candidate => candidate.ArchivedAt, now), cancellationToken);
            var partners = await db.SpaceMembers
                .AsNoTracking()
                .Where(member => member.SpaceId == space.Id && member.UserId != userId)
                .Select(member => member.UserId)
                .ToListAsync(cancellationToken);
            await notifier.NotifyAsync(partners, CoupleEndedType, new SpaceEndedPayload(space.Id, space.Name), space.Id, cancellationToken);
        }
    }
}
