using System.Buffers.Text;
using System.Text;
using Framily.Api.Shared.Persistence;
using Framily.Api.Shared.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Framily.Api.Modules.Feed;

public static class FeedCursor
{
    public static string Encode(DateTimeOffset createdAt, Guid id) =>
        Base64Url.EncodeToString(Encoding.UTF8.GetBytes($"{createdAt.UtcTicks}.{id:N}"));

    public static bool TryDecode(string? cursor, out DateTimeOffset createdAt, out Guid id)
    {
        createdAt = default;
        id = default;
        try
        {
            var parts = Encoding.UTF8.GetString(Base64Url.DecodeFromChars(cursor)).Split('.');
            if (parts.Length != 2 || !long.TryParse(parts[0], out var ticks) || !Guid.TryParseExact(parts[1], "N", out id)
                || ticks < 0 || ticks > DateTime.MaxValue.Ticks)
            {
                return false;
            }

            createdAt = new DateTimeOffset(ticks, TimeSpan.Zero);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    public static int ClampLimit(int? limit) => Math.Clamp(limit ?? FeedRules.DefaultPageSize, 1, FeedRules.MaxPageSize);
}

public sealed class FeedViews(FramilyDbContext db, IMediaStorage storage, IOptions<StorageOptions> storageOptions)
{

    public async Task<List<PostView>> PostsAsync(IReadOnlyList<Post> posts, Guid viewerId, CancellationToken cancellationToken)
    {
        if (posts.Count == 0)
        {
            return [];
        }

        var postIds = posts.Select(post => post.Id).ToList();
        var authors = await AuthorsAsync(posts.Select(post => post.AuthorId), cancellationToken);
        var reactions = await ReactionsAsync(FeedRules.PostTarget, postIds, viewerId, cancellationToken);
        var commentCounts = await db.Comments
            .Where(comment => postIds.Contains(comment.PostId) && comment.DeletedAt == null)
            .GroupBy(comment => comment.PostId)
            .Select(group => new { PostId = group.Key, Count = group.Count() })
            .ToDictionaryAsync(row => row.PostId, row => row.Count, cancellationToken);

        return posts.Select(post => new PostView(
            post.Id,
            post.SpaceId,
            authors[post.AuthorId],
            post.Text,
            post.Images.OrderBy(image => image.Order).Select(image => new ImageView(image.Key, storage.CreateDownloadUrl(image.Key, storageOptions.Value.DownloadUrlLifetime).ToString())).ToList(),
            post.CreatedAt,
            post.EditedAt,
            reactions.GetValueOrDefault(post.Id) ?? [],
            commentCounts.GetValueOrDefault(post.Id))).ToList();
    }

    public async Task<List<CommentView>> CommentsAsync(IReadOnlyList<Comment> comments, Guid viewerId, CancellationToken cancellationToken)
    {
        if (comments.Count == 0)
        {
            return [];
        }

        var authors = await AuthorsAsync(comments.Select(comment => comment.AuthorId), cancellationToken);
        var reactions = await ReactionsAsync(FeedRules.CommentTarget, comments.Select(comment => comment.Id).ToList(), viewerId, cancellationToken);
        return comments.Select(comment => new CommentView(
            comment.Id,
            comment.PostId,
            authors[comment.AuthorId],
            comment.Text,
            comment.CreatedAt,
            comment.EditedAt,
            reactions.GetValueOrDefault(comment.Id) ?? [])).ToList();
    }

    private async Task<Dictionary<Guid, AuthorView>> AuthorsAsync(IEnumerable<Guid> userIds, CancellationToken cancellationToken)
    {
        var ids = userIds.Distinct().ToList();
        return await db.Users
            .AsNoTracking()
            .Where(user => ids.Contains(user.Id))
            .Select(user => new AuthorView(user.Id, user.DisplayName, user.AvatarKey != null))
            .ToDictionaryAsync(author => author.UserId, cancellationToken);
    }

    private async Task<Dictionary<Guid, List<ReactionView>>> ReactionsAsync(
        string targetType, IReadOnlyList<Guid> targetIds, Guid viewerId, CancellationToken cancellationToken)
    {
        var rows = await db.Reactions
            .AsNoTracking()
            .Where(reaction => reaction.TargetType == targetType && targetIds.Contains(reaction.TargetId))
            .GroupBy(reaction => new { reaction.TargetId, reaction.Emoji })
            .Select(group => new { group.Key.TargetId, group.Key.Emoji, Count = group.Count(), Mine = group.Any(reaction => reaction.UserId == viewerId) })
            .ToListAsync(cancellationToken);
        return rows
            .GroupBy(row => row.TargetId)
            .ToDictionary(
                group => group.Key,
                group => group
                    .OrderByDescending(row => row.Count)
                    .ThenBy(row => row.Emoji, StringComparer.Ordinal)
                    .Select(row => new ReactionView(row.Emoji, row.Count, row.Mine))
                    .ToList());
    }
}
