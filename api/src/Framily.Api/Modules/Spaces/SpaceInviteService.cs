using System.Security.Cryptography;
using System.Text;
using Framily.Api.Shared.Audit;
using Framily.Api.Shared.Notifications;
using Framily.Api.Shared.Persistence;
using Framily.Api.Shared.Spaces;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Modules.Spaces;

public enum JoinOutcome
{
    Joined,
    AlreadyMember,
    Invalid,
    Full,
    AlreadyInCouple,
}

public sealed record JoinResult(JoinOutcome Outcome, Guid SpaceId = default);

public sealed record CreatedSpaceInvite(Guid Id, string Code, DateTimeOffset ExpiresAt, int MaxUses);

public sealed record MemberJoinedNotificationPayload(string SpaceName, string MemberName);

public sealed class SpaceInviteService(FramilyDbContext db, IAuditLog audit, INotifier notifier, TimeProvider clock, ILogger<SpaceInviteService> logger) : ISpaceInviteRegistration
{
    public const string MemberRemovedAction = "space.member_removed";

    public static string Hash(string code) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(code.Trim()))).ToLowerInvariant();

    public async Task<CreatedSpaceInvite> CreateAsync(Guid spaceId, Guid userId, int maxUses, int expiresInDays, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var code = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(18));
        var invite = new SpaceInvite
        {
            Id = Guid.NewGuid(),
            SpaceId = spaceId,
            CodeHash = Hash(code),
            CreatedByUserId = userId,
            CreatedAt = now,
            ExpiresAt = now.AddDays(expiresInDays),
            MaxUses = maxUses,
        };
        db.SpaceInvites.Add(invite);
        await db.SaveChangesAsync(cancellationToken);
        return new CreatedSpaceInvite(invite.Id, code, invite.ExpiresAt, invite.MaxUses);
    }

    public async Task<bool> IsUsableAsync(string? code, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return false;
        }

        var hash = Hash(code);
        var now = clock.GetUtcNow();
        return await db.SpaceInvites.AnyAsync(
            invite => invite.CodeHash == hash && invite.RevokedAt == null && invite.ExpiresAt > now && invite.UsedCount < invite.MaxUses,
            cancellationToken);
    }

    public async Task<Guid?> TryJoinNewUserAsync(string code, Guid userId, CancellationToken cancellationToken)
    {
        var result = await JoinAsync(code, userId, cancellationToken);
        return result.Outcome is JoinOutcome.Joined or JoinOutcome.AlreadyMember ? result.SpaceId : null;
    }

    public async Task<JoinResult> JoinAsync(string? code, Guid userId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return new JoinResult(JoinOutcome.Invalid);
        }

        var hash = Hash(code);
        var now = clock.GetUtcNow();
        var invite = await db.SpaceInvites
            .AsNoTracking()
            .Where(candidate => candidate.CodeHash == hash)
            .Select(candidate => new
            {
                candidate.SpaceId,
                candidate.CreatedAt,
                Usable =candidate.RevokedAt == null && candidate.ExpiresAt > now && candidate.UsedCount < candidate.MaxUses,
            })
            .FirstOrDefaultAsync(cancellationToken);
        if (invite is null)
        {
            return new JoinResult(JoinOutcome.Invalid);
        }

        if (await db.SpaceMembers.AnyAsync(member => member.SpaceId == invite.SpaceId && member.UserId == userId, cancellationToken))
        {
            return new JoinResult(JoinOutcome.AlreadyMember, invite.SpaceId);
        }

        if (!invite.Usable || await WasRemovedSinceAsync(invite.SpaceId, userId, invite.CreatedAt, cancellationToken))
        {
            return new JoinResult(JoinOutcome.Invalid);
        }

        var ownsTransaction = db.Database.CurrentTransaction is null;
        var transaction = ownsTransaction ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        try
        {
            var result = await JoinInTransactionAsync(hash, invite.SpaceId, userId, now, cancellationToken);
            if (result.Outcome != JoinOutcome.Joined)
            {
                if (transaction is not null)
                {
                    await transaction.RollbackAsync(cancellationToken);
                }

                return result;
            }

            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken);
            }

            await NotifyAdminsAsync(result.SpaceId, userId, cancellationToken);
            return result;
        }
        finally
        {
            if (transaction is not null)
            {
                await transaction.DisposeAsync();
            }
        }
    }

    private Task<bool> WasRemovedSinceAsync(Guid spaceId, Guid userId, DateTimeOffset invitedAt, CancellationToken cancellationToken)
    {
        var target = userId.ToString();
        return db.AuditEntries.AnyAsync(
            entry => entry.Action == MemberRemovedAction && entry.SpaceId == spaceId && entry.TargetId == target && entry.OccurredAt >= invitedAt,
            cancellationToken);
    }

    private async Task NotifyAdminsAsync(Guid spaceId, Guid joinedUserId, CancellationToken cancellationToken)
    {
        try
        {
            var spaceName = await db.Spaces.AsNoTracking().Where(space => space.Id == spaceId).Select(space => space.Name).FirstAsync(cancellationToken);
            var memberName = await db.Users.AsNoTracking().Where(user => user.Id == joinedUserId).Select(user => user.DisplayName).FirstAsync(cancellationToken);
            var recipients = await db.SpaceMembers
                .AsNoTracking()
                .Where(member => member.SpaceId == spaceId && member.UserId != joinedUserId && (member.Role == SpaceRole.Admin || member.Role == SpaceRole.Owner))
                .Select(member => member.UserId)
                .ToListAsync(cancellationToken);
            await notifier.NotifyAsync(recipients, NotificationTypes.SpaceMemberJoined, new MemberJoinedNotificationPayload(spaceName, memberName), spaceId, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "Could not notify the admins of space {SpaceId} about a new member", spaceId);
        }
    }

    private async Task<JoinResult> JoinInTransactionAsync(string hash, Guid spaceId, Guid userId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"""SELECT 1 FROM spaces WHERE "Id" = {spaceId} FOR UPDATE""", cancellationToken);

        var found = await db.Spaces.AsNoTracking().Where(space => space.Id == spaceId).Select(space => new { space.Type, Archived = space.ArchivedAt != null }).FirstOrDefaultAsync(cancellationToken);
        if (found is null || found.Archived)
        {
            return new JoinResult(JoinOutcome.Invalid);
        }

        if (await db.SpaceMembers.AnyAsync(member => member.SpaceId == spaceId && member.UserId == userId, cancellationToken))
        {
            return new JoinResult(JoinOutcome.AlreadyMember, spaceId);
        }

        if (SpaceRules.MemberLimit(found.Type) is { } limit
            && await db.SpaceMembers.CountAsync(member => member.SpaceId == spaceId, cancellationToken) >= limit)
        {
            return new JoinResult(JoinOutcome.Full, spaceId);
        }

        if (found.Type == SpaceType.Couple && await SpaceRules.IsInActiveCoupleAsync(db, userId, cancellationToken))
        {
            return new JoinResult(JoinOutcome.AlreadyInCouple, spaceId);
        }

        var consumed = await db.SpaceInvites
            .Where(invite => invite.CodeHash == hash && invite.RevokedAt == null && invite.ExpiresAt > now && invite.UsedCount < invite.MaxUses)
            .ExecuteUpdateAsync(setters => setters.SetProperty(invite => invite.UsedCount, invite => invite.UsedCount + 1), cancellationToken);
        if (consumed != 1)
        {
            return new JoinResult(JoinOutcome.Invalid);
        }

        db.SpaceMembers.Add(new SpaceMember { SpaceId = spaceId, UserId = userId, Role = SpaceRole.Member, JoinedAt = now });
        await db.SaveChangesAsync(cancellationToken);
        await audit.RecordAsync(
            new AuditRecord("space.member_joined", ActorUserId: userId, SpaceId: spaceId, TargetType: "User", TargetId: userId.ToString()),
            cancellationToken);
        return new JoinResult(JoinOutcome.Joined, spaceId);
    }
}
