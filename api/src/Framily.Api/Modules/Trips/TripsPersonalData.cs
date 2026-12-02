using Framily.Api.Modules.Accounts;
using Framily.Api.Shared.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Modules.Trips;

public sealed class TripsPersonalData(FramilyDbContext db) : IPersonalDataSource
{
    public string Name => "Trips";

    public async Task<object?> ExportAsync(Guid userId, CancellationToken cancellationToken)
    {
        var trips = await db.Trips
            .AsNoTracking()
            .Where(trip => trip.DeletedAt == null
                && (trip.CreatedById == userId || db.TripParticipants.Any(participant => participant.TripId == trip.Id && participant.UserId == userId)))
            .OrderBy(trip => trip.CreatedAt)
            .Select(trip => new
            {
                trip.Id,
                trip.SpaceId,
                trip.Name,
                trip.Destination,
                trip.StartDate,
                trip.EndDate,
                trip.Description,
                Status = trip.Status.ToString(),
                trip.BudgetCents,
                trip.Currency,
                CreatedByMe = trip.CreatedById == userId,
                Participating = db.TripParticipants.Any(participant => participant.TripId == trip.Id && participant.UserId == userId),
                trip.CreatedAt,
            })
            .ToListAsync(cancellationToken);
        var itinerary = await (
                from item in db.TripItineraryItems.AsNoTracking()
                join trip in db.Trips.AsNoTracking() on item.TripId equals trip.Id
                where trip.DeletedAt == null && item.CreatedById == userId
                orderby item.Day, item.Position
                select new
                {
                    item.Id,
                    TripId = trip.Id,
                    trip.SpaceId,
                    item.Day,
                    item.StartTime,
                    item.EndTime,
                    item.Title,
                    item.Location,
                    item.Notes,
                    item.Url,
                    Kind = item.Kind.ToString(),
                    item.CreatedAt,
                })
            .ToListAsync(cancellationToken);
        var bookings = await (
                from booking in db.TripBookings.AsNoTracking()
                join trip in db.Trips.AsNoTracking() on booking.TripId equals trip.Id
                where trip.DeletedAt == null && booking.CreatedById == userId
                orderby booking.CreatedAt
                select new
                {
                    booking.Id,
                    TripId = trip.Id,
                    trip.SpaceId,
                    Kind = booking.Kind.ToString(),
                    booking.Title,
                    booking.Provider,
                    booking.ConfirmationCode,
                    booking.StartsAt,
                    booking.EndsAt,
                    booking.Location,
                    booking.Url,
                    booking.CostCents,
                    booking.Currency,
                    PaidByMe = booking.PaidById == userId,
                    booking.Notes,
                    Status = booking.Status.ToString(),
                    booking.CreatedAt,
                })
            .ToListAsync(cancellationToken);
        var restaurants = await db.Restaurants
            .AsNoTracking()
            .Where(restaurant => restaurant.DeletedAt == null && restaurant.CreatedById == userId)
            .OrderBy(restaurant => restaurant.CreatedAt)
            .Select(restaurant => new
            {
                restaurant.Id,
                restaurant.SpaceId,
                restaurant.TripId,
                restaurant.Name,
                restaurant.Cuisine,
                restaurant.City,
                restaurant.Url,
                restaurant.Notes,
                restaurant.PriceLevel,
                Status = restaurant.Status.ToString(),
                restaurant.VisitedOn,
                restaurant.Rating,
                restaurant.CreatedAt,
            })
            .ToListAsync(cancellationToken);
        var favorites = await (
                from favorite in db.RestaurantFavorites.AsNoTracking()
                join restaurant in db.Restaurants.AsNoTracking() on favorite.RestaurantId equals restaurant.Id
                where favorite.UserId == userId && restaurant.DeletedAt == null
                orderby favorite.CreatedAt
                select new { RestaurantId = restaurant.Id, restaurant.SpaceId, RestaurantName = restaurant.Name, FavoritedAt = favorite.CreatedAt })
            .ToListAsync(cancellationToken);
        return new { Trips = trips, ItineraryItems = itinerary, Bookings = bookings, Restaurants = restaurants, RestaurantFavorites = favorites };
    }

    public async Task DeleteAsync(Guid userId, CancellationToken cancellationToken)
    {
        var abandoned = await db.Trips
            .Where(trip => trip.CreatedById == userId
                && !db.TripParticipants.Any(participant => participant.TripId == trip.Id && participant.UserId != userId))
            .Select(trip => trip.Id)
            .ToListAsync(cancellationToken);
        if (abandoned.Count > 0)
        {
            await db.Lists.Where(list => list.TripId != null && abandoned.Contains(list.TripId.Value)).ExecuteDeleteAsync(cancellationToken);
            await db.Trips.Where(trip => abandoned.Contains(trip.Id)).ExecuteDeleteAsync(cancellationToken);
        }

        await db.TripParticipants.Where(participant => participant.UserId == userId).ExecuteDeleteAsync(cancellationToken);
        await db.RestaurantFavorites.Where(favorite => favorite.UserId == userId).ExecuteDeleteAsync(cancellationToken);
        await db.Restaurants.Where(restaurant => restaurant.CreatedById == userId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(restaurant => restaurant.CreatedById, (Guid?)null), cancellationToken);
        await db.TripItineraryItems.Where(item => item.CreatedById == userId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.CreatedById, (Guid?)null), cancellationToken);
        await db.TripBookings.Where(booking => booking.PaidById == userId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(booking => booking.PaidById, (Guid?)null), cancellationToken);
        await db.TripBookings.Where(booking => booking.CreatedById == userId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(booking => booking.CreatedById, (Guid?)null), cancellationToken);
        await db.Trips.Where(trip => trip.CreatedById == userId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(trip => trip.CreatedById, (Guid?)null), cancellationToken);
    }
}
