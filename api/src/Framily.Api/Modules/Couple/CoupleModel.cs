using Framily.Api.Modules.Accounts;
using Framily.Api.Modules.Events;
using Framily.Api.Modules.Spaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Framily.Api.Modules.Couple;

public static class CoupleRules
{
    public const string ModuleKey = "couple";
    public const int MaxNicknameLength = 40;
    public const int MaxTimelineTitleLength = 100;
    public const int MaxTimelineBodyLength = 2000;
    public const int MaxMediaPerEntry = 10;
    public const int MaxEntriesPerSpace = 5000;
    public const int MaxNoteTitleLength = 80;
    public const int MaxNoteBodyLength = 5000;
    public const int MaxNotesPerAuthor = 1000;
    public const int MaxDateNightTitleLength = 100;
    public const int MaxDateNightNotesLength = 1000;
    public const int MaxDateNightLocationLength = 200;
    public const long MaxCostCents = 100_000_000_000;
    public const int MaxDateNightsPerSpace = 500;
    public const int MinDurationMinutes = 15;
    public const int MaxDurationMinutes = 1440;
    public const int DefaultDurationMinutes = 120;
    public const int UpcomingCount = 5;
    public const int MaxYearsAhead = 5;
    public const int UpcomingWindowDays = 120;
    public const int RecentTimelineCount = 3;
    public const int AnniversaryRemindDays = 7;
    public const string AnniversaryTitle = "Anniversary";
    public const string NoteProtectionPurpose = "Framily.Couple.Notes.v1";
    public static readonly int[] MilestoneDayMarks = [100, 200, 365, 500, 1000, 2000];
    public static readonly int[] MilestoneReminderDays = [7, 1, 0];

    public static class Types
    {
        public const string InfoUpdated = "couple.info_updated";
        public const string MilestoneUpcoming = "couple.milestone_upcoming";
        public const string Ended = "couple.ended";
        public const string TimelineAdded = "couple.timeline_added";
    }

    public const string MilestoneReminderKind = "milestone";
}

public enum TimelineKind
{
    Moment = 0,
    Trip = 1,
    Milestone = 2,
    Photo = 3,
    Note = 4,
}

public enum NoteVisibility
{
    Mine = 0,
    Shared = 1,
}

public enum DateNightStatus
{
    Idea = 0,
    Planned = 1,
    Done = 2,
}

