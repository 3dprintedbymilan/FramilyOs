using System.Text.Json;
using Framily.Api.Modules.Feed;
using Framily.Api.Modules.Spaces;
using Framily.Api.Shared.Audit;
using Framily.Api.Shared.Persistence;
using Framily.Api.Shared.Storage;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Modules.Memories;

public sealed partial class MemoriesModule
{
    private static bool CanManage(Album album, SpaceMembership membership) =>
        album.CreatedById == membership.UserId || membership.Role >= SpaceRole.Admin;

    private static Task<Album?> FindAlbumAsync(FramilyDbContext db, Guid spaceId, Guid albumId, bool track, CancellationToken ct)
    {
        var query = db.Albums.Where(album => album.Id == albumId && album.SpaceId == spaceId && album.DeletedAt == null);
        return (track ? query : query.AsNoTracking()).FirstOrDefaultAsync(ct);
    }

    private static async Task<IResult> CreateAlbumAsync(
        Guid id, CreateAlbumRequest request, HttpContext http, FramilyDbContext db, MemoryViews views, IAuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var errors = new Dictionary<string, string[]>();
        var title = request.Title?.Trim() ?? "";
        if (title.Length is < 1 or > MemoryRules.MaxTitleLength)
        {
            errors["title"] = [$"Title must be 1 to {MemoryRules.MaxTitleLength} characters."];
        }

        var description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
        if (description?.Length > MemoryRules.MaxDescriptionLength)
        {
            errors["description"] = [$"Description must be at most {MemoryRules.MaxDescriptionLength} characters."];
        }

        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        var now = clock.GetUtcNow();
        var album = new Album { Id = Guid.NewGuid(), SpaceId = id, Title = title, Description = description, CreatedById = membership.UserId, CreatedAt = now, UpdatedAt = now };
        db.Albums.Add(album);
        await db.SaveChangesAsync(ct);
        await AuditAsync(audit, "memory.album_created", membership.UserId, id, "Album", album.Id, new { album.Title }, ct);
        return Results.Created($"/api/spaces/{id}/memories/albums/{album.Id}", await views.AlbumAsync(album, membership.UserId, membership.Role, ct));
    }

    private static async Task<IResult> ListAlbumsAsync(
        Guid id, string? cursor, int? limit, HttpContext http, FramilyDbContext db, MemoryViews views, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var query = db.Albums.AsNoTracking().Where(album => album.SpaceId == id && album.DeletedAt == null);
        if (cursor is not null)
        {
            if (!FeedCursor.TryDecode(cursor, out var updatedAt, out var lastId))
            {
                return Invalid("cursor", "The cursor is not valid.");
            }

            query = query.Where(album => album.UpdatedAt < updatedAt || (album.UpdatedAt == updatedAt && album.Id.CompareTo(lastId) < 0));
        }

        var take = Math.Clamp(limit ?? MemoryRules.DefaultAlbumPageSize, 1, MemoryRules.MaxAlbumPageSize);
        var rows = await query.OrderByDescending(album => album.UpdatedAt).ThenByDescending(album => album.Id).Take(take + 1).ToListAsync(ct);
        var page = rows.Take(take).ToList();
        var next = rows.Count > take ? FeedCursor.Encode(page[^1].UpdatedAt, page[^1].Id) : null;
        return Results.Ok(new FeedPage<AlbumView>(await views.AlbumsAsync(page, membership.UserId, membership.Role, ct), next));
    }

    private static async Task<IResult> GetAlbumAsync(Guid id, Guid albumId, HttpContext http, FramilyDbContext db, MemoryViews views, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var album = await FindAlbumAsync(db, id, albumId, false, ct);
        return album is null ? SpaceProblems.NotFound() : Results.Ok(await views.AlbumAsync(album, membership.UserId, membership.Role, ct));
    }

