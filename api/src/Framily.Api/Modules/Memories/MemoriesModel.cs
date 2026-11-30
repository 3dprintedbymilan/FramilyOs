using Framily.Api.Modules.Accounts;
using Framily.Api.Modules.Spaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Framily.Api.Modules.Memories;

public static class MemoryRules
{
    public const string ModuleKey = "memories";
    public const int MaxCaptionLength = 500;
    public const int MaxTitleLength = 80;
    public const int MaxDescriptionLength = 500;
    public const int MaxReasonLength = 300;
    public const int MaxDimension = 20000;
    public const double MaxDurationSeconds = 86400;
    public const int DefaultMediaPageSize = 30;
    public const int MaxMediaPageSize = 60;
    public const int DefaultAlbumPageSize = 20;
    public const int MaxAlbumPageSize = 50;
    public const int HighlightCount = 6;
    public static readonly TimeSpan MaxFuture = TimeSpan.FromDays(1);
    public static readonly DateTimeOffset MinTakenAt = new(1900, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public static class Types
    {
        public const string RemovalRequested = "memory.removal_requested";
    }
}

public enum MediaKind
{
    Image = 0,
    Video = 1,
}

public sealed class MediaItem
{
    public Guid Id { get; init; }
    public Guid SpaceId { get; init; }
    public Guid? AlbumId { get; set; }
    public Guid UploadedById { get; init; }
    public MediaKind Kind { get; init; }
    public required string ContentType { get; init; }
    public long SizeBytes { get; init; }
    public required string Key { get; init; }
    public string? ThumbnailKey { get; init; }
    public int? Width { get; init; }
    public int? Height { get; init; }
    public double? DurationSeconds { get; init; }
    public string? Caption { get; set; }
    public DateTimeOffset TakenAt { get; set; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? UpdatedAt { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
}

public sealed class Album
{
    public Guid Id { get; init; }
    public Guid SpaceId { get; init; }
    public string Title { get; set; } = "";
    public string? Description { get; set; }
    public Guid? CoverMediaId { get; set; }
    public Guid CreatedById { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
}

public sealed class RemovalRequest
{
    public Guid Id { get; init; }
    public Guid MediaId { get; init; }
    public Guid SpaceId { get; init; }
    public Guid RequesterId { get; init; }
    public string? Reason { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? ResolvedAt { get; set; }
}

public sealed class MediaItemConfiguration : IEntityTypeConfiguration<MediaItem>
{
    public void Configure(EntityTypeBuilder<MediaItem> builder)
    {
        builder.ToTable("memory_media");
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Kind).HasConversion<string>().HasMaxLength(10);
        builder.Property(item => item.ContentType).HasMaxLength(60).IsRequired();
        builder.Property(item => item.Key).HasMaxLength(300).IsRequired();
        builder.Property(item => item.ThumbnailKey).HasMaxLength(300);
        builder.Property(item => item.Caption).HasMaxLength(MemoryRules.MaxCaptionLength);
        builder.HasOne<Space>().WithMany().HasForeignKey(item => item.SpaceId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<FramilyUser>().WithMany().HasForeignKey(item => item.UploadedById).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Album>().WithMany().HasForeignKey(item => item.AlbumId).OnDelete(DeleteBehavior.SetNull);
        builder.HasIndex(item => item.Key).IsUnique();
        builder.HasIndex(item => item.ThumbnailKey).IsUnique();
        builder.HasIndex(item => new { item.SpaceId, item.TakenAt, item.Id })
            .IsDescending(false, true, true)
            .HasFilter("\"DeletedAt\" IS NULL");
        builder.HasIndex(item => new { item.AlbumId, item.TakenAt, item.Id })
            .IsDescending(false, true, true)
            .HasFilter("\"DeletedAt\" IS NULL");
        builder.HasIndex(item => item.UploadedById);
    }
}

public sealed class AlbumConfiguration : IEntityTypeConfiguration<Album>
{
    public void Configure(EntityTypeBuilder<Album> builder)
    {
        builder.ToTable("memory_albums");
        builder.HasKey(album => album.Id);
        builder.Property(album => album.Title).HasMaxLength(MemoryRules.MaxTitleLength).IsRequired();
        builder.Property(album => album.Description).HasMaxLength(MemoryRules.MaxDescriptionLength);
        builder.HasOne<Space>().WithMany().HasForeignKey(album => album.SpaceId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<FramilyUser>().WithMany().HasForeignKey(album => album.CreatedById).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<MediaItem>().WithMany().HasForeignKey(album => album.CoverMediaId).OnDelete(DeleteBehavior.SetNull);
        builder.HasIndex(album => new { album.SpaceId, album.UpdatedAt, album.Id })
            .IsDescending(false, true, true)
            .HasFilter("\"DeletedAt\" IS NULL");
        builder.HasIndex(album => album.CreatedById);
        builder.HasIndex(album => album.CoverMediaId);
    }
}

public sealed class RemovalRequestConfiguration : IEntityTypeConfiguration<RemovalRequest>
{
    public void Configure(EntityTypeBuilder<RemovalRequest> builder)
    {
        builder.ToTable("memory_removal_requests");
        builder.HasKey(request => request.Id);
        builder.Property(request => request.Reason).HasMaxLength(MemoryRules.MaxReasonLength);
        builder.HasOne<MediaItem>().WithMany().HasForeignKey(request => request.MediaId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Space>().WithMany().HasForeignKey(request => request.SpaceId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<FramilyUser>().WithMany().HasForeignKey(request => request.RequesterId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(request => new { request.MediaId, request.RequesterId })
            .IsUnique()
            .HasFilter("\"ResolvedAt\" IS NULL");
        builder.HasIndex(request => request.RequesterId);
    }
}
