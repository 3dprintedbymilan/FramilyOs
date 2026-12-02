using Framily.Api.Modules.Accounts;
using Framily.Api.Modules.Spaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Framily.Api.Modules.Calendar;

public static class CalendarRules
{
    public const string ModuleKey = "calendar";
    public const int MaxTitleLength = 80;
    public const int MaxNotesLength = 300;
    public const int MaxDatesPerSpace = 200;
    public const int MaxRangeDays = 93;
    public const int DefaultRangeDays = 30;
    public const int FeedDaysBack = 30;
    public const int FeedDaysAhead = 365;
    public const int MaxFeedEvents = 2000;
    public const int MaxRangeEvents = 500;
    public const int MaxYearsAhead = 50;
    public const int FeedTokenBytes = 32;
    public const string FeedRateLimitPolicy = "calendar-feed";
    public static readonly DateOnly EarliestDate = new(1900, 1, 1);
    public static readonly int[] AllowedRemindDays = [0, 1, 7];
    public static readonly int[] BirthdayRemindDays = [1, 0];

    public static class Types
    {
        public const string BirthdayUpcoming = "birthday.upcoming";
        public const string DateUpcoming = "date.upcoming";
    }

    public static class ItemTypes
    {
        public const string Event = "event";
        public const string Birthday = "birthday";
        public const string ImportantDate = "important_date";
        public const string External = "external";
        public const string ListItem = "list_item";
        public const string Trip = "trip";
        public const string TripItem = "trip_item";
        public const string Festival = "festival";
    }
}

public enum ImportantDateKind
{
    Anniversary = 0,
    Milestone = 1,
    Custom = 2,
}

public sealed class ImportantDate
{
    public Guid Id { get; init; }
    public Guid SpaceId { get; init; }
    public Guid? CreatedById { get; set; }
    public string Title { get; set; } = "";
    public DateOnly Date { get; set; }
    public ImportantDateKind Kind { get; set; }
    public bool RepeatsYearly { get; set; }
    public int RemindDaysBefore { get; set; }
    public string? Notes { get; set; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? UpdatedAt { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
}

public sealed class CalendarFeed
{
    public Guid UserId { get; init; }
    public required string TokenHash { get; set; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? RotatedAt { get; set; }
}

public sealed class CalendarReminderLog
{
    public required string Kind { get; init; }
    public Guid TargetId { get; init; }
    public Guid SpaceId { get; init; }
    public DateOnly OccursOn { get; init; }
    public int DaysBefore { get; init; }
    public Guid RecipientId { get; init; }
    public DateTimeOffset SentAt { get; init; }
}

public sealed class ImportantDateConfiguration : IEntityTypeConfiguration<ImportantDate>
{
    public void Configure(EntityTypeBuilder<ImportantDate> builder)
    {
        builder.ToTable("important_dates");
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Title).HasMaxLength(CalendarRules.MaxTitleLength).IsRequired();
        builder.Property(item => item.Notes).HasMaxLength(CalendarRules.MaxNotesLength);
        builder.Property(item => item.Date).HasColumnType("date");
        builder.Property(item => item.Kind).HasConversion<string>().HasMaxLength(16);
        builder.HasOne<Space>().WithMany().HasForeignKey(item => item.SpaceId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<FramilyUser>().WithMany().HasForeignKey(item => item.CreatedById).OnDelete(DeleteBehavior.SetNull);
        builder.HasIndex(item => item.SpaceId).HasFilter("\"DeletedAt\" IS NULL");
        builder.HasIndex(item => item.CreatedById);
    }
}

public sealed class CalendarFeedConfiguration : IEntityTypeConfiguration<CalendarFeed>
{
    public void Configure(EntityTypeBuilder<CalendarFeed> builder)
    {
        builder.ToTable("calendar_feeds");
        builder.HasKey(feed => feed.UserId);
        builder.Property(feed => feed.TokenHash).HasMaxLength(64).IsRequired();
        builder.HasOne<FramilyUser>().WithOne().HasForeignKey<CalendarFeed>(feed => feed.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(feed => feed.TokenHash).IsUnique();
    }
}

public sealed class CalendarReminderLogConfiguration : IEntityTypeConfiguration<CalendarReminderLog>
{
    public void Configure(EntityTypeBuilder<CalendarReminderLog> builder)
    {
        builder.ToTable("calendar_reminder_logs");
        builder.HasKey(log => new { log.Kind, log.TargetId, log.SpaceId, log.OccursOn, log.DaysBefore, log.RecipientId });
        builder.Property(log => log.Kind).HasMaxLength(16);
        builder.Property(log => log.OccursOn).HasColumnType("date");
        builder.HasOne<FramilyUser>().WithMany().HasForeignKey(log => log.RecipientId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Space>().WithMany().HasForeignKey(log => log.SpaceId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(log => log.OccursOn);
    }
}

public static class CalendarDates
{
    public static DateOnly Occurrence(DateOnly original, int year) =>
        original is { Month: 2, Day: 29 } && !DateTime.IsLeapYear(year)
            ? new DateOnly(year, 2, 28)
            : new DateOnly(year, original.Month, original.Day);

    public static IEnumerable<DateOnly> OccurrencesBetween(DateOnly original, bool repeatsYearly, DateOnly from, DateOnly to)
    {
        if (!repeatsYearly)
        {
            if (original >= from && original <= to)
            {
                yield return original;
            }

            yield break;
        }

        for (var year = Math.Max(from.Year, original.Year); year <= to.Year; year++)
        {
            var occurrence = Occurrence(original, year);
            if (occurrence >= from && occurrence <= to)
            {
                yield return occurrence;
            }
        }
    }

    public static DateOnly? NextOccurrence(DateOnly original, bool repeatsYearly, DateOnly today)
    {
        if (!repeatsYearly)
        {
            return original >= today ? original : null;
        }

        var year = Math.Max(today.Year, original.Year);
        var occurrence = Occurrence(original, year);
        return occurrence >= today ? occurrence : Occurrence(original, year + 1);
    }

    public static DateOnly Today(TimeProvider clock) => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
}
