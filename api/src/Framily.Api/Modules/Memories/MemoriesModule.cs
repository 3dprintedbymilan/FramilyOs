using System.Text.Json;
using System.Text.RegularExpressions;
using Framily.Api.Modules.Feed;
using Framily.Api.Modules.Spaces;
using Framily.Api.Shared.Audit;
using Framily.Api.Shared.Notifications;
using Framily.Api.Shared.Persistence;
using Framily.Api.Shared.Storage;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Accounts = Framily.Api.Modules.Accounts;

namespace Framily.Api.Modules.Memories;

public sealed partial class MemoriesModule : FramilyModule
{
    public override string Name => "Memories";

    public override void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<MemoryViews>();
        services.AddScoped<Accounts.IPersonalDataSource, MemoriesPersonalData>();
    }

    public override void MapRootEndpoints(IEndpointRouteBuilder app)
    {
        var memories = app.MapGroup("/api/spaces/{id:guid}/memories").RequireAuthorization();
        memories.AddEndpointFilter(new SpaceAccessFilter(SpaceRole.Member, MemoryRules.ModuleKey));

        memories.MapPost("/media", RegisterMediaAsync);
        memories.MapGet("/media", ListMediaAsync);
        memories.MapGet("/media/{mediaId:guid}", GetMediaAsync);
        memories.MapPut("/media/{mediaId:guid}", UpdateMediaAsync);
        memories.MapDelete("/media/{mediaId:guid}", DeleteMediaAsync);
        memories.MapGet("/highlights", HighlightsAsync);
        memories.MapPost("/media/{mediaId:guid}/removal-request", RequestRemovalAsync);

        memories.MapPost("/albums", CreateAlbumAsync);
        memories.MapGet("/albums", ListAlbumsAsync);
        memories.MapGet("/albums/{albumId:guid}", GetAlbumAsync);
        memories.MapPut("/albums/{albumId:guid}", UpdateAlbumAsync);
        memories.MapDelete("/albums/{albumId:guid}", DeleteAlbumAsync);
    }

    [GeneratedRegex("^[0-9a-f]{32}$")]
    private static partial Regex KeyIdPattern();

    private static IResult Invalid(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });

    private static string Json(object details) => JsonSerializer.Serialize(details, JsonSerializerOptions.Web);

    private static Task AuditAsync(IAuditLog audit, string action, Guid actor, Guid spaceId, string targetType, Guid targetId, object? details, CancellationToken ct) =>
        audit.RecordAsync(
            new AuditRecord(action, ActorUserId: actor, SpaceId: spaceId, TargetType: targetType, TargetId: targetId.ToString(), DetailsJson: details is null ? null : Json(details)),
            ct);

    private static string KeyPrefix(Guid spaceId, Guid userId) => $"spaces/{spaceId}/{userId}/";

    private static bool IsValidKey(string? key, string prefix) =>
        key is not null && key.StartsWith(prefix, StringComparison.Ordinal) && KeyIdPattern().IsMatch(key[prefix.Length..]);

    private static DateTimeOffset TruncateToMicroseconds(DateTimeOffset value) =>
        new(value.UtcTicks / 10 * 10, TimeSpan.Zero);

    private static bool CanManage(MediaItem item, SpaceMembership membership) =>
        item.UploadedById == membership.UserId || membership.Role >= SpaceRole.Admin;

    private static string? TakenAtError(DateTimeOffset takenAt, DateTimeOffset now) =>
        takenAt < MemoryRules.MinTakenAt || takenAt > now + MemoryRules.MaxFuture
            ? "The date must be after 1900 and at most one day in the future."
            : null;

    private static async Task TouchAlbumsAsync(FramilyDbContext db, IEnumerable<Guid?> albumIds, DateTimeOffset now, CancellationToken ct)
    {
        var ids = albumIds.OfType<Guid>().Distinct().ToList();
        if (ids.Count > 0)
        {
            await db.Albums.Where(album => ids.Contains(album.Id)).ExecuteUpdateAsync(set => set.SetProperty(album => album.UpdatedAt, now), ct);
        }
    }

    private static async Task DeleteObjectsAsync(IMediaStorage storage, ILogger logger, IEnumerable<string?> keys, string context, CancellationToken ct)
    {
        foreach (var key in keys.OfType<string>())
        {
            try
            {
                await storage.DeleteAsync(key, ct);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning(exception, "Could not delete object {Key} ({Context})", key, context);
            }
        }
    }

    private static Task<bool> AlbumExistsAsync(FramilyDbContext db, Guid spaceId, Guid albumId, CancellationToken ct) =>
        db.Albums.AnyAsync(album => album.Id == albumId && album.SpaceId == spaceId && album.DeletedAt == null, ct);

    private static Task<MediaItem?> FindMediaAsync(FramilyDbContext db, Guid spaceId, Guid mediaId, bool track, CancellationToken ct)
    {
        var query = db.MediaItems.Where(item => item.Id == mediaId && item.SpaceId == spaceId && item.DeletedAt == null);
        return (track ? query : query.AsNoTracking()).FirstOrDefaultAsync(ct);
    }

    private static async Task<IResult> RegisterMediaAsync(
        Guid id, RegisterMediaRequest request, HttpContext http, FramilyDbContext db, IMediaStorage storage, MemoryViews views,
        IOptions<StorageOptions> options, IAuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var settings = options.Value;
        var now = clock.GetUtcNow();
        var errors = new Dictionary<string, string[]>();

        var kind = MediaRules.IsImage(request.ContentType) ? MediaKind.Image : MediaRules.IsVideo(request.ContentType) ? MediaKind.Video : (MediaKind?)null;
        if (kind is null)
        {
            errors["contentType"] = ["Choose a JPEG, PNG, WebP or HEIC image, or an MP4, QuickTime or WebM video."];
        }
        else
        {
            var limit = kind == MediaKind.Image ? settings.MaxImageBytes : settings.MaxVideoBytes;
            if (request.SizeBytes is not { } size || size < 1 || size > limit)
            {
                errors["sizeBytes"] = [$"Size must be between 1 byte and {limit / (1024 * 1024)} MB."];
            }
        }

        var caption = string.IsNullOrWhiteSpace(request.Caption) ? null : request.Caption.Trim();
        if (caption?.Length > MemoryRules.MaxCaptionLength)
        {
            errors["caption"] = [$"Caption must be at most {MemoryRules.MaxCaptionLength} characters."];
        }

        var takenAt = TruncateToMicroseconds((request.TakenAt ?? now).ToUniversalTime());
        if (TakenAtError(takenAt, now) is { } takenAtError)
        {
            errors["takenAt"] = [takenAtError];
        }

        if (request.Width is < 1 or > MemoryRules.MaxDimension)
        {
            errors["width"] = [$"Width must be between 1 and {MemoryRules.MaxDimension}."];
        }

        if (request.Height is < 1 or > MemoryRules.MaxDimension)
        {
            errors["height"] = [$"Height must be between 1 and {MemoryRules.MaxDimension}."];
        }

        if (request.DurationSeconds is { } duration
            && (kind != MediaKind.Video || double.IsNaN(duration) || duration < 0 || duration > MemoryRules.MaxDurationSeconds))
        {
            errors["durationSeconds"] = [$"Duration is only for videos and must be between 0 and {MemoryRules.MaxDurationSeconds:0} seconds."];
        }

        var prefix = KeyPrefix(id, membership.UserId);
        if (!IsValidKey(request.Key, prefix))
        {
            errors["key"] = ["The media key is not valid."];
        }

        if (request.ThumbnailKey is not null && (!IsValidKey(request.ThumbnailKey, prefix) || request.ThumbnailKey == request.Key))
        {
            errors["thumbnailKey"] = ["The thumbnail key is not valid."];
        }

        if (request.AlbumId is { } albumId && !await AlbumExistsAsync(db, id, albumId, ct))
        {
            errors["albumId"] = ["The album does not exist in this space."];
        }

        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        var key = request.Key!;
        if (!await storage.ExistsAsync(key, ct))
        {
            return Invalid("key", "The media was not uploaded.");
        }

        if (request.ThumbnailKey is not null && !await storage.ExistsAsync(request.ThumbnailKey, ct))
        {
            return Invalid("thumbnailKey", "The thumbnail was not uploaded.");
        }

        string[] keys = request.ThumbnailKey is null ? [key] : [key, request.ThumbnailKey];
        if (await KeysInUseAsync(db, keys, ct))
        {
            return Invalid("key", "The media is already in use.");
        }

        var item = new MediaItem
        {
            Id = Guid.NewGuid(),
            SpaceId = id,
            AlbumId = request.AlbumId,
            UploadedById = membership.UserId,
            Kind = kind!.Value,
            ContentType = request.ContentType!,
            SizeBytes = request.SizeBytes!.Value,
            Key = key,
            ThumbnailKey = request.ThumbnailKey,
            Width = request.Width,
            Height = request.Height,
            DurationSeconds = request.DurationSeconds,
            Caption = caption,
            TakenAt = takenAt,
            CreatedAt = now,
        };
        db.MediaItems.Add(item);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            return Invalid("key", "The media is already in use.");
        }

        await TouchAlbumsAsync(db, [item.AlbumId], now, ct);
        await AuditAsync(audit, "memory.media_added", membership.UserId, id, "Media", item.Id, new { item.Kind, item.AlbumId }, ct);
        return Results.Created($"/api/spaces/{id}/memories/media/{item.Id}", await views.MediaAsync(item, membership.UserId, membership.Role, ct));
    }

    private static async Task<bool> KeysInUseAsync(FramilyDbContext db, string[] keys, CancellationToken ct) =>
        await db.MediaItems.AnyAsync(media => keys.Contains(media.Key) || keys.Contains(media.ThumbnailKey!), ct)
        || await db.PostImages.AnyAsync(image => keys.Contains(image.Key), ct)
        || await db.Events.AnyAsync(item => keys.Contains(item.CoverImageKey!), ct);

    private static async Task<IResult> ListMediaAsync(
        Guid id, Guid? albumId, bool? unfiled, DateTimeOffset? from, DateTimeOffset? to, string? order, string? cursor, int? limit,
        HttpContext http, FramilyDbContext db, MemoryViews views, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var descending = true;
        if (order is not null)
        {
            if (string.Equals(order, "asc", StringComparison.OrdinalIgnoreCase))
            {
                descending = false;
            }
            else if (!string.Equals(order, "desc", StringComparison.OrdinalIgnoreCase))
            {
                return Invalid("order", "Order must be asc or desc.");
            }
        }

        if (albumId is not null && unfiled == true)
        {
            return Invalid("unfiled", "Use either albumId or unfiled, not both.");
        }

        var query = db.MediaItems.AsNoTracking().Where(item => item.SpaceId == id && item.DeletedAt == null);
        if (albumId is { } album)
        {
            query = query.Where(item => item.AlbumId == album);
        }
        else if (unfiled == true)
        {
            query = query.Where(item => item.AlbumId == null);
        }

        if (from?.ToUniversalTime() is { } fromUtc)
        {
            query = query.Where(item => item.TakenAt >= fromUtc);
        }

        if (to?.ToUniversalTime() is { } toUtc)
        {
            query = query.Where(item => item.TakenAt < toUtc);
        }

        if (cursor is not null)
        {
            if (!FeedCursor.TryDecode(cursor, out var takenAt, out var lastId))
            {
                return Invalid("cursor", "The cursor is not valid.");
            }

            query = descending
                ? query.Where(item => item.TakenAt < takenAt || (item.TakenAt == takenAt && item.Id.CompareTo(lastId) < 0))
                : query.Where(item => item.TakenAt > takenAt || (item.TakenAt == takenAt && item.Id.CompareTo(lastId) > 0));
        }

        var take = Math.Clamp(limit ?? MemoryRules.DefaultMediaPageSize, 1, MemoryRules.MaxMediaPageSize);
        var rows = await (descending
                ? query.OrderByDescending(item => item.TakenAt).ThenByDescending(item => item.Id)
                : query.OrderBy(item => item.TakenAt).ThenBy(item => item.Id))
            .Take(take + 1)
            .ToListAsync(ct);
        var page = rows.Take(take).ToList();
        var next = rows.Count > take ? FeedCursor.Encode(page[^1].TakenAt, page[^1].Id) : null;
        return Results.Ok(new FeedPage<MediaView>(await views.MediaAsync(page, membership.UserId, membership.Role, ct), next));
    }

    private static async Task<IResult> GetMediaAsync(Guid id, Guid mediaId, HttpContext http, FramilyDbContext db, MemoryViews views, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var item = await FindMediaAsync(db, id, mediaId, false, ct);
        return item is null ? SpaceProblems.NotFound() : Results.Ok(await views.MediaAsync(item, membership.UserId, membership.Role, ct));
    }

    private static async Task<IResult> HighlightsAsync(Guid id, HttpContext http, FramilyDbContext db, MemoryViews views, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var rows = await db.MediaItems
            .AsNoTracking()
            .Where(item => item.SpaceId == id && item.DeletedAt == null && item.Kind == MediaKind.Image)
            .OrderByDescending(item => item.TakenAt)
            .ThenByDescending(item => item.Id)
            .Take(MemoryRules.HighlightCount)
            .ToListAsync(ct);
        return Results.Ok(await views.MediaAsync(rows, membership.UserId, membership.Role, ct));
    }

    private static Dictionary<string, JsonElement> Properties(JsonElement body)
    {
        var properties = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in body.EnumerateObject())
        {
            properties[property.Name] = property.Value;
        }

        return properties;
    }

    private static async Task<IResult> UpdateMediaAsync(
        Guid id, Guid mediaId, JsonElement? payload, HttpContext http, FramilyDbContext db, MemoryViews views, IAuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        if (payload is not { ValueKind: JsonValueKind.Object } body)
        {
            return Invalid("body", "Send a JSON object.");
        }

        var item = await FindMediaAsync(db, id, mediaId, true, ct);
        if (item is null)
        {
            return SpaceProblems.NotFound();
        }

        if (!CanManage(item, membership))
        {
            return SpaceProblems.Forbidden();
        }

        var properties = Properties(body);
        var errors = new Dictionary<string, string[]>();
        var now = clock.GetUtcNow();
        var oldAlbumId = item.AlbumId;
        var newAlbumId = oldAlbumId;
        var newCaption = item.Caption;
        var newTakenAt = item.TakenAt;

        if (properties.TryGetValue("caption", out var captionValue))
        {
            if (captionValue.ValueKind == JsonValueKind.Null)
            {
                newCaption = null;
            }
            else if (captionValue.ValueKind != JsonValueKind.String)
            {
                errors["caption"] = ["Caption must be text or null."];
            }
            else
            {
                var text = captionValue.GetString()!.Trim();
                newCaption = text.Length == 0 ? null : text;
                if (text.Length > MemoryRules.MaxCaptionLength)
                {
                    errors["caption"] = [$"Caption must be at most {MemoryRules.MaxCaptionLength} characters."];
                }
            }
        }

        if (properties.TryGetValue("takenAt", out var takenAtValue))
        {
            if (takenAtValue.ValueKind != JsonValueKind.String || !takenAtValue.TryGetDateTimeOffset(out var parsed))
            {
                errors["takenAt"] = ["takenAt must be an ISO date and cannot be null."];
            }
            else
            {
                newTakenAt = TruncateToMicroseconds(parsed.ToUniversalTime());
                if (TakenAtError(newTakenAt, now) is { } takenAtError)
                {
                    errors["takenAt"] = [takenAtError];
                }
            }
        }

        if (properties.TryGetValue("albumId", out var albumValue))
        {
            if (albumValue.ValueKind == JsonValueKind.Null)
            {
                newAlbumId = null;
            }
            else if (albumValue.ValueKind != JsonValueKind.String || !albumValue.TryGetGuid(out var parsedAlbum))
            {
                errors["albumId"] = ["albumId must be a GUID or null."];
            }
            else if (!await AlbumExistsAsync(db, id, parsedAlbum, ct))
            {
                errors["albumId"] = ["The album does not exist in this space."];
            }
            else
            {
                newAlbumId = parsedAlbum;
            }
        }

        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        var moved = newAlbumId != oldAlbumId;
        item.Caption = newCaption;
        item.TakenAt = newTakenAt;
        item.AlbumId = newAlbumId;
        item.UpdatedAt = now;
        await db.SaveChangesAsync(ct);
        if (moved)
        {
            if (oldAlbumId is { } previous)
            {
                await db.Albums
                    .Where(album => album.Id == previous && album.CoverMediaId == mediaId)
                    .ExecuteUpdateAsync(set => set.SetProperty(album => album.CoverMediaId, (Guid?)null), ct);
            }

            await TouchAlbumsAsync(db, [oldAlbumId, newAlbumId], now, ct);
        }

        await AuditAsync(audit, "memory.media_updated", membership.UserId, id, "Media", mediaId, new { fields = properties.Keys.Order().ToArray(), moved }, ct);
        return Results.Ok(await views.MediaAsync(item, membership.UserId, membership.Role, ct));
    }

    private static async Task<IResult> DeleteMediaAsync(
        Guid id, Guid mediaId, HttpContext http, FramilyDbContext db, IMediaStorage storage, IAuditLog audit, TimeProvider clock,
        ILogger<MemoriesModule> logger, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var item = await FindMediaAsync(db, id, mediaId, true, ct);
        if (item is null)
        {
            return SpaceProblems.NotFound();
        }

        if (!CanManage(item, membership))
        {
            return SpaceProblems.Forbidden();
        }

        var now = clock.GetUtcNow();
        item.DeletedAt = now;
        await db.SaveChangesAsync(ct);
        await db.Albums
            .Where(album => album.CoverMediaId == mediaId)
            .ExecuteUpdateAsync(set => set.SetProperty(album => album.CoverMediaId, (Guid?)null), ct);
        await TouchAlbumsAsync(db, [item.AlbumId], now, ct);
        await DeleteObjectsAsync(storage, logger, [item.Key, item.ThumbnailKey], $"deleted media {mediaId}", ct);
        await AuditAsync(audit, "memory.media_deleted", membership.UserId, id, "Media", mediaId, new { byUploader = item.UploadedById == membership.UserId }, ct);
        return Results.NoContent();
    }

    private static async Task<IResult> RequestRemovalAsync(
        Guid id, Guid mediaId, [FromBody] RemovalRequestBody? request, HttpContext http, FramilyDbContext db, INotifier notifier,
        IAuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var item = await FindMediaAsync(db, id, mediaId, false, ct);
        if (item is null)
        {
            return SpaceProblems.NotFound();
        }

        var reasonText = request?.Reason;
        var reason = string.IsNullOrWhiteSpace(reasonText) ? null : reasonText.Trim();
        if (reason?.Length > MemoryRules.MaxReasonLength)
        {
            return Invalid("reason", $"Reason must be at most {MemoryRules.MaxReasonLength} characters.");
        }

        var pending = await db.RemovalRequests.AnyAsync(row => row.MediaId == mediaId && row.RequesterId == membership.UserId && row.ResolvedAt == null, ct);
        if (pending)
        {
            return SpaceProblems.Problem(StatusCodes.Status409Conflict, "already_requested", "You already asked to remove this media.");
        }

        db.RemovalRequests.Add(new RemovalRequest
        {
            Id = Guid.NewGuid(),
            MediaId = mediaId,
            SpaceId = id,
            RequesterId = membership.UserId,
            Reason = reason,
            CreatedAt = clock.GetUtcNow(),
        });
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            return SpaceProblems.Problem(StatusCodes.Status409Conflict, "already_requested", "You already asked to remove this media.");
        }

        var spaceName = await db.Spaces.Where(space => space.Id == id).Select(space => space.Name).FirstAsync(ct);
        var requesterName = await db.Users.Where(user => user.Id == membership.UserId).Select(user => user.DisplayName).FirstAsync(ct);
        var recipients = await db.SpaceMembers
            .AsNoTracking()
            .Where(member => member.SpaceId == id && member.UserId != membership.UserId && (member.Role == SpaceRole.Admin || member.Role == SpaceRole.Owner || member.UserId == item.UploadedById))
            .Select(member => member.UserId)
            .ToListAsync(ct);
        await notifier.NotifyAsync(recipients, MemoryRules.Types.RemovalRequested, new RemovalRequestedPayload(mediaId, spaceName, requesterName), id, ct);
        await AuditAsync(audit, "memory.removal_requested", membership.UserId, id, "Media", mediaId, new { hasReason = reason is not null }, ct);
        return Results.Accepted();
    }
}
