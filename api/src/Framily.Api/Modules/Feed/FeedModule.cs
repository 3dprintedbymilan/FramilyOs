using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using Framily.Api.Modules.Spaces;
using Framily.Api.Shared.Audit;
using Framily.Api.Shared.Notifications;
using Framily.Api.Shared.Persistence;
using Framily.Api.Shared.Storage;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Accounts = Framily.Api.Modules.Accounts;

namespace Framily.Api.Modules.Feed;

public sealed partial class FeedModule : FramilyModule
{
    private static readonly string[] UploadImageTypes = ["image/jpeg", "image/png", "image/webp", "image/heic"];

    public override string Name => "Feed";

    public override void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<FeedViews>();
        services.AddScoped<Accounts.IPersonalDataSource, FeedPersonalData>();
    }

    public override void MapRootEndpoints(IEndpointRouteBuilder app)
    {
        var space = app.MapGroup("/api/spaces/{id:guid}").RequireAuthorization();

        space.MapPost("/media/upload-url", CreateUploadUrl).RequireSpaceRole(SpaceRole.Member);

        var feed = space.MapGroup("/feed");
        feed.MapPost("/posts", CreatePostAsync).RequireSpaceModule(FeedRules.ModuleKey);
        feed.MapGet("/posts", ListPostsAsync).RequireSpaceModule(FeedRules.ModuleKey);
        feed.MapGet("/posts/{postId:guid}", GetPostAsync).RequireSpaceModule(FeedRules.ModuleKey);
        feed.MapPut("/posts/{postId:guid}", EditPostAsync).RequireSpaceModule(FeedRules.ModuleKey);
        feed.MapDelete("/posts/{postId:guid}", DeletePostAsync).RequireSpaceModule(FeedRules.ModuleKey);
        feed.MapPost("/posts/{postId:guid}/comments", CreateCommentAsync).RequireSpaceModule(FeedRules.ModuleKey);
        feed.MapGet("/posts/{postId:guid}/comments", ListCommentsAsync).RequireSpaceModule(FeedRules.ModuleKey);
        feed.MapPut("/comments/{commentId:guid}", EditCommentAsync).RequireSpaceModule(FeedRules.ModuleKey);
        feed.MapDelete("/comments/{commentId:guid}", DeleteCommentAsync).RequireSpaceModule(FeedRules.ModuleKey);
        feed.MapPut("/posts/{postId:guid}/reactions/{emoji}", (Guid postId, string emoji, HttpContext http, FramilyDbContext db, TimeProvider clock, CancellationToken ct) =>
            ReactAsync(FeedRules.PostTarget, postId, emoji, true, http, db, clock, ct)).RequireSpaceModule(FeedRules.ModuleKey);
        feed.MapDelete("/posts/{postId:guid}/reactions/{emoji}", (Guid postId, string emoji, HttpContext http, FramilyDbContext db, TimeProvider clock, CancellationToken ct) =>
            ReactAsync(FeedRules.PostTarget, postId, emoji, false, http, db, clock, ct)).RequireSpaceModule(FeedRules.ModuleKey);
        feed.MapPut("/comments/{commentId:guid}/reactions/{emoji}", (Guid commentId, string emoji, HttpContext http, FramilyDbContext db, TimeProvider clock, CancellationToken ct) =>
            ReactAsync(FeedRules.CommentTarget, commentId, emoji, true, http, db, clock, ct)).RequireSpaceModule(FeedRules.ModuleKey);
        feed.MapDelete("/comments/{commentId:guid}/reactions/{emoji}", (Guid commentId, string emoji, HttpContext http, FramilyDbContext db, TimeProvider clock, CancellationToken ct) =>
            ReactAsync(FeedRules.CommentTarget, commentId, emoji, false, http, db, clock, ct)).RequireSpaceModule(FeedRules.ModuleKey);

        app.MapGet("/api/feed/updates", ListUpdatesAsync).RequireAuthorization();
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

    private static IResult CreateUploadUrl(
        Guid id, MediaUploadRequest request, HttpContext http, IMediaStorage storage, IOptions<StorageOptions> options)
    {
        var settings = options.Value;
        var size = request.SizeBytes ?? 0;
        switch (request.Purpose?.ToLowerInvariant())
        {
            case null or "post":
                if (request.ContentType is null || !UploadImageTypes.Contains(request.ContentType))
                {
                    return Invalid("contentType", "Choose a JPEG, PNG, WebP or HEIC image.");
                }

                if (size < 1 || size > settings.MaxImageBytes)
                {
                    return Invalid("sizeBytes", $"Image must be between 1 byte and {settings.MaxImageBytes / (1024 * 1024)} MB.");
                }

                break;
            case "memory":
                if (MediaRules.IsImage(request.ContentType))
                {
                    if (size < 1 || size > settings.MaxImageBytes)
                    {
                        return Invalid("sizeBytes", $"Image must be between 1 byte and {settings.MaxImageBytes / (1024 * 1024)} MB.");
                    }
                }
                else if (MediaRules.IsVideo(request.ContentType))
                {
                    if (size < 1 || size > settings.MaxVideoBytes)
                    {
                        return Invalid("sizeBytes", $"Video must be between 1 byte and {settings.MaxVideoBytes / (1024 * 1024)} MB.");
                    }
                }
                else
                {
                    return Invalid("contentType", "Choose a JPEG, PNG, WebP or HEIC image, or an MP4, QuickTime or WebM video.");
                }

                break;
            case "memory-thumbnail":
                if (!MediaRules.IsThumbnail(request.ContentType))
                {
                    return Invalid("contentType", "A thumbnail must be a JPEG or WebP image.");
                }

                if (size < 1 || size > MediaRules.MaxThumbnailBytes)
                {
                    return Invalid("sizeBytes", "A thumbnail must be between 1 byte and 1 MB.");
                }

                break;
            default:
                return Invalid("purpose", "Purpose must be post, memory or memory-thumbnail.");
        }

        var membership = http.GetSpaceMembership();
        var key = $"{KeyPrefix(id, membership.UserId)}{Guid.NewGuid():N}";
        var upload = storage.CreateUploadUrl(key, request.ContentType!,request.SizeBytes!.Value, TimeSpan.FromMinutes(10));
        return Results.Ok(new
        {
            url = upload.Url,
            key = upload.Key,
            expiresAt = upload.ExpiresAt,
            headers = upload.Headers ?? new Dictionary<string, string>(),
        });
    }

    private static async Task<IResult> CreatePostAsync(
        Guid id, CreatePostRequest request, HttpContext http, FramilyDbContext db, IMediaStorage storage, FeedViews views, IAuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var text = request.Text?.Trim() ?? "";
        var keys = request.ImageKeys ?? [];
        if (text.Length > FeedRules.MaxPostLength)
        {
            return Invalid("text", $"Text must be at most {FeedRules.MaxPostLength} characters.");
        }

        if (keys.Length > FeedRules.MaxImages)
        {
            return Invalid("imageKeys", $"At most {FeedRules.MaxImages} images are allowed.");
        }

        if (text.Length == 0 && keys.Length == 0)
        {
            return Invalid("text", "Write something or add an image.");
        }

        var prefix = KeyPrefix(id, membership.UserId);
        if (keys.Distinct().Count() != keys.Length
            || keys.Any(key => key is null || !key.StartsWith(prefix, StringComparison.Ordinal) || !KeyIdPattern().IsMatch(key[prefix.Length..])))
        {
            return Invalid("imageKeys", "One or more image keys are not valid.");
        }

        foreach (var key in keys)
        {
            if (!await storage.ExistsAsync(key, ct))
            {
                return Invalid("imageKeys", "An image was not uploaded.");
            }
        }

        if (keys.Length > 0
            && (await db.PostImages.AnyAsync(image => keys.Contains(image.Key), ct)
                || await db.MediaItems.AnyAsync(media => keys.Contains(media.Key) || keys.Contains(media.ThumbnailKey!), ct)))
        {
            return Invalid("imageKeys", "An image is already used by another post.");
        }

        var post = new Post { Id = Guid.NewGuid(), SpaceId = id, AuthorId = membership.UserId, Text = text, CreatedAt = clock.GetUtcNow() };
        post.Images.AddRange(keys.Select((key, order) => new PostImage { PostId = post.Id, Order = order, Key = key }));
        db.Posts.Add(post);
        await db.SaveChangesAsync(ct);
        await AuditAsync(audit, "feed.post_created", membership.UserId, id, "Post", post.Id, new { images = keys.Length }, ct);

        var view = (await views.PostsAsync([post], membership.UserId, ct))[0];
        return Results.Created($"/api/spaces/{id}/feed/posts/{post.Id}", view);
    }

    private static async Task<IResult> ListPostsAsync(
        Guid id, string? cursor, int? limit, HttpContext http, FramilyDbContext db, FeedViews views, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var query = db.Posts.AsNoTracking().Include(post => post.Images).Where(post => post.SpaceId == id && post.DeletedAt == null);
        return await PostPageAsync(query, cursor, limit, membership.UserId, views, null, ct);
    }

    private static async Task<IResult> PostPageAsync(
        IQueryable<Post> query, string? cursor, int? limit, Guid viewerId, FeedViews views, IReadOnlyDictionary<Guid, string>? spaceNames, CancellationToken ct)
    {
        if (cursor is not null)
        {
            if (!FeedCursor.TryDecode(cursor, out var createdAt, out var lastId))
            {
                return Invalid("cursor", "The cursor is not valid.");
            }

            query = query.Where(post => post.CreatedAt < createdAt || (post.CreatedAt == createdAt && post.Id.CompareTo(lastId) < 0));
        }

        var take = FeedCursor.ClampLimit(limit);
        var rows = await query.OrderByDescending(post => post.CreatedAt).ThenByDescending(post => post.Id).Take(take + 1).ToListAsync(ct);
        var more = rows.Count > take;
        var page = rows.Take(take).ToList();
        var next = more ? FeedCursor.Encode(page[^1].CreatedAt, page[^1].Id) : null;
        var items = await views.PostsAsync(page, viewerId, ct);
        if (spaceNames is null)
        {
            return Results.Ok(new FeedPage<PostView>(items, next));
        }

        return Results.Ok(new FeedPage<UpdateItem>(items.Select(item => new UpdateItem(item, spaceNames[item.SpaceId])).ToList(), next));
    }

    private static async Task<IResult> ListUpdatesAsync(
        string? cursor, int? limit, HttpContext http, FramilyDbContext db, FeedViews views, CancellationToken ct)
    {
        var userId = Guid.Parse(http.User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        var mine = await db.SpaceMembers
            .AsNoTracking()
            .Where(member => member.UserId == userId)
            .Join(db.Spaces, member => member.SpaceId, space => space.Id, (member, space) => new { space.Id, space.Name, space.Type })
            .ToListAsync(ct);
        var ids = mine.Select(row => row.Id).ToList();
        var overrides = await db.SpaceModuleSettings
            .AsNoTracking()
            .Where(setting => setting.Key == FeedRules.ModuleKey && ids.Contains(setting.SpaceId))
            .ToDictionaryAsync(setting => setting.SpaceId, setting => setting.Enabled, ct);
        var enabled = mine
            .Where(row => overrides.TryGetValue(row.Id, out var on) ? on : SpaceModuleCatalog.IsEnabledByDefault(row.Type, FeedRules.ModuleKey))
            .ToDictionary(row => row.Id, row => row.Name);
        var enabledIds = enabled.Keys.ToList();

        var query = db.Posts.AsNoTracking().Include(post => post.Images).Where(post => enabledIds.Contains(post.SpaceId) && post.DeletedAt == null);
        return await PostPageAsync(query, cursor, limit, userId, views, enabled, ct);
    }

    private static async Task<Post?> FindPostAsync(FramilyDbContext db, Guid spaceId, Guid postId, bool track, CancellationToken ct)
    {
        var query = db.Posts.Include(post => post.Images).Where(post => post.Id == postId && post.SpaceId == spaceId && post.DeletedAt == null);
        return await (track ? query : query.AsNoTracking()).FirstOrDefaultAsync(ct);
    }

    private static async Task<IResult> GetPostAsync(Guid id, Guid postId, HttpContext http, FramilyDbContext db, FeedViews views, CancellationToken ct)
    {
        var post = await FindPostAsync(db, id, postId, false, ct);
        return post is null
            ? SpaceProblems.NotFound()
            : Results.Ok((await views.PostsAsync([post], http.GetSpaceMembership().UserId, ct))[0]);
    }

    private static async Task<IResult> EditPostAsync(
        Guid id, Guid postId, EditTextRequest request, HttpContext http, FramilyDbContext db, FeedViews views, IAuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var post = await FindPostAsync(db, id, postId, true, ct);
        if (post is null)
        {
            return SpaceProblems.NotFound();
        }

        if (post.AuthorId != membership.UserId)
        {
            return SpaceProblems.Forbidden();
        }

        var text = request.Text?.Trim() ?? "";
        if (text.Length > FeedRules.MaxPostLength)
        {
            return Invalid("text", $"Text must be at most {FeedRules.MaxPostLength} characters.");
        }

        if (text.Length == 0 && post.Images.Count == 0)
        {
            return Invalid("text", "A post without images needs text.");
        }

        post.Text = text;
        post.EditedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await AuditAsync(audit, "feed.post_edited", membership.UserId, id, "Post", post.Id, null, ct);
        return Results.Ok((await views.PostsAsync([post], membership.UserId, ct))[0]);
    }

    private static async Task<IResult> DeletePostAsync(
        Guid id, Guid postId, HttpContext http, FramilyDbContext db, IMediaStorage storage, IAuditLog audit, TimeProvider clock, ILogger<FeedModule> logger, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var post = await FindPostAsync(db, id, postId, true, ct);
        if (post is null)
        {
            return SpaceProblems.NotFound();
        }

        if (post.AuthorId != membership.UserId && membership.Role < SpaceRole.Admin)
        {
            return SpaceProblems.Forbidden();
        }

        var now = clock.GetUtcNow();
        post.DeletedAt = now;
        await db.SaveChangesAsync(ct);
        var commentIds = db.Comments.Where(comment => comment.PostId == postId).Select(comment => comment.Id);
        await db.Reactions
            .Where(reaction => (reaction.TargetType == FeedRules.PostTarget && reaction.TargetId == postId)
                || (reaction.TargetType == FeedRules.CommentTarget && commentIds.Contains(reaction.TargetId)))
            .ExecuteDeleteAsync(ct);
        await db.Comments
            .Where(comment => comment.PostId == postId && comment.DeletedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(comment => comment.DeletedAt, now), ct);

        foreach (var image in post.Images)
        {
            try
            {
                await storage.DeleteAsync(image.Key, ct);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning(exception, "Could not delete image object {Key} of deleted post {PostId}", image.Key, postId);
            }
        }

        await AuditAsync(audit, "feed.post_deleted", membership.UserId, id, "Post", postId, new { byAuthor = post.AuthorId == membership.UserId, images = post.Images.Count }, ct);
        return Results.NoContent();
    }

    private static Task<Comment?> FindCommentAsync(FramilyDbContext db, Guid spaceId, Guid commentId, bool track, CancellationToken ct)
    {
        var query = db.Comments.Where(comment => comment.Id == commentId && comment.SpaceId == spaceId && comment.DeletedAt == null);
        return (track ? query : query.AsNoTracking()).FirstOrDefaultAsync(ct);
    }

    private static async Task NotifyPostAuthorAsync(
        FramilyDbContext db, INotifier notifier, ILogger<FeedModule> logger, Guid spaceId, Guid postId, Guid postAuthorId, Comment comment, CancellationToken ct)
    {
        if (postAuthorId == comment.AuthorId)
        {
            return;
        }

        try
        {
            var stillMember = await db.SpaceMembers.AnyAsync(member => member.SpaceId == spaceId && member.UserId == postAuthorId, ct);
            if (!stillMember)
            {
                return;
            }

            var spaceName = await db.Spaces.Where(space => space.Id == spaceId).Select(space => space.Name).FirstAsync(ct);
            var commenterName = await db.Users.Where(user => user.Id == comment.AuthorId).Select(user => user.DisplayName).FirstAsync(ct);
            var excerpt = comment.Text.Length <= FeedRules.NotificationExcerptLength ? comment.Text : comment.Text[..(FeedRules.NotificationExcerptLength - 1)] + "…";
            await notifier.NotifyAsync([postAuthorId], NotificationTypes.FeedComment, new CommentNotificationPayload(postId, comment.Id, spaceName, commenterName, excerpt), spaceId, ct);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "Could not notify the author of post {PostId} about comment {CommentId}", postId, comment.Id);
        }
    }

    private static async Task<IResult> CreateCommentAsync(
        Guid id, Guid postId, EditTextRequest request, HttpContext http, FramilyDbContext db, FeedViews views, IAuditLog audit, INotifier notifier,
        TimeProvider clock, ILogger<FeedModule> logger, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var postAuthorId = await db.Posts
            .Where(post => post.Id == postId && post.SpaceId == id && post.DeletedAt == null)
            .Select(post => (Guid?)post.AuthorId)
            .FirstOrDefaultAsync(ct);
        if (postAuthorId is null)
        {
            return SpaceProblems.NotFound();
        }

        var text = request.Text?.Trim() ?? "";
        if (text.Length is < 1 or > FeedRules.MaxCommentLength)
        {
            return Invalid("text", $"Comment must be 1 to {FeedRules.MaxCommentLength} characters.");
        }

        var comment = new Comment { Id = Guid.NewGuid(), PostId = postId, SpaceId = id, AuthorId = membership.UserId, Text = text, CreatedAt = clock.GetUtcNow() };
        db.Comments.Add(comment);
        await db.SaveChangesAsync(ct);
        await AuditAsync(audit, "feed.comment_created", membership.UserId, id, "Comment", comment.Id, new { postId }, ct);
        await NotifyPostAuthorAsync(db, notifier, logger, id, postId, postAuthorId.Value, comment, ct);
        return Results.Created($"/api/spaces/{id}/feed/posts/{postId}/comments", (await views.CommentsAsync([comment], membership.UserId, ct))[0]);
    }

    private static async Task<IResult> ListCommentsAsync(
        Guid id, Guid postId, string? cursor, int? limit, HttpContext http, FramilyDbContext db, FeedViews views, CancellationToken ct)
    {
        if (!await db.Posts.AnyAsync(post => post.Id == postId && post.SpaceId == id && post.DeletedAt == null, ct))
        {
            return SpaceProblems.NotFound();
        }

        var query = db.Comments.AsNoTracking().Where(comment => comment.PostId == postId && comment.DeletedAt == null);
        if (cursor is not null)
        {
            if (!FeedCursor.TryDecode(cursor, out var createdAt, out var lastId))
            {
                return Invalid("cursor", "The cursor is not valid.");
            }

            query = query.Where(comment => comment.CreatedAt > createdAt || (comment.CreatedAt == createdAt && comment.Id.CompareTo(lastId) > 0));
        }

        var take = FeedCursor.ClampLimit(limit);
        var rows = await query.OrderBy(comment => comment.CreatedAt).ThenBy(comment => comment.Id).Take(take + 1).ToListAsync(ct);
        var more = rows.Count > take;
        var page = rows.Take(take).ToList();
        var next = more ? FeedCursor.Encode(page[^1].CreatedAt, page[^1].Id) : null;
        return Results.Ok(new FeedPage<CommentView>(await views.CommentsAsync(page, http.GetSpaceMembership().UserId, ct), next));
    }

    private static async Task<IResult> EditCommentAsync(
        Guid id, Guid commentId, EditTextRequest request, HttpContext http, FramilyDbContext db, FeedViews views, TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var comment = await FindCommentAsync(db, id, commentId, true, ct);
        if (comment is null)
        {
            return SpaceProblems.NotFound();
        }

        if (comment.AuthorId != membership.UserId)
        {
            return SpaceProblems.Forbidden();
        }

        var text = request.Text?.Trim() ?? "";
        if (text.Length is < 1 or > FeedRules.MaxCommentLength)
        {
            return Invalid("text", $"Comment must be 1 to {FeedRules.MaxCommentLength} characters.");
        }

        comment.Text = text;
        comment.EditedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        return Results.Ok((await views.CommentsAsync([comment], membership.UserId, ct))[0]);
    }

    private static async Task<IResult> DeleteCommentAsync(
        Guid id, Guid commentId, HttpContext http, FramilyDbContext db, IAuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var comment = await FindCommentAsync(db, id, commentId, true, ct);
        if (comment is null)
        {
            return SpaceProblems.NotFound();
        }

        if (comment.AuthorId != membership.UserId && membership.Role < SpaceRole.Admin)
        {
            return SpaceProblems.Forbidden();
        }

        comment.DeletedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await db.Reactions.Where(reaction => reaction.TargetType == FeedRules.CommentTarget && reaction.TargetId == commentId).ExecuteDeleteAsync(ct);
        await AuditAsync(audit, "feed.comment_deleted", membership.UserId, id, "Comment", commentId, new { comment.PostId }, ct);
        return Results.NoContent();
    }

    private static async Task<IResult> ReactAsync(
        string targetType, Guid targetId, string emoji, bool add, HttpContext http, FramilyDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var spaceId = membership.SpaceId;
        if (!FeedRules.IsAllowedEmoji(emoji))
        {
            return SpaceProblems.Problem(StatusCodes.Status400BadRequest, "invalid_emoji", "This emoji is not allowed.");
        }

        var exists = targetType == FeedRules.PostTarget
            ? await db.Posts.AnyAsync(post => post.Id == targetId && post.SpaceId == spaceId && post.DeletedAt == null, ct)
            : await db.Comments.AnyAsync(comment => comment.Id == targetId && comment.SpaceId == spaceId && comment.DeletedAt == null, ct);
        if (!exists)
        {
            return SpaceProblems.NotFound();
        }

        var mine = db.Reactions.Where(reaction =>
            reaction.TargetType == targetType && reaction.TargetId == targetId && reaction.UserId == membership.UserId && reaction.Emoji == emoji);
        if (!add)
        {
            await mine.ExecuteDeleteAsync(ct);
            return Results.NoContent();
        }

        if (!await mine.AnyAsync(ct))
        {
            db.Reactions.Add(new Reaction
            {
                Id = Guid.NewGuid(),
                SpaceId = spaceId,
                TargetType = targetType,
                TargetId = targetId,
                UserId = membership.UserId,
                Emoji = emoji,
                CreatedAt = clock.GetUtcNow(),
            });
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
            }
        }

        return Results.NoContent();
    }
}
