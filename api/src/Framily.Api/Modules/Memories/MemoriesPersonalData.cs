using Framily.Api.Modules.Accounts;
using Framily.Api.Shared.Persistence;
using Framily.Api.Shared.Storage;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Modules.Memories;

public sealed class MemoriesPersonalData(FramilyDbContext db, IMediaStorage storage, ILogger<MemoriesPersonalData> logger) : IPersonalDataSource
{
    public string Name => "Memories";

    public async Task<object?> ExportAsync(Guid userId, CancellationToken cancellationToken)
    {
        var media = await db.MediaItems
            .AsNoTracking()
            .Where(item => item.UploadedById == userId && item.DeletedAt == null)
            .OrderBy(item => item.TakenAt)
            .Select(item => new
            {
                item.Id,
                item.SpaceId,
                item.AlbumId,
                Kind = item.Kind.ToString(),
                item.ContentType,
                item.SizeBytes,
                item.Key,
                item.ThumbnailKey,
                item.Width,
                item.Height,
                item.DurationSeconds,
                item.Caption,
                item.TakenAt,
                item.CreatedAt,
            })
            .ToListAsync(cancellationToken);
        var albums = await db.Albums
            .AsNoTracking()
            .Where(album => album.CreatedById == userId && album.DeletedAt == null)
            .OrderBy(album => album.CreatedAt)
            .Select(album => new { album.Id, album.SpaceId, album.Title, album.Description, album.CoverMediaId, album.CreatedAt, album.UpdatedAt })
            .ToListAsync(cancellationToken);
        var removalRequests = await db.RemovalRequests
            .AsNoTracking()
            .Where(request => request.RequesterId == userId)
            .OrderBy(request => request.CreatedAt)
            .Select(request => new { request.MediaId, request.SpaceId, request.Reason, request.CreatedAt })
            .ToListAsync(cancellationToken);
        return new { Media = media, Albums = albums, RemovalRequests = removalRequests };
    }

    public async Task DeleteAsync(Guid userId, CancellationToken cancellationToken)
    {
        var keys = await db.MediaItems
            .Where(item => item.UploadedById == userId)
            .Select(item => new { item.Key, item.ThumbnailKey })
            .ToListAsync(cancellationToken);

        await db.RemovalRequests.Where(request => request.RequesterId == userId).ExecuteDeleteAsync(cancellationToken);
        await db.MediaItems.Where(item => item.UploadedById == userId).ExecuteDeleteAsync(cancellationToken);
        await db.Albums.Where(album => album.CreatedById == userId).ExecuteDeleteAsync(cancellationToken);

        foreach (var key in keys.SelectMany(item => new[] { item.Key, item.ThumbnailKey }).OfType<string>())
        {
            try
            {
                await storage.DeleteAsync(key, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning(exception, "Could not delete media object {Key} while deleting an account", key);
            }
        }
    }
}
