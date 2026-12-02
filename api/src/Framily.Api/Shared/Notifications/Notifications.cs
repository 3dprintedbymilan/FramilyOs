using System.Text.Json;
using Framily.Api.Modules.Accounts;
using Framily.Api.Modules.Spaces;
using Framily.Api.Shared.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Framily.Api.Shared.Notifications;

public sealed class Notification
{
    public Guid Id { get; init; }
    public Guid UserId { get; init; }
    public required string Type { get; init; }
    public Guid? SpaceId { get; init; }
    public required string PayloadJson { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? ReadAt { get; set; }
    public int EmailAttempts { get; set; }
    public DateTimeOffset? EmailLastAttemptAt { get; set; }
    public DateTimeOffset? EmailSentAt { get; set; }
    public string? EmailLastError { get; set; }
    public bool InAppHidden { get; set; }
    public bool EmailSuppressed { get; set; }
    public DateTimeOffset? EmailNotBefore { get; set; }
    public bool PushRequested { get; set; }
    public int PushAttempts { get; set; }
    public DateTimeOffset? PushLastAttemptAt { get; set; }
    public DateTimeOffset? PushSentAt { get; set; }

    public static List<Notification> CreateMany(IEnumerable<Guid> userIds, string type, object payload, Guid? spaceId, DateTimeOffset createdAt)
    {
        var json = JsonSerializer.Serialize(payload, JsonSerializerOptions.Web);
        return userIds
            .Distinct()
            .Select(userId => new Notification
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                Type = type,
                SpaceId = spaceId,
                PayloadJson = json,
                CreatedAt = createdAt,
            })
            .ToList();
    }
}

public static class NotificationTypes
{
    public const string FeedComment = "feed.comment";
    public const string SpaceMemberJoined = "space.member_joined";

    public static readonly IReadOnlyList<string> EmailEligible =
    [
        "event.invited",
        "event.updated",
        "event.cancelled",
        "event.reminder",
        "birthday.upcoming",
        "date.upcoming",
        "memory.removal_requested",
        SpaceMemberJoined,
    ];
}

public interface INotifier
{
    Task NotifyAsync(IEnumerable<Guid> userIds, string type, object payload, Guid? spaceId, CancellationToken cancellationToken = default);
}

public sealed class Notifier(FramilyDbContext db, TimeProvider clock, ILogger<Notifier> logger) : INotifier
{
    public async Task NotifyAsync(IEnumerable<Guid> userIds, string type, object payload, Guid? spaceId, CancellationToken cancellationToken = default)
    {
        try
        {
            var rows = await NotificationPlanner.BuildAsync(db, userIds, type, payload, spaceId, clock.GetUtcNow(), cancellationToken);
            if (rows.Count == 0)
            {
                return;
            }

            db.Notifications.AddRange(rows);
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            foreach (var entry in db.ChangeTracker.Entries<Notification>().Where(entry => entry.State == EntityState.Added).ToList())
            {
                entry.State = EntityState.Detached;
            }

            logger.LogError(exception, "Could not write the notifications of type {Type}", type);
        }
    }
}

public sealed class NotificationConfiguration : IEntityTypeConfiguration<Notification>
{
    public void Configure(EntityTypeBuilder<Notification> builder)
    {
        builder.ToTable("notifications");
        builder.HasKey(notification => notification.Id);
        builder.Property(notification => notification.Type).HasMaxLength(60).IsRequired();
        builder.Property(notification => notification.PayloadJson).HasColumnType("jsonb").IsRequired();
        builder.HasOne<FramilyUser>().WithMany().HasForeignKey(notification => notification.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Space>().WithMany().HasForeignKey(notification => notification.SpaceId).OnDelete(DeleteBehavior.Cascade);
        builder.Property(notification => notification.EmailLastError).HasMaxLength(500);
        builder.HasIndex(notification => new { notification.UserId, notification.CreatedAt });
        builder.HasIndex(notification => notification.CreatedAt).HasDatabaseName("IX_notifications_EmailPending").HasFilter("\"EmailSentAt\" IS NULL AND NOT \"EmailSuppressed\"");
        builder.HasIndex(notification => notification.CreatedAt).HasDatabaseName("IX_notifications_PushPending").HasFilter("\"PushRequested\" AND \"PushSentAt\" IS NULL");
    }
}

public sealed class NotificationsPersonalData(FramilyDbContext db) : IPersonalDataSource
{
    public string Name => "Notifications";

    public async Task<object?> ExportAsync(Guid userId, CancellationToken cancellationToken) =>
        await db.Notifications
            .AsNoTracking()
            .Where(notification => notification.UserId == userId)
            .OrderBy(notification => notification.CreatedAt)
            .Select(notification => new { notification.Id, notification.Type, notification.SpaceId, notification.PayloadJson, notification.CreatedAt, notification.ReadAt, notification.EmailSentAt })
            .ToListAsync(cancellationToken);

    public async Task DeleteAsync(Guid userId, CancellationToken cancellationToken) =>
        await db.Notifications.Where(notification => notification.UserId == userId).ExecuteDeleteAsync(cancellationToken);
}

public static class NotificationRegistration
{
    public static IServiceCollection AddFramilyNotifications(this IServiceCollection services)
    {
        services.AddScoped<INotifier, Notifier>();
        services.AddScoped<IPersonalDataSource, NotificationsPersonalData>();
        services.AddScoped<IPersonalDataSource, NotificationPreferencesPersonalData>();
        return services;
    }
}
