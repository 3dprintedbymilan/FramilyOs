using Framily.Api.Modules.Accounts;
using Framily.Api.Shared.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Modules.Spaces;

public sealed class SpacesPersonalData(FramilyDbContext db) : IPersonalDataSource
{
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
}
