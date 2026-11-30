using Framily.Api.Modules.Accounts;
using Framily.Api.Shared.Persistence;
using Framily.Api.Shared.Storage;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Modules.Feed;

public sealed class FeedPersonalData(FramilyDbContext db, IMediaStorage storage, ILogger<FeedPersonalData> logger) : IPersonalDataSource
{
    public string Name => "Feed";

    public async Task<object?> ExportAsync(Guid userId, CancellationToken cancellationToken)
    {
        var posts = await db.Posts
            .AsNoTracking()
            .Where(post => post.AuthorId == userId && post.DeletedAt == null)
            .OrderBy(post => post.CreatedAt)
            .Select(post => new
            {
                post.Id,
                post.SpaceId,
                post.Text,
                post.CreatedAt,
                post.EditedAt,
                ImageKeys = post.Images.OrderBy(image => image.Order).Select(image => image.Key).ToList(),
            })
            .ToListAsync(cancellationToken);
        var comments = await db.Comments
            .AsNoTracking()
            .Where(comment => comment.AuthorId == userId && comment.DeletedAt == null)
            .OrderBy(comment => comment.CreatedAt)
            .Select(comment => new { comment.Id, comment.PostId, comment.SpaceId, comment.Text, comment.CreatedAt, comment.EditedAt })
            .ToListAsync(cancellationToken);
        var reactions = await db.Reactions
            .AsNoTracking()
            .Where(reaction => reaction.UserId == userId)
            .OrderBy(reaction => reaction.CreatedAt)
            .Select(reaction => new { reaction.SpaceId, reaction.TargetType, reaction.TargetId, reaction.Emoji, reaction.CreatedAt })
            .ToListAsync(cancellationToken);
        return new { Posts = posts, Comments = comments, Reactions = reactions };
    }

    public async Task DeleteAsync(Guid userId, CancellationToken cancellationToken)
    {
        var keys = await db.PostImages
            .Where(image => db.Posts.Any(post => post.Id == image.PostId && post.AuthorId == userId))
            .Select(image => image.Key)
            .ToListAsync(cancellationToken);

        var postIds = db.Posts.Where(post => post.AuthorId == userId).Select(post => post.Id);
        var commentIds = db.Comments
            .Where(comment => comment.AuthorId == userId || postIds.Contains(comment.PostId))
            .Select(comment => comment.Id);
        await db.Reactions
            .Where(reaction => reaction.UserId == userId
                || (reaction.TargetType == FeedRules.PostTarget && postIds.Contains(reaction.TargetId))
                || (reaction.TargetType == FeedRules.CommentTarget && commentIds.Contains(reaction.TargetId)))
            .ExecuteDeleteAsync(cancellationToken);
        await db.Comments.Where(comment => comment.AuthorId == userId).ExecuteDeleteAsync(cancellationToken);
        await db.Posts.Where(post => post.AuthorId == userId).ExecuteDeleteAsync(cancellationToken);

        foreach (var key in keys)
        {
            try
            {
                await storage.DeleteAsync(key, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning(exception, "Could not delete image object {Key} while deleting an account", key);
            }
        }
    }
}
