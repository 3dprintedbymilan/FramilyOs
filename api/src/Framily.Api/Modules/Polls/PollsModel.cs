using Framily.Api.Modules.Accounts;
using Framily.Api.Modules.Spaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Framily.Api.Modules.Polls;

public static class PollRules
{
    public const string ModuleKey = "polls";
    public const int MaxQuestionLength = 200;
    public const int MaxDescriptionLength = 500;
    public const int MaxOptionTextLength = 100;
    public const int MinOptions = 2;
    public const int MaxOptions = 12;
    public const int MaxListedVoters = 50;
    public const int MaxYearsAhead = 10;
    public static readonly DateOnly EarliestDate = new(2000, 1, 1);

    public static class Types
    {
        public const string PollCreated = "poll.created";
    }
}

public enum PollKind
{
    Single = 0,
    Multiple = 1,
}

public enum PollOptionType
{
    Text = 0,
    Date = 1,
}

public sealed class Poll
{
    public Guid Id { get; init; }
    public Guid SpaceId { get; init; }
    public Guid? CreatedById { get; set; }
    public string Question { get; set; } = "";
    public string? Description { get; set; }
    public PollKind Kind { get; init; }
    public PollOptionType OptionType { get; init; }
    public bool AllowAddOptions { get; set; }
    public bool Anonymous { get; init; }
    public DateTimeOffset? ClosesAt { get; set; }
    public DateTimeOffset? ClosedAt { get; set; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? DeletedAt { get; set; }
    public List<PollOption> Options { get; init; } = [];
}

public sealed class PollOption
{
    public Guid Id { get; init; }
    public Guid PollId { get; init; }
    public int Position { get; init; }
    public string? Text { get; init; }
    public DateOnly? Date { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed class PollVote
{
    public Guid Id { get; init; }
    public Guid PollId { get; init; }
    public Guid OptionId { get; init; }
    public Guid UserId { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed class PollConfiguration : IEntityTypeConfiguration<Poll>
{
    public void Configure(EntityTypeBuilder<Poll> builder)
    {
        builder.ToTable("polls");
        builder.HasKey(poll => poll.Id);
        builder.Property(poll => poll.Question).HasMaxLength(PollRules.MaxQuestionLength).IsRequired();
        builder.Property(poll => poll.Description).HasMaxLength(PollRules.MaxDescriptionLength);
        builder.Property(poll => poll.Kind).HasConversion<string>().HasMaxLength(16);
        builder.Property(poll => poll.OptionType).HasConversion<string>().HasMaxLength(16);
        builder.HasOne<Space>().WithMany().HasForeignKey(poll => poll.SpaceId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<FramilyUser>().WithMany().HasForeignKey(poll => poll.CreatedById).OnDelete(DeleteBehavior.SetNull);
        builder.HasMany(poll => poll.Options).WithOne().HasForeignKey(option => option.PollId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(poll => new { poll.SpaceId, poll.CreatedAt, poll.Id }).IsDescending(false, true, true).HasFilter("\"DeletedAt\" IS NULL");
        builder.HasIndex(poll => poll.CreatedById);
    }
}

public sealed class PollOptionConfiguration : IEntityTypeConfiguration<PollOption>
{
    public void Configure(EntityTypeBuilder<PollOption> builder)
    {
        builder.ToTable("poll_options");
        builder.HasKey(option => option.Id);
        builder.Property(option => option.Text).HasMaxLength(PollRules.MaxOptionTextLength);
        builder.Property(option => option.Date).HasColumnType("date");
        builder.HasIndex(option => new { option.PollId, option.Position }).IsUnique();
    }
}

public sealed class PollVoteConfiguration : IEntityTypeConfiguration<PollVote>
{
    public void Configure(EntityTypeBuilder<PollVote> builder)
    {
        builder.ToTable("poll_votes");
        builder.HasKey(vote => vote.Id);
        builder.HasOne<Poll>().WithMany().HasForeignKey(vote => vote.PollId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<PollOption>().WithMany().HasForeignKey(vote => vote.OptionId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<FramilyUser>().WithMany().HasForeignKey(vote => vote.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(vote => new { vote.PollId, vote.OptionId, vote.UserId }).IsUnique();
        builder.HasIndex(vote => new { vote.OptionId, vote.CreatedAt, vote.Id });
        builder.HasIndex(vote => new { vote.UserId, vote.PollId });
    }
}
