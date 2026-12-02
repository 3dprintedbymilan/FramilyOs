using Framily.Api.Modules.Accounts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Framily.Api.Modules.Spaces;

public enum SpaceType
{
    Personal,
    Couple,
    Friends,
    Family,
    Festival,
}

public enum SpaceRole
{
    Member = 0,
    Admin = 1,
    Owner = 2,
}

public static class SpaceRules
{
    public static int? MemberLimit(SpaceType type) => type switch
    {
        SpaceType.Personal => 1,
        SpaceType.Couple => 2,
        _ => null,
    };

    public static Task<bool> IsInActiveCoupleAsync(Shared.Persistence.FramilyDbContext db, Guid userId, CancellationToken cancellationToken) =>
        db.SpaceMembers
            .AsNoTracking()
            .Where(member => member.UserId == userId)
            .Join(db.Spaces, member => member.SpaceId, space => space.Id, (member, space) => space)
            .AnyAsync(space => space.Type == SpaceType.Couple && space.ArchivedAt == null, cancellationToken);
}

public static class SpaceModuleCatalog
{
    public static readonly IReadOnlyList<string> Keys =
        ["feed", "events", "memories", "calendar", "expenses", "polls", "lists", "quotes", "trips", "games", "wrapped", "couple"];

    private static readonly Dictionary<SpaceType, string[]> Defaults = new()
    {
        [SpaceType.Personal] = ["memories", "calendar", "lists", "quotes", "trips"],
        [SpaceType.Couple] = ["feed", "events", "memories", "calendar", "expenses", "lists", "quotes", "trips", "wrapped", "couple"],
        [SpaceType.Friends] = ["feed", "events", "memories", "calendar", "expenses", "polls", "lists", "quotes", "trips", "games", "wrapped"],
        [SpaceType.Family] = ["feed", "events", "memories", "calendar", "expenses", "lists", "quotes", "trips"],
        [SpaceType.Festival] = ["feed", "events", "memories", "calendar", "expenses", "polls", "trips", "games"],
    };

    public static bool IsKnown(string key) => Keys.Contains(key);

    public static bool IsEnabledByDefault(SpaceType type, string key) => Defaults[type].Contains(key);
}

public sealed class Space
{
    public Guid Id { get; init; }
    public required string Name { get; set; }
    public string? Description { get; set; }
    public SpaceType Type { get; init; }
    public Guid CreatedByUserId { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? ArchivedAt { get; set; }
}

public sealed class SpaceMember
{
    public Guid SpaceId { get; init; }
    public Guid UserId { get; init; }
    public SpaceRole Role { get; set; }
    public DateTimeOffset JoinedAt { get; init; }
}

public sealed class SpaceModuleSetting
{
    public Guid SpaceId { get; init; }
    public required string Key { get; init; }
    public bool Enabled { get; set; }
}

public sealed class SpaceInvite
{
    public Guid Id { get; init; }
    public Guid SpaceId { get; init; }
    public required string CodeHash { get; init; }
    public Guid CreatedByUserId { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset ExpiresAt { get; init; }
    public int MaxUses { get; init; }
    public int UsedCount { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
}

public sealed class SpaceConfiguration : IEntityTypeConfiguration<Space>
{
    public void Configure(EntityTypeBuilder<Space> builder)
    {
        builder.ToTable("spaces");
        builder.HasKey(space => space.Id);
        builder.Property(space => space.Name).HasMaxLength(60).IsRequired();
        builder.Property(space => space.Description).HasMaxLength(300);
        builder.Property(space => space.Type).HasConversion<string>().HasMaxLength(20);
        builder.HasIndex(space => space.CreatedAt);
    }
}

public sealed class SpaceMemberConfiguration : IEntityTypeConfiguration<SpaceMember>
{
    public void Configure(EntityTypeBuilder<SpaceMember> builder)
    {
        builder.ToTable("space_members");
        builder.HasKey(member => new { member.SpaceId, member.UserId });
        builder.Property(member => member.Role).HasConversion<string>().HasMaxLength(20);
        builder.HasOne<Space>().WithMany().HasForeignKey(member => member.SpaceId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<FramilyUser>().WithMany().HasForeignKey(member => member.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(member => member.UserId);
    }
}

public sealed class SpaceModuleSettingConfiguration : IEntityTypeConfiguration<SpaceModuleSetting>
{
    public void Configure(EntityTypeBuilder<SpaceModuleSetting> builder)
    {
        builder.ToTable("space_module_settings");
        builder.HasKey(setting => new { setting.SpaceId, setting.Key });
        builder.Property(setting => setting.Key).HasMaxLength(40);
        builder.HasOne<Space>().WithMany().HasForeignKey(setting => setting.SpaceId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class SpaceInviteConfiguration : IEntityTypeConfiguration<SpaceInvite>
{
    public void Configure(EntityTypeBuilder<SpaceInvite> builder)
    {
        builder.ToTable("space_invites");
        builder.HasKey(invite => invite.Id);
        builder.Property(invite => invite.CodeHash).HasMaxLength(64).IsRequired();
        builder.HasIndex(invite => invite.CodeHash).IsUnique();
        builder.HasIndex(invite => invite.SpaceId);
        builder.HasOne<Space>().WithMany().HasForeignKey(invite => invite.SpaceId).OnDelete(DeleteBehavior.Cascade);
    }
}