    private static async Task<IResult> UpdateAlbumAsync(
        Guid id, Guid albumId, JsonElement? payload, HttpContext http, FramilyDbContext db, MemoryViews views, IAuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        if (payload is not { ValueKind: JsonValueKind.Object } body)
        {
            return Invalid("body", "Send a JSON object.");
        }

        var album = await FindAlbumAsync(db, id, albumId, true, ct);
        if (album is null)
        {
            return SpaceProblems.NotFound();
        }

        if (!CanManage(album, membership))
        {
            return SpaceProblems.Forbidden();
        }

        var properties = Properties(body);
        var errors = new Dictionary<string, string[]>();
        var title = album.Title;
        var description = album.Description;
        var coverMediaId = album.CoverMediaId;

        if (properties.TryGetValue("title", out var titleValue))
        {
            var text = titleValue.ValueKind == JsonValueKind.String ? titleValue.GetString()!.Trim() : "";
            if (text.Length is < 1 or > MemoryRules.MaxTitleLength)
            {
                errors["title"] = [$"Title must be 1 to {MemoryRules.MaxTitleLength} characters."];
            }
            else
            {
                title = text;
            }
        }

        if (properties.TryGetValue("description", out var descriptionValue))
        {
            if (descriptionValue.ValueKind == JsonValueKind.Null)
            {
                description = null;
            }
            else if (descriptionValue.ValueKind != JsonValueKind.String)
            {
                errors["description"] = ["Description must be text or null."];
            }
            else
            {
                var text = descriptionValue.GetString()!.Trim();
                description = text.Length == 0 ? null : text;
                if (text.Length > MemoryRules.MaxDescriptionLength)
                {
                    errors["description"] = [$"Description must be at most {MemoryRules.MaxDescriptionLength} characters."];
                }
            }
        }

        if (properties.TryGetValue("coverMediaId", out var coverValue))
        {
            if (coverValue.ValueKind == JsonValueKind.Null)
            {
                coverMediaId = null;
            }
            else if (coverValue.ValueKind != JsonValueKind.String || !coverValue.TryGetGuid(out var parsedCover))
            {
                errors["coverMediaId"] = ["coverMediaId must be a GUID or null."];
            }
            else if (!await db.MediaItems.AnyAsync(media => media.Id == parsedCover && media.AlbumId == albumId && media.DeletedAt == null, ct))
            {
                errors["coverMediaId"] = ["The cover must be media in this album."];
            }
            else
            {
                coverMediaId = parsedCover;
            }
        }

        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        album.Title = title;
        album.Description = description;
        album.CoverMediaId = coverMediaId;
        album.UpdatedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await AuditAsync(audit, "memory.album_updated", membership.UserId, id, "Album", albumId, new { fields = properties.Keys.Order().ToArray() }, ct);
        return Results.Ok(await views.AlbumAsync(album, membership.UserId, membership.Role, ct));
    }

    private static async Task<IResult> DeleteAlbumAsync(
        Guid id, Guid albumId, bool? deleteMedia, HttpContext http, FramilyDbContext db, IMediaStorage storage, IAuditLog audit, TimeProvider clock,
        ILogger<MemoriesModule> logger, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var album = await FindAlbumAsync(db, id, albumId, true, ct);
        if (album is null)
        {
            return SpaceProblems.NotFound();
        }

        if (!CanManage(album, membership))
        {
            return SpaceProblems.Forbidden();
        }

        var now = clock.GetUtcNow();
        var objectKeys = new List<string?>();
        var removed = 0;
        if (deleteMedia == true)
        {
            var media = await db.MediaItems
                .AsNoTracking()
                .Where(item => item.AlbumId == albumId && item.DeletedAt == null)
                .Select(item => new { item.Id, item.Key, item.ThumbnailKey })
                .ToListAsync(ct);
            removed = media.Count;
            objectKeys.AddRange(media.SelectMany(item => new[] { item.Key, item.ThumbnailKey }));
            await db.MediaItems
                .Where(item => item.AlbumId == albumId && item.DeletedAt == null)
                .ExecuteUpdateAsync(set => set.SetProperty(item => item.DeletedAt, now), ct);
        }

        await db.MediaItems
            .Where(item => item.AlbumId == albumId)
            .ExecuteUpdateAsync(set => set.SetProperty(item => item.AlbumId, (Guid?)null), ct);
        album.DeletedAt = now;
        album.CoverMediaId = null;
        await db.SaveChangesAsync(ct);
        await DeleteObjectsAsync(storage, logger, objectKeys, $"deleted album {albumId}", ct);
        await AuditAsync(audit, "memory.album_deleted", membership.UserId, id, "Album", albumId, new { deleteMedia = deleteMedia == true, mediaRemoved = removed }, ct);
        return Results.NoContent();
    }
}