public sealed class CoupleInfo
{
    public Guid SpaceId { get; init; }
    public DateOnly? StartDate { get; set; }
    public string? Nickname { get; set; }
    public Guid? AnniversaryDateId { get; set; }
    public Guid? UpdatedById { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class CoupleTimelineEntry
{
    public Guid Id { get; init; }
    public Guid SpaceId { get; init; }
    public Guid? CreatedById { get; set; }
    public string Title { get; set; } = "";
    public string? Body { get; set; }
    public DateOnly Date { get; set; }
    public TimelineKind Kind { get; set; }
    public Guid[] MediaItemIds { get; set; } = [];
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? UpdatedAt { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
}

public sealed class CoupleNote
{
    public Guid Id { get; init; }
    public Guid SpaceId { get; init; }
    public Guid? AuthorId { get; set; }
    public string? TitleCipher { get; set; }
    public required string BodyCipher { get; set; }
    public NoteVisibility Visibility { get; set; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? UpdatedAt { get; set; }
}

public sealed class CoupleDateNight
{
    public Guid Id { get; init; }
    public Guid SpaceId { get; init; }
    public Guid? CreatedById { get; set; }
    public string Title { get; set; } = "";
    public string? Notes { get; set; }
    public string? Location { get; set; }
    public long? EstimatedCostCents { get; set; }
    public DateNightStatus Status { get; set; }
    public DateTimeOffset? PlannedFor { get; set; }
    public Guid? EventId { get; set; }
    public int? Rating { get; set; }
    public DateTimeOffset? DoneAt { get; set; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? UpdatedAt { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
}

public sealed class CoupleInfoConfiguration : IEntityTypeConfiguration<CoupleInfo>
{
    public void Configure(EntityTypeBuilder<CoupleInfo> builder)
    {
        builder.ToTable("couple_infos");
        builder.HasKey(info => info.SpaceId);
        builder.Property(info => info.StartDate).HasColumnType("date");
        builder.Property(info => info.Nickname).HasMaxLength(CoupleRules.MaxNicknameLength);
        builder.HasOne<Space>().WithOne().HasForeignKey<CoupleInfo>(info => info.SpaceId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<FramilyUser>().WithMany().HasForeignKey(info => info.UpdatedById).OnDelete(DeleteBehavior.SetNull);
        builder.HasIndex(info => info.UpdatedById);
    }
}

public sealed class CoupleTimelineEntryConfiguration : IEntityTypeConfiguration<CoupleTimelineEntry>
{
    public void Configure(EntityTypeBuilder<CoupleTimelineEntry> builder)
    {
        builder.ToTable("couple_timeline_entries");
        builder.HasKey(entry => entry.Id);
        builder.Property(entry => entry.Title).HasMaxLength(CoupleRules.MaxTimelineTitleLength).IsRequired();
        builder.Property(entry => entry.Body).HasMaxLength(CoupleRules.MaxTimelineBodyLength);
        builder.Property(entry => entry.Date).HasColumnType("date");
        builder.Property(entry => entry.Kind).HasConversion<string>().HasMaxLength(16);
        builder.HasOne<Space>().WithMany().HasForeignKey(entry => entry.SpaceId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<FramilyUser>().WithMany().HasForeignKey(entry => entry.CreatedById).OnDelete(DeleteBehavior.SetNull);
        builder.HasIndex(entry => new { entry.SpaceId, entry.Date, entry.Id }).IsDescending(false, true, true).HasFilter("\"DeletedAt\" IS NULL");
        builder.HasIndex(entry => entry.CreatedById);
    }
}

public sealed class CoupleNoteConfiguration : IEntityTypeConfiguration<CoupleNote>
{
    public void Configure(EntityTypeBuilder<CoupleNote> builder)
    {
        builder.ToTable("couple_notes");
        builder.HasKey(note => note.Id);
        builder.Property(note => note.Visibility).HasConversion<string>().HasMaxLength(8);
        builder.HasOne<Space>().WithMany().HasForeignKey(note => note.SpaceId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<FramilyUser>().WithMany().HasForeignKey(note => note.AuthorId).OnDelete(DeleteBehavior.SetNull);
        builder.HasIndex(note => new { note.SpaceId, note.AuthorId });
        builder.HasIndex(note => note.AuthorId);
    }
}

public sealed class CoupleDateNightConfiguration : IEntityTypeConfiguration<CoupleDateNight>
{
    public void Configure(EntityTypeBuilder<CoupleDateNight> builder)
    {
        builder.ToTable("couple_date_nights");
        builder.HasKey(idea => idea.Id);
        builder.Property(idea => idea.Title).HasMaxLength(CoupleRules.MaxDateNightTitleLength).IsRequired();
        builder.Property(idea => idea.Notes).HasMaxLength(CoupleRules.MaxDateNightNotesLength);
        builder.Property(idea => idea.Location).HasMaxLength(CoupleRules.MaxDateNightLocationLength);
        builder.Property(idea => idea.Status).HasConversion<string>().HasMaxLength(8);
        builder.HasOne<Space>().WithMany().HasForeignKey(idea => idea.SpaceId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<FramilyUser>().WithMany().HasForeignKey(idea => idea.CreatedById).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<Event>().WithMany().HasForeignKey(idea => idea.EventId).OnDelete(DeleteBehavior.SetNull);
        builder.HasIndex(idea => new { idea.SpaceId, idea.CreatedAt, idea.Id }).IsDescending(false, true, true).HasFilter("\"DeletedAt\" IS NULL");
        builder.HasIndex(idea => idea.CreatedById);
        builder.HasIndex(idea => idea.EventId);
    }
}
