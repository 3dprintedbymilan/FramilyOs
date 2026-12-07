using Framily.Api.Modules.Accounts;
using Framily.Api.Modules.Spaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Framily.Api.Modules.Lists;

public static class ListRules
{
    public const string ModuleKey = "lists";
    public const int MaxTitleLength = 80;
    public const int MaxDescriptionLength = 300;
    public const int MaxItemTextLength = 200;
    public const int MaxNoteLength = 500;
    public const int MaxUrlLength = 500;
    public const int MaxItemsPerList = 500;
    public const int MaxListsPerSpace = 100;
    public const long MaxPriceCents = 100_000_000_000;
    public const string DefaultCurrency = "EUR";
    public const int MaxYearsAhead = 50;
    public static readonly DateOnly EarliestDate = new(2000, 1, 1);

    public static class Types
    {
        public const string ItemAssigned = "list.item_assigned";
    }
}

public enum ListKind
{
    Checklist = 0,
    BucketList = 1,
    Wishlist = 2,
    Shopping = 3,
    Packing = 4,
    Custom = 5,
}

public sealed class SharedList
{
    public Guid Id { get; init; }
    public Guid SpaceId { get; init; }
    public Guid? CreatedById { get; set; }
    public Guid? WishlistOwnerId { get; init; }
    public Guid? TripId { get; set; }
    public string Title { get; set; } = "";
    public string? Description { get; set; }
    public ListKind Kind { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? ArchivedAt { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
    public List<SharedListItem> Items { get; init; } = [];
}

public sealed class SharedListItem
{
    public Guid Id { get; init; }
    public Guid ListId { get; init; }
    public string Text { get; set; } = "";
    public string? Note { get; set; }
    public string? Url { get; set; }
    public long? PriceCents { get; set; }
    public string? Currency { get; set; }
    public bool Done { get; set; }
    public DateTimeOffset? DoneAt { get; set; }
    public Guid? DoneById { get; set; }
    public int Position { get; set; }
    public Guid? AssigneeId { get; set; }
    public DateOnly? DueDate { get; set; }
    public Guid? CreatedById { get; set; }
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed class ItemReservation
{
    public Guid ItemId { get; init; }
    public Guid UserId { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed class SharedListConfiguration : IEntityTypeConfiguration<SharedList>
{
    public void Configure(EntityTypeBuilder<SharedList> builder)
    {
        builder.ToTable("lists");
        builder.HasKey(list => list.Id);
        builder.Property(list => list.Title).HasMaxLength(ListRules.MaxTitleLength).IsRequired();
        builder.Property(list => list.Description).HasMaxLength(ListRules.MaxDescriptionLength);
        builder.Property(list => list.Kind).HasConversion<string>().HasMaxLength(16);
        builder.HasOne<Space>().WithMany().HasForeignKey(list => list.SpaceId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<FramilyUser>().WithMany().HasForeignKey(list => list.CreatedById).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<FramilyUser>().WithMany().HasForeignKey(list => list.WishlistOwnerId).OnDelete(DeleteBehavior.Cascade);
        builder.HasMany(list => list.Items).WithOne().HasForeignKey(item => item.ListId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(list => new { list.SpaceId, list.CreatedAt, list.Id }).IsDescending(false, true, true).HasFilter("\"DeletedAt\" IS NULL");
        builder.HasIndex(list => list.CreatedById);
        builder.HasIndex(list => list.WishlistOwnerId);
        builder.HasIndex(list => list.TripId).HasFilter("\"TripId\" IS NOT NULL");
    }
}

public sealed class SharedListItemConfiguration : IEntityTypeConfiguration<SharedListItem>
{
    public void Configure(EntityTypeBuilder<SharedListItem> builder)
    {
        builder.ToTable("list_items");
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Text).HasMaxLength(ListRules.MaxItemTextLength).IsRequired();
        builder.Property(item => item.Note).HasMaxLength(ListRules.MaxNoteLength);
        builder.Property(item => item.Url).HasMaxLength(ListRules.MaxUrlLength);
        builder.Property(item => item.Currency).HasMaxLength(3);
        builder.Property(item => item.DueDate).HasColumnType("date");
        builder.HasOne<FramilyUser>().WithMany().HasForeignKey(item => item.CreatedById).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<FramilyUser>().WithMany().HasForeignKey(item => item.AssigneeId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<FramilyUser>().WithMany().HasForeignKey(item => item.DoneById).OnDelete(DeleteBehavior.SetNull);
        builder.HasIndex(item => new { item.ListId, item.Position });
        builder.HasIndex(item => item.DueDate).HasFilter("\"DueDate\" IS NOT NULL AND \"Done\" = FALSE");
        builder.HasIndex(item => item.CreatedById);
    }
}

public sealed class ItemReservationConfiguration : IEntityTypeConfiguration<ItemReservation>
{
    public void Configure(EntityTypeBuilder<ItemReservation> builder)
    {
        builder.ToTable("list_reservations");
        builder.HasKey(reservation => reservation.ItemId);
        builder.HasOne<SharedListItem>().WithOne().HasForeignKey<ItemReservation>(reservation => reservation.ItemId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<FramilyUser>().WithMany().HasForeignKey(reservation => reservation.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(reservation => reservation.UserId);
    }
}
