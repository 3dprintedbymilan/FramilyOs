using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Framily.Api.Modules.Accounts;

public sealed class FramilyUser : IdentityUser<Guid>
{
    public string DisplayName { get; set; } = "";
    public string? AvatarKey { get; set; }
    public DateOnly? Birthday { get; set; }
    public string Locale { get; set; } = "en";
    public string Theme { get; set; } = "system";
    public bool EmailNotifications { get; set; } = true;
    public bool ShareBirthday { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class FramilyUserConfiguration : IEntityTypeConfiguration<FramilyUser>
{
    public void Configure(EntityTypeBuilder<FramilyUser> builder)
    {
        builder.Property(user => user.DisplayName).HasMaxLength(60).IsRequired();
        builder.Property(user => user.AvatarKey).HasMaxLength(200);
        builder.Property(user => user.Locale).HasMaxLength(5).IsRequired();
        builder.Property(user => user.Theme).HasMaxLength(10).IsRequired();
    }
}

public sealed class RegistrationInvite
{
    public Guid Id { get; init; }
    public required string CodeHash { get; init; }
    public Guid CreatedByUserId { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset ExpiresAt { get; init; }
    public int MaxUses { get; init; }
    public int UsedCount { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
}

public sealed class RegistrationInviteConfiguration : IEntityTypeConfiguration<RegistrationInvite>
{
    public void Configure(EntityTypeBuilder<RegistrationInvite> builder)
    {
        builder.ToTable("registration_invites");
        builder.HasKey(invite => invite.Id);
        builder.Property(invite => invite.CodeHash).HasMaxLength(64).IsRequired();
        builder.HasIndex(invite => invite.CodeHash).IsUnique();
        builder.HasIndex(invite => invite.CreatedByUserId);
    }
}
