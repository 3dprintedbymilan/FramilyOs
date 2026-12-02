using Framily.Api.Modules.Accounts;
using Framily.Api.Modules.Expenses;
using Framily.Api.Modules.Lists;
using Framily.Api.Modules.Memories;
using Framily.Api.Modules.Spaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Framily.Api.Modules.Trips;

public static class TripRules
{
    public const string ModuleKey = "trips";
    public const int MaxNameLength = 80;
    public const int MaxDestinationLength = 100;
    public const int MaxDescriptionLength = 1000;
    public const int MaxTripDays = 60;
    public const int MaxTripsPerSpace = 100;
    public const int MaxItineraryItemsPerTrip = 300;
    public const int MaxItemTitleLength = 100;
    public const int MaxItemLocationLength = 150;
    public const int MaxItemNotesLength = 1000;
    public const int MaxUrlLength = 500;
    public const int MaxBookingsPerTrip = 200;
    public const int MaxProviderLength = 100;
    public const int MaxConfirmationCodeLength = 40;
    public const long MaxCostCents = ExpenseRules.MaxAmountMinor;
    public const int MaxYearsAhead = 10;
    public const string DefaultCurrency = "EUR";
    public static readonly DateOnly EarliestDate = new(2000, 1, 1);
    public static readonly int[] ReminderDays = [7, 1];

    public static class Types
    {
        public const string Invited = "trip.invited";
        public const string Updated = "trip.updated";
        public const string Reminder = "trip.reminder";
    }
}

public enum TripStatus
{
    Planning = 0,
    Booked = 1,
    Ongoing = 2,
    Done = 3,
    Cancelled = 4,
}

public enum ItineraryKind
{
    Activity = 0,
    Transport = 1,
    Stay = 2,
    Food = 3,
    Other = 4,
}

public enum BookingKind
{
    Flight = 0,
    Train = 1,
    Hotel = 2,
    Car = 3,
    Activity = 4,
    Other = 5,
}

public enum BookingStatus
{
    Idea = 0,
    Booked = 1,
    Cancelled = 2,
}

