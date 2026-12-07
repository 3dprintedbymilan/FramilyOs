using Framily.Api.Modules.Accounts;
using Framily.Api.Modules.Spaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Framily.Api.Modules.Trips;

public static class RestaurantRules
{
    public const int MaxNameLength = 100;
    public const int MaxCuisineLength = 40;
    public const int MaxCityLength = 60;
    public const int MaxNotesLength = 500;
    public const int MaxPerSpace = 200;
    public const int MinSearchLength = 2;
    public const int MaxSearchLength = 100;
}

public enum RestaurantStatus
{
    Wishlist = 0,
    Visited = 1,
}

public sealed class Restaurant
{
    public Guid Id { get; init; }
    public Guid SpaceId { get; init; }
    public Guid? TripId { get; set; }
    public Guid? CreatedById { get; set; }
    public string Name { get; set; } = "";
    public string? Cuisine { get; set; }
    public string? City { get; set; }
    public string? Url { get; set; }
    public string? Notes { get; set; }
    public int? PriceLevel { get; set; }
    public RestaurantStatus Status { get; set; }
    public DateOnly? VisitedOn { get; set; }
    public int? Rating { get; set; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
}

public sealed class RestaurantFavorite
{
    public Guid RestaurantId { get; init; }
    public Guid UserId { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed class RestaurantConfiguration : IEntityTypeConfiguration<Restaurant>
{
    public void Configure(EntityTypeBuilder<Restaurant> builder)
    {
        builder.ToTable("restaurants", table =>
        {
            table.HasCheckConstraint("CK_restaurants_price_level", "\"PriceLevel\" IS NULL OR (\"PriceLevel\" BETWEEN 1 AND 4)");
            table.HasCheckConstraint("CK_restaurants_rating", "\"Rating\" IS NULL OR (\"Rating\" BETWEEN 1 AND 5)");
        });
        builder.HasKey(restaurant => restaurant.Id);
        builder.Property(restaurant => restaurant.Name).HasMaxLength(RestaurantRules.MaxNameLength).IsRequired();
        builder.Property(restaurant => restaurant.Cuisine).HasMaxLength(RestaurantRules.MaxCuisineLength);
        builder.Property(restaurant => restaurant.City).HasMaxLength(RestaurantRules.MaxCityLength);
        builder.Property(restaurant => restaurant.Url).HasMaxLength(TripRules.MaxUrlLength);
        builder.Property(restaurant => restaurant.Notes).HasMaxLength(RestaurantRules.MaxNotesLength);
        builder.Property(restaurant => restaurant.Status).HasConversion<string>().HasMaxLength(16);
        builder.Property(restaurant => restaurant.VisitedOn).HasColumnType("date");
        builder.HasOne<Space>().WithMany().HasForeignKey(restaurant => restaurant.SpaceId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Trip>().WithMany().HasForeignKey(restaurant => restaurant.TripId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<FramilyUser>().WithMany().HasForeignKey(restaurant => restaurant.CreatedById).OnDelete(DeleteBehavior.SetNull);
        builder.HasIndex(restaurant => new { restaurant.SpaceId, restaurant.CreatedAt, restaurant.Id }).IsDescending(false, true, true).HasFilter("\"DeletedAt\" IS NULL");
        builder.HasIndex(restaurant => restaurant.CreatedById);
        builder.HasIndex(restaurant => restaurant.TripId);
    }
}

public sealed class RestaurantFavoriteConfiguration : IEntityTypeConfiguration<RestaurantFavorite>
{
    public void Configure(EntityTypeBuilder<RestaurantFavorite> builder)
    {
        builder.ToTable("restaurant_favorites");
        builder.HasKey(favorite => new { favorite.RestaurantId, favorite.UserId });
        builder.HasOne<Restaurant>().WithMany().HasForeignKey(favorite => favorite.RestaurantId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<FramilyUser>().WithMany().HasForeignKey(favorite => favorite.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(favorite => favorite.UserId);
    }
}
