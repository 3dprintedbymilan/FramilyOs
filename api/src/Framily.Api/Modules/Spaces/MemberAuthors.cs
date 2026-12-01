using Framily.Api.Shared.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Modules.Spaces;

public sealed record MemberAuthor(Guid? UserId, string DisplayName, bool HasAvatar, bool IsFormerMember);

public sealed class MemberAuthors(FramilyDbContext db)
{
    public const string FormerMemberName = "Former member";

    public async Task<Func<Guid?, MemberAuthor>> ResolveAsync(Guid spaceId, IEnumerable<Guid?> userIds, CancellationToken cancellationToken)
    {
        var ids = userIds.Where(id => id is not null).Select(id => id!.Value).Distinct().ToList();
        var users = await db.Users
            .AsNoTracking()
            .Where(user => ids.Contains(user.Id))
            .Select(user => new { user.Id, user.DisplayName, HasAvatar = user.AvatarKey != null })
            .ToDictionaryAsync(user => user.Id, cancellationToken);
        var members = (await db.SpaceMembers
            .AsNoTracking()
            .Where(member => member.SpaceId == spaceId && ids.Contains(member.UserId))
            .Select(member => member.UserId)
            .ToListAsync(cancellationToken)).ToHashSet();

        return userId =>
        {
            if (userId is { } id && users.TryGetValue(id, out var user))
            {
                return new MemberAuthor(id, user.DisplayName, user.HasAvatar, !members.Contains(id));
            }

            return new MemberAuthor(null, FormerMemberName, false, true);
        };
    }
}
