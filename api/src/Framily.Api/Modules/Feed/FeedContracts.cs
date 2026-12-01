namespace Framily.Api.Modules.Feed;

public sealed record CreatePostRequest(string? Text, string[]? ImageKeys);

public sealed record EditTextRequest(string? Text);

public sealed record MediaUploadRequest(string? ContentType, long? SizeBytes, string? Purpose = null);

public sealed record CommentNotificationPayload(Guid PostId, Guid CommentId, string SpaceName, string CommenterName, string Excerpt);

public sealed record AuthorView(Guid UserId, string DisplayName, bool HasAvatar);

public sealed record ImageView(string Key, string Url);

public sealed record ReactionView(string Emoji, int Count, bool ReactedByMe);

public sealed record PostView(
    Guid Id,
    Guid SpaceId,
    AuthorView Author,
    string Text,
    IReadOnlyList<ImageView> Images,
    DateTimeOffset CreatedAt,
    DateTimeOffset? EditedAt,
    IReadOnlyList<ReactionView> Reactions,
    int CommentCount);

public sealed record CommentView(
    Guid Id,
    Guid PostId,
    AuthorView Author,
    string Text,
    DateTimeOffset CreatedAt,
    DateTimeOffset? EditedAt,
    IReadOnlyList<ReactionView> Reactions);

public sealed record UpdateItem(PostView Post, string SpaceName);

public sealed record FeedPage<T>(IReadOnlyList<T> Items, string? NextCursor);
