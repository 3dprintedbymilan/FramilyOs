using Framily.Api.Modules.Accounts;
using Framily.Api.Shared.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Framily.Api.Shared.Notifications;

public sealed class PushSubscription
{
    public Guid Id { get; init; }
    public Guid UserId { get; init; }
    public required string Endpoint { get; set; }
    public required string P256dhProtected { get; set; }
    public required string AuthProtected { get; set; }
    public string? Label { get; set; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? LastSuccessAt { get; set; }
    public int FailureCount { get; set; }
}

public sealed class PushSubscriptionConfiguration : IEntityTypeConfiguration<PushSubscription>
{
    public void Configure(EntityTypeBuilder<PushSubscription> builder)
    {
        builder.ToTable("push_subscriptions");
        builder.HasKey(subscription => subscription.Id);
        builder.Property(subscription => subscription.Endpoint).HasMaxLength(1000).IsRequired();
        builder.Property(subscription => subscription.P256dhProtected).HasMaxLength(1000).IsRequired();
        builder.Property(subscription => subscription.AuthProtected).HasMaxLength(1000).IsRequired();
        builder.Property(subscription => subscription.Label).HasMaxLength(80);
        builder.HasIndex(subscription => subscription.Endpoint).IsUnique();
        builder.HasIndex(subscription => subscription.UserId);
        builder.HasOne<FramilyUser>().WithMany().HasForeignKey(subscription => subscription.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class NotificationPreferencesPersonalData(FramilyDbContext db) : IPersonalDataSource
{
    public string Name => "NotificationPreferences";

    public async Task<object?> ExportAsync(Guid userId, CancellationToken cancellationToken)
    {
        var settings = await NotificationPreferenceStore.LoadAsync(db, userId, cancellationToken);
        var devices = await db.PushSubscriptions
            .AsNoTracking()
            .Where(subscription => subscription.UserId == userId)
            .OrderBy(subscription => subscription.CreatedAt)
            .Select(subscription => new { subscription.Id, subscription.Label, subscription.CreatedAt, subscription.LastSuccessAt })
            .ToListAsync(cancellationToken);
        return new { settings, pushDevices = devices };
    }

    public async Task DeleteAsync(Guid userId, CancellationToken cancellationToken)
    {
        await db.PushSubscriptions.Where(subscription => subscription.UserId == userId).ExecuteDeleteAsync(cancellationToken);
        await db.NotificationPreferences.Where(preference => preference.UserId == userId).ExecuteDeleteAsync(cancellationToken);
    }
}
