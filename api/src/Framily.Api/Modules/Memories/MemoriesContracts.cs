using Framily.Api.Modules.Feed;
using Framily.Api.Modules.Spaces;
using Framily.Api.Shared.Persistence;
using Framily.Api.Shared.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Framily.Api.Modules.Memories;

public sealed record RegisterMediaRequest(
    string? Key,
    string? ThumbnailKey,
    string? ContentType,
    long? SizeBytes,
    string? Caption,
    DateTimeOffset? TakenAt,
    Guid? AlbumId,
    int? Width,
    int? Height,
    double? DurationSeconds);

public sealed record CreateAlbumRequest(string? Title, string? Description);

public sealed record RemovalRequestBody(string? Reason);

public sealed record MediaView(
    Guid Id,
    Guid SpaceId,
    Guid? AlbumId,
    string Kind,
    string ContentType,
    long SizeBytes,
    string Url,
    string? ThumbnailUrl,
    int? Width,
    int? Height,
    double? DurationSeconds,
    string? Caption,
    DateTimeOffset TakenAt,
    AuthorView UploadedBy,
    DateTimeOffset CreatedAt,
    bool CanManage);

public sealed record AlbumView(
    Guid Id,
    Guid SpaceId,
    string Title,
    string? Description,
    Guid? CoverMediaId,
    string? CoverUrl,
    int MediaCount,
    AuthorView CreatedBy,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    bool CanManage);

public sealed record RemovalRequestedPayload(Guid MediaId, string SpaceName, string RequestedBy);

public sealed class MemoryViews(FramilyDbContext db, IMediaStorage storage, IOptions<StorageOptions> storageOptions)
{
    private string Sign(string key) => storage.CreateDownloadUrl(key, storageOptions.Value.DownloadUrlLifetime).ToString();

    public async Task<List<MediaView>> MediaAsync(IReadOnlyList<MediaItem> items, Guid viewerId, SpaceRole role, CancellationToken cancellationToken)
    {
        if (items.Count == 0)
        {
            return [];
        }

        var authors = await AuthorsAsync(items.Select(item => item.UploadedById), cancellationToken);
        return items.Select(item => new MediaView(
            item.Id,
            item.SpaceId,
            item.AlbumId,
            item.Kind.ToString(),
            item.ContentType,
            item.SizeBytes,
            Sign(item.Key),
            item.ThumbnailKey is null ? null : Sign(item.ThumbnailKey),
            item.Width,
            item.Height,
            item.DurationSeconds,
            item.Caption,
            item.TakenAt,
            authors[item.UploadedById],
            item.CreatedAt,
            item.UploadedById == viewerId || role >= SpaceRole.Admin)).ToList();
    }

    public async Task<MediaView> MediaAsync(MediaItem item, Guid viewerId, SpaceRole role, CancellationToken cancellationToken) =>
        (await MediaAsync([item], viewerId, role, cancellationToken))[0];

    private sealed record CoverKeys(Guid Id, MediaKind Kind, string Key, string? ThumbnailKey);

    private sealed record AlbumStats(Guid AlbumId, int Count, CoverKeys? Explicit, CoverKeys? Newest);

    public async Task<List<AlbumView>> AlbumsAsync(IReadOnlyList<Album> albums, Guid viewerId, SpaceRole role, CancellationToken cancellationToken)
    {
        if (albums.Count == 0)
        {
            return [];
        }

        var albumIds = albums.Select(album => album.Id).ToList();
        var authors = await AuthorsAsync(albums.Select(album => album.CreatedById), cancellationToken);
        var stats = await db.Albums
            .AsNoTracking()
            .Where(album => albumIds.Contains(album.Id))
            .Select(album => new AlbumStats(
                album.Id,
                db.MediaItems.Count(media => media.AlbumId == album.Id && media.DeletedAt == null),
                db.MediaItems
                    .Where(media => media.Id == album.CoverMediaId && media.AlbumId == album.Id && media.DeletedAt == null)
                    .Select(media => new CoverKeys(media.Id, media.Kind, media.Key, media.ThumbnailKey))
                    .FirstOrDefault(),
                db.MediaItems
                    .Where(media => media.AlbumId == album.Id && media.Kind == MediaKind.Image && media.DeletedAt == null)
                    .OrderByDescending(media => media.TakenAt)
                    .ThenByDescending(media => media.Id)
                    .Select(media => new CoverKeys(media.Id, media.Kind, media.Key, media.ThumbnailKey))
                    .FirstOrDefault()))
            .ToDictionaryAsync(row => row.AlbumId, cancellationToken);

        return albums.Select(album =>
        {
            var row = stats[album.Id];
            var explicitUrl = row.Explicit is null ? null : CoverKey(row.Explicit);
            var coverKey = explicitUrl ?? (row.Newest is null ? null : CoverKey(row.Newest));
            return new AlbumView(
                album.Id,
                album.SpaceId,
                album.Title,
                album.Description,
                row.Explicit?.Id,
                coverKey is null ? null : Sign(coverKey),
                row.Count,
                authors[album.CreatedById],
                album.CreatedAt,
                album.UpdatedAt,
                album.CreatedById == viewerId || role >= SpaceRole.Admin);
        }).ToList();
    }

    public async Task<AlbumView> AlbumAsync(Album album, Guid viewerId, SpaceRole role, CancellationToken cancellationToken) =>
        (await AlbumsAsync([album], viewerId, role, cancellationToken))[0];

    private static string? CoverKey(CoverKeys media) => media.ThumbnailKey ?? (media.Kind == MediaKind.Image ? media.Key : null);

    private async Task<Dictionary<Guid, AuthorView>> AuthorsAsync(IEnumerable<Guid> userIds, CancellationToken cancellationToken)
    {
        var ids = userIds.Distinct().ToList();
        return await db.Users
            .AsNoTracking()
            .Where(user => ids.Contains(user.Id))
            .Select(user => new AuthorView(user.Id, user.DisplayName, user.AvatarKey != null))
            .ToDictionaryAsync(author => author.UserId, cancellationToken);
    }
}