public sealed class Trip
{
    public Guid Id { get; init; }
    public Guid SpaceId { get; init; }
    public Guid? CreatedById { get; set; }
    public string Name { get; set; } = "";
    public string? Destination { get; set; }
    public DateOnly? StartDate { get; set; }
    public DateOnly? EndDate { get; set; }
    public string? Description { get; set; }
    public Guid? CoverMediaItemId { get; set; }
    public TripStatus Status { get; set; }
    public long? BudgetCents { get; set; }
    public string Currency { get; set; } = TripRules.DefaultCurrency;
    public DateOnly SortDate { get; set; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
}

public sealed class TripParticipant
{
    public Guid TripId { get; init; }
    public Guid UserId { get; init; }
    public Guid? AddedById { get; init; }
    public DateTimeOffset JoinedAt { get; init; }
}

public sealed class ItineraryItem
{
    public Guid Id { get; init; }
    public Guid TripId { get; init; }
    public DateOnly Day { get; set; }
    public TimeOnly? StartTime { get; set; }
    public TimeOnly? EndTime { get; set; }
    public string Title { get; set; } = "";
    public string? Location { get; set; }
    public string? Notes { get; set; }
    public string? Url { get; set; }
    public ItineraryKind Kind { get; set; }
    public int Position { get; set; }
    public Guid? CreatedById { get; set; }
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed class Booking
{
    public Guid Id { get; init; }
    public Guid TripId { get; init; }
    public BookingKind Kind { get; set; }
    public string Title { get; set; } = "";
    public string? Provider { get; set; }
    public string? ConfirmationCode { get; set; }
    public DateTimeOffset? StartsAt { get; set; }
    public DateTimeOffset? EndsAt { get; set; }
    public string? Location { get; set; }
    public string? Url { get; set; }
    public long? CostCents { get; set; }
    public string Currency { get; set; } = TripRules.DefaultCurrency;
    public Guid? PaidById { get; set; }
    public Guid? SharedExpenseId { get; set; }
    public string? Notes { get; set; }
    public BookingStatus Status { get; set; }
    public Guid? CreatedById { get; set; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class TripConfiguration : IEntityTypeConfiguration<Trip>
{
    public void Configure(EntityTypeBuilder<Trip> builder)
    {
        builder.ToTable("trips");
        builder.HasKey(trip => trip.Id);
        builder.Property(trip => trip.Name).HasMaxLength(TripRules.MaxNameLength).IsRequired();
        builder.Property(trip => trip.Destination).HasMaxLength(TripRules.MaxDestinationLength);
        builder.Property(trip => trip.Description).HasMaxLength(TripRules.MaxDescriptionLength);
        builder.Property(trip => trip.StartDate).HasColumnType("date");
        builder.Property(trip => trip.EndDate).HasColumnType("date");
        builder.Property(trip => trip.SortDate).HasColumnType("date");
        builder.Property(trip => trip.Status).HasConversion<string>().HasMaxLength(16);
        builder.Property(trip => trip.Currency).HasMaxLength(3).IsRequired();
        builder.HasOne<Space>().WithMany().HasForeignKey(trip => trip.SpaceId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<FramilyUser>().WithMany().HasForeignKey(trip => trip.CreatedById).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<MediaItem>().WithMany().HasForeignKey(trip => trip.CoverMediaItemId).OnDelete(DeleteBehavior.SetNull);
        builder.HasMany<SharedList>().WithOne().HasForeignKey(list => list.TripId).OnDelete(DeleteBehavior.SetNull);
        builder.HasIndex(trip => new { trip.SpaceId, trip.SortDate, trip.Id }).HasFilter("\"DeletedAt\" IS NULL");
        builder.HasIndex(trip => trip.CreatedById);
        builder.HasIndex(trip => trip.StartDate).HasFilter("\"DeletedAt\" IS NULL AND \"StartDate\" IS NOT NULL");
    }
}

public sealed class TripParticipantConfiguration : IEntityTypeConfiguration<TripParticipant>
{
    public void Configure(EntityTypeBuilder<TripParticipant> builder)
    {
        builder.ToTable("trip_participants");
        builder.HasKey(participant => new { participant.TripId, participant.UserId });
        builder.HasOne<Trip>().WithMany().HasForeignKey(participant => participant.TripId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<FramilyUser>().WithMany().HasForeignKey(participant => participant.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<FramilyUser>().WithMany().HasForeignKey(participant => participant.AddedById).OnDelete(DeleteBehavior.SetNull);
        builder.HasIndex(participant => participant.UserId);
    }
}

public sealed class ItineraryItemConfiguration : IEntityTypeConfiguration<ItineraryItem>
{
    public void Configure(EntityTypeBuilder<ItineraryItem> builder)
    {
        builder.ToTable("trip_itinerary_items");
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Day).HasColumnType("date");
        builder.Property(item => item.StartTime).HasColumnType("time without time zone");
        builder.Property(item => item.EndTime).HasColumnType("time without time zone");
        builder.Property(item => item.Title).HasMaxLength(TripRules.MaxItemTitleLength).IsRequired();
        builder.Property(item => item.Location).HasMaxLength(TripRules.MaxItemLocationLength);
        builder.Property(item => item.Notes).HasMaxLength(TripRules.MaxItemNotesLength);
        builder.Property(item => item.Url).HasMaxLength(TripRules.MaxUrlLength);
        builder.Property(item => item.Kind).HasConversion<string>().HasMaxLength(16);
        builder.HasOne<Trip>().WithMany().HasForeignKey(item => item.TripId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<FramilyUser>().WithMany().HasForeignKey(item => item.CreatedById).OnDelete(DeleteBehavior.SetNull);
        builder.HasIndex(item => new { item.TripId, item.Day, item.Position });
        builder.HasIndex(item => item.CreatedById);
    }
}

public sealed class BookingConfiguration : IEntityTypeConfiguration<Booking>
{
    public void Configure(EntityTypeBuilder<Booking> builder)
    {
        builder.ToTable("trip_bookings", table =>
        {
            table.HasCheckConstraint("CK_trip_bookings_cost_not_negative", "\"CostCents\" IS NULL OR \"CostCents\" >= 0");
        });
        builder.HasKey(booking => booking.Id);
        builder.Property(booking => booking.Kind).HasConversion<string>().HasMaxLength(16);
        builder.Property(booking => booking.Status).HasConversion<string>().HasMaxLength(16);
        builder.Property(booking => booking.Title).HasMaxLength(TripRules.MaxItemTitleLength).IsRequired();
        builder.Property(booking => booking.Provider).HasMaxLength(TripRules.MaxProviderLength);
        builder.Property(booking => booking.ConfirmationCode).HasMaxLength(TripRules.MaxConfirmationCodeLength);
        builder.Property(booking => booking.Location).HasMaxLength(TripRules.MaxItemLocationLength);
        builder.Property(booking => booking.Url).HasMaxLength(TripRules.MaxUrlLength);
        builder.Property(booking => booking.Notes).HasMaxLength(TripRules.MaxItemNotesLength);
        builder.Property(booking => booking.Currency).HasMaxLength(3).IsRequired();
        builder.HasOne<Trip>().WithMany().HasForeignKey(booking => booking.TripId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<FramilyUser>().WithMany().HasForeignKey(booking => booking.CreatedById).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<FramilyUser>().WithMany().HasForeignKey(booking => booking.PaidById).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<Expense>().WithMany().HasForeignKey(booking => booking.SharedExpenseId).OnDelete(DeleteBehavior.SetNull);
        builder.HasIndex(booking => new { booking.TripId, booking.StartsAt, booking.Id });
        builder.HasIndex(booking => booking.CreatedById);
        builder.HasIndex(booking => booking.PaidById);
        builder.HasIndex(booking => booking.SharedExpenseId);
    }
}
