using System.Security.Cryptography;
using System.Text;
using Framily.Api.Shared.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Framily.Api.Modules.Accounts;

public sealed class AccountsOptions
{
    public string Mode { get; set; } = "InviteOnly";
    public string? BootstrapInviteCode { get; set; }
    public string WebBaseUrl { get; set; } = "http://localhost:3000";
    public bool? RequireConfirmedEmail { get; set; }
    public int MaxActiveInvitesPerUser { get; set; } = 20;
    public int InviteLifetimeDays { get; set; } = 7;
    public int AuthRequestsPerMinute { get; set; } = 20;

    public bool IsOpen => string.Equals(Mode, "Open", StringComparison.OrdinalIgnoreCase);
}

public sealed record CreatedInvite(Guid Id, string Code, DateTimeOffset ExpiresAt, int MaxUses);

public enum InviteCheck
{
    Valid,
    Bootstrap,
    Invalid,
}

public sealed class InviteService(FramilyDbContext db, IOptions<AccountsOptions> options, TimeProvider clock)
{
    private readonly AccountsOptions settings = options.Value;

    public static string Hash(string code) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(code.Trim()))).ToLowerInvariant();

    public async Task<CreatedInvite?> CreateAsync(Guid userId, int maxUses, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var active = await db.RegistrationInvites.CountAsync(
            invite => invite.CreatedByUserId == userId && invite.RevokedAt == null && invite.ExpiresAt > now && invite.UsedCount < invite.MaxUses,
            cancellationToken);
        if (active >= settings.MaxActiveInvitesPerUser)
        {
            return null;
        }

        var code = Convert.ToBase64String(RandomNumberGenerator.GetBytes(18)).Replace('+', '-').Replace('/', '_');
        var invite = new RegistrationInvite
        {
            Id = Guid.NewGuid(),
            CodeHash = Hash(code),
            CreatedByUserId = userId,
            CreatedAt = now,
            ExpiresAt = now.AddDays(settings.InviteLifetimeDays),
            MaxUses = Math.Clamp(maxUses, 1, 50),
        };
        db.RegistrationInvites.Add(invite);
        await db.SaveChangesAsync(cancellationToken);
        return new CreatedInvite(invite.Id, code, invite.ExpiresAt, invite.MaxUses);
    }

    public InviteCheck IsBootstrapCode(string? code) =>
        !string.IsNullOrWhiteSpace(settings.BootstrapInviteCode)
        && !string.IsNullOrWhiteSpace(code)
        && CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(code.Trim()), Encoding.UTF8.GetBytes(settings.BootstrapInviteCode))
            ? InviteCheck.Bootstrap
            : InviteCheck.Invalid;

    public async Task<bool> IsUsableAsync(string? code, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return false;
        }

        var hash = Hash(code);
        var now = clock.GetUtcNow();
        return await db.RegistrationInvites.AnyAsync(
            invite => invite.CodeHash == hash && invite.RevokedAt == null && invite.ExpiresAt > now && invite.UsedCount < invite.MaxUses,
            cancellationToken);
    }

    public async Task<bool> TryConsumeAsync(string code, CancellationToken cancellationToken)
    {
        var hash = Hash(code);
        var now = clock.GetUtcNow();
        var updated = await db.RegistrationInvites
            .Where(invite => invite.CodeHash == hash && invite.RevokedAt == null && invite.ExpiresAt > now && invite.UsedCount < invite.MaxUses)
            .ExecuteUpdateAsync(setters => setters.SetProperty(invite => invite.UsedCount, invite => invite.UsedCount + 1), cancellationToken);
        return updated == 1;
    }

    public async Task<bool> RevokeAsync(Guid userId, Guid inviteId, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var updated = await db.RegistrationInvites
            .Where(invite => invite.Id == inviteId && invite.CreatedByUserId == userId && invite.RevokedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(invite => invite.RevokedAt, now), cancellationToken);
        return updated == 1;
    }
}
