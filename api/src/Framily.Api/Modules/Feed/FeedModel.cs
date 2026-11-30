using Framily.Api.Modules.Accounts;
using Framily.Api.Modules.Spaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Framily.Api.Modules.Feed;

public static class FeedRules
{
    public const string ModuleKey = "feed";
    public const int MaxPostLength = 2000;
    public const int MaxCommentLength = 1000;
    public const int MaxImages = 4;
    public const int NotificationExcerptLength = 140;
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 50;
    public const string PostTarget = "post";
    public const string CommentTarget = "comment";

    public static readonly IReadOnlyList<string> Emojis =
        ["❤️", "\U0001F602", "\U0001F44D", "\U0001F62E", "\U0001F622", "\U0001F389"];

    public static bool IsAllowedEmoji(string? emoji) => emoji is not null && Emojis.Contains(emoji);
}

public sealed class Post
{
    public Guid Id { get; init; }
    public Guid SpaceId { get; init; }
    public Guid AuthorId { get; init; }
    public string Text { get; set; } = "";
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? EditedAt { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
    public List<PostImage> Images { get; init; } = [];
}

public sealed class PostImage
{
    public Guid PostId { get; init; }
    public int Order { get; init; }
    public required string Key { get; init; }
}

public sealed class Comment
{
    public Guid Id { get; init; }
    public Guid PostId { get; init; }
    public Guid SpaceId { get; init; }
    public Guid AuthorId { get; init; }
    public string Text { get; set; } = "";
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? EditedAt { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
}

public sealed class Reaction
{
    public Guid Id { get; init; }
    public Guid SpaceId { get; init; }
    public required string TargetType { get; init; }
    public Guid TargetId { get; init; }
    public Guid UserId { get; init; }
    public required string Emoji { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed class PostConfiguration : IEntityTypeConfiguration<Post>
{
    public void Configure(EntityTypeBuilder<Post> builder)
    {
        builder.ToTable("feed_posts");
        builder.HasKey(post => post.Id);
        builder.Property(post => post.Text).HasMaxLength(FeedRules.MaxPostLength).IsRequired();
        builder.HasOne<Space>().WithMany().HasForeignKey(post => post.SpaceId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<FramilyUser>().WithMany().HasForeignKey(post => post.AuthorId).OnDelete(DeleteBehavior.Cascade);
        builder.HasMany(post => post.Images).WithOne().HasForeignKey(image => image.PostId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(post => new { post.SpaceId, post.CreatedAt, post.Id })
            .IsDescending(false, true, true)
            .HasFilter("\"DeletedAt\" IS NULL");
        builder.HasIndex(post => post.AuthorId);
    }
}

public sealed class PostImageConfiguration : IEntityTypeConfiguration<PostImage>
{
    public void Configure(EntityTypeBuilder<PostImage> builder)
    {
        builder.ToTable("feed_post_images");
        builder.HasKey(image => new { image.PostId, image.Order });
        builder.Property(image => image.Key).HasMaxLength(300).IsRequired();
        builder.HasIndex(image => image.Key).IsUnique();
    }
}

public sealed class CommentConfiguration : IEntityTypeConfiguration<Comment>
{
    public void Configure(EntityTypeBuilder<Comment> builder)
    {
        builder.ToTable("feed_comments");
        builder.HasKey(comment => comment.Id);
        builder.Property(comment => comment.Text).HasMaxLength(FeedRules.MaxCommentLength).IsRequired();
        builder.HasOne<Post>().WithMany().HasForeignKey(comment => comment.PostId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<FramilyUser>().WithMany().HasForeignKey(comment => comment.AuthorId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(comment => new { comment.PostId, comment.CreatedAt, comment.Id }).HasFilter("\"DeletedAt\" IS NULL");
        builder.HasIndex(comment => comment.AuthorId);
    }
}

public sealed class ReactionConfiguration : IEntityTypeConfiguration<Reaction>
{
    public void Configure(EntityTypeBuilder<Reaction> builder)
    {
        builder.ToTable("feed_reactions");
        builder.HasKey(reaction => reaction.Id);
        builder.Property(reaction => reaction.TargetType).HasMaxLength(10).IsRequired();
        builder.Property(reaction => reaction.Emoji).HasMaxLength(16).IsRequired();
        builder.HasOne<Space>().WithMany().HasForeignKey(reaction => reaction.SpaceId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<FramilyUser>().WithMany().HasForeignKey(reaction => reaction.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(reaction => new { reaction.TargetType, reaction.TargetId, reaction.UserId, reaction.Emoji }).IsUnique();
    }
}
