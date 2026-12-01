using System.Text.RegularExpressions;
using Framily.Api.Modules.Accounts;
using Framily.Api.Modules.Spaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Framily.Api.Modules.Events;

public static partial class EventRules
{
    public const string ModuleKey = "events";
    public const int MaxTitleLength = 120;
    public const int MaxDescriptionLength = 2000;
    public const int MaxLocationLength = 200;
    public const int MaxCapacity = 1000;
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 50;
    public const int DefaultUpcomingSize = 10;
    public const int MaxUpcomingSize = 30;
    public const int MaxRangeDays = 62;
    public const int MaxRangeItems = 500;
    public static readonly TimeSpan MaxPastStart = TimeSpan.FromDays(1);

    public static class Types
    {
        public const string Invited = "event.invited";
        public const string Reminder = "event.reminder";
        public const string Updated = "event.updated";
        public const string Cancelled = "event.cancelled";
    }

    [GeneratedRegex("^[0-9a-f]{32}$")]
    public static partial Regex KeyIdPattern();
}

public enum RsvpStatus
{
    Going = 0,
    Maybe = 1,
    Declined = 2,
}

public sealed class Event
{
    public Guid Id { get; init; }
    public Guid SpaceId { get; init; }
    public Guid CreatedById { get; init; }
    public string Title { get; set; } = "";
    public string? Description { get; set; }
    public DateTimeOffset StartsAt { get; set; }
    public DateTimeOffset? EndsAt { get; set; }
    public string TimeZone { get; set; } = "UTC";
    public bool AllDay { get; set; }
    public string? Location { get; set; }
    public string? CoverImageKey { get; set; }
    public int? Capacity { get; set; }
    public bool RsvpClosed { get; set; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? UpdatedAt { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
    public DateTimeOffset? Reminder24hSentAt { get; set; }
    public DateTimeOffset? Reminder1hSentAt { get; set; }
}

public sealed class EventRsvp
{
    public Guid EventId { get; init; }
    public Guid UserId { get; init; }
    public RsvpStatus Status { get; set; }
    public DateTimeOffset RespondedAt { get; set; }
}

public sealed class EventExclusion
{
    public Guid EventId { get; init; }
    public Guid UserId { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed class EventConfiguration : IEntityTypeConfiguration<Event>
{
    public void Configure(EntityTypeBuilder<Event> builder)
    {
        builder.ToTable("events");
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Title).HasMaxLength(EventRules.MaxTitleLength).IsRequired();
        builder.Property(item => item.Description).HasMaxLength(EventRules.MaxDescriptionLength);
        builder.Property(item => item.TimeZone).HasMaxLength(64).IsRequired();
        builder.Property(item => item.Location).HasMaxLength(EventRules.MaxLocationLength);
        builder.Property(item => item.CoverImageKey).HasMaxLength(300);
        builder.HasOne<Space>().WithMany().HasForeignKey(item => item.SpaceId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<FramilyUser>().WithMany().HasForeignKey(item => item.CreatedById).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(item => new { item.SpaceId, item.StartsAt, item.Id }).HasFilter("\"DeletedAt\" IS NULL");
        builder.HasIndex(item => item.StartsAt).HasFilter("\"DeletedAt\" IS NULL");
        builder.HasIndex(item => item.CreatedById);
        builder.HasIndex(item => item.CoverImageKey).IsUnique().HasFilter("\"CoverImageKey\" IS NOT NULL");
    }
}

public sealed class EventRsvpConfiguration : IEntityTypeConfiguration<EventRsvp>
{
    public void Configure(EntityTypeBuilder<EventRsvp> builder)
    {
        builder.ToTable("event_rsvps");
        builder.HasKey(rsvp => new { rsvp.EventId, rsvp.UserId });
        builder.Property(rsvp => rsvp.Status).HasConversion<string>().HasMaxLength(16);
        builder.HasOne<Event>().WithMany().HasForeignKey(rsvp => rsvp.EventId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<FramilyUser>().WithMany().HasForeignKey(rsvp => rsvp.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(rsvp => rsvp.UserId);
    }
}

public sealed class EventExclusionConfiguration : IEntityTypeConfiguration<EventExclusion>
{
    public void Configure(EntityTypeBuilder<EventExclusion> builder)
    {
        builder.ToTable("event_exclusions");
        builder.HasKey(exclusion => new { exclusion.EventId, exclusion.UserId });
        builder.HasOne<Event>().WithMany().HasForeignKey(exclusion => exclusion.EventId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<FramilyUser>().WithMany().HasForeignKey(exclusion => exclusion.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(exclusion => exclusion.UserId);
    }
}

public static class EventTimeZones
{
    private static readonly Regex IanaShape = new("^[A-Za-z][A-Za-z0-9_+\\-]*(/[A-Za-z0-9_+\\-]+)*$", RegexOptions.CultureInvariant);

    public static bool IsValid(string? id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 64 || !IanaShape.IsMatch(id))
        {
            return false;
        }

        if (Resolves(id))
        {
            return true;
        }

        return TimeZoneInfo.TryConvertIanaIdToWindowsId(id, out var windowsId) && Resolves(windowsId);
    }

    private static bool Resolves(string id)
    {
        try
        {
            TimeZoneInfo.FindSystemTimeZoneById(id);
            return true;
        }
        catch (Exception exception) when (exception is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return false;
        }
    }
}
