using Framily.Api.Modules.Lists;
using Framily.Api.Modules.Spaces;
using Framily.Api.Shared.Audit;
using Framily.Api.Shared.Persistence;
using Framily.Api.Shared.Web;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Modules.Trips;

public sealed record RestaurantRequest(
    string? Name, string? Cuisine, string? City, string? Url, string? Notes, int? PriceLevel, Guid? TripId, string? Status);

public sealed record RestaurantVisitedRequest(string? VisitedOn, int? Rating);

public sealed record RestaurantView(
    Guid Id,
    Guid SpaceId,
    Guid? TripId,
    string Name,
    string? Cuisine,
    string? City,
    string? Url,
    string? Notes,
    int? PriceLevel,
    string Status,
    DateOnly? VisitedOn,
    int? Rating,
    int FavoriteCount,
    bool FavoritedByMe,
    MemberAuthor CreatedBy,
    DateTimeOffset CreatedAt,
    bool CanManage);

public sealed class RestaurantViews(FramilyDbContext db, MemberAuthors authors)
{
    public async Task<List<RestaurantView>> ViewsAsync(IReadOnlyList<Restaurant> restaurants, SpaceMembership membership, CancellationToken cancellationToken)
    {
        if (restaurants.Count == 0)
        {
            return [];
        }

        var ids = restaurants.Select(restaurant => restaurant.Id).ToList();
        var favorites = await db.RestaurantFavorites
            .AsNoTracking()
            .Where(favorite => ids.Contains(favorite.RestaurantId))
            .Select(favorite => new { favorite.RestaurantId, favorite.UserId })
            .ToListAsync(cancellationToken);
        var author = await authors.ResolveAsync(membership.SpaceId, restaurants.Select(restaurant => restaurant.CreatedById), cancellationToken);
        return restaurants.Select(restaurant => new RestaurantView(
            restaurant.Id,
            restaurant.SpaceId,
            restaurant.TripId,
            restaurant.Name,
            restaurant.Cuisine,
            restaurant.City,
            restaurant.Url,
            restaurant.Notes,
            restaurant.PriceLevel,
            restaurant.Status.ToString(),
            restaurant.VisitedOn,
            restaurant.Rating,
            favorites.Count(favorite => favorite.RestaurantId == restaurant.Id),
            favorites.Any(favorite => favorite.RestaurantId == restaurant.Id && favorite.UserId == membership.UserId),
            author(restaurant.CreatedById),
            restaurant.CreatedAt,
            RestaurantEndpoints.CanManage(restaurant, membership))).ToList();
    }

    public async Task<RestaurantView> ViewAsync(Restaurant restaurant, SpaceMembership membership, CancellationToken cancellationToken) =>
        (await ViewsAsync([restaurant], membership, cancellationToken))[0];
}

public static class RestaurantEndpoints
{
    public static void Map(RouteGroupBuilder space)
    {
        space.MapPost("/restaurants", CreateAsync);
        space.MapGet("/restaurants", ListAsync);
        space.MapGet("/restaurants/random", RandomAsync);
        space.MapGet("/restaurants/{restaurantId:guid}", GetAsync);
        space.MapPut("/restaurants/{restaurantId:guid}", UpdateAsync);
        space.MapDelete("/restaurants/{restaurantId:guid}", DeleteAsync);
        space.MapPut("/restaurants/{restaurantId:guid}/visited", VisitedAsync);
        space.MapPut("/restaurants/{restaurantId:guid}/favorite", FavoriteAsync);
        space.MapDelete("/restaurants/{restaurantId:guid}/favorite", UnfavoriteAsync);
    }

    public static bool CanManage(Restaurant restaurant, SpaceMembership membership) =>
        (restaurant.CreatedById is not null && restaurant.CreatedById == membership.UserId) || membership.Role >= SpaceRole.Admin;

    private static IQueryable<Restaurant> Active(FramilyDbContext db, Guid spaceId) =>
        db.Restaurants.Where(restaurant => restaurant.SpaceId == spaceId && restaurant.DeletedAt == null);

    private sealed record Parsed(
        string Name, string? Cuisine, string? City, string? Url, string? Notes, int? PriceLevel, Guid? TripId, RestaurantStatus? Status);

    private static (Parsed? Value, ValidationFailure Failure) Parse(RestaurantRequest request)
    {
        var failure = new ValidationFailure();
        var name = request.Name?.Trim();
        TripInput.CheckText(failure, "name", name, 1, RestaurantRules.MaxNameLength, "The name");
        var cuisine = TripInput.OptionalText(failure, "cuisine", request.Cuisine, RestaurantRules.MaxCuisineLength, "The cuisine");
        var city = TripInput.OptionalText(failure, "city", request.City, RestaurantRules.MaxCityLength, "The city");
        var notes = TripInput.OptionalText(failure, "notes", request.Notes, RestaurantRules.MaxNotesLength, "The notes");
        var url = TripInput.OptionalUrl(failure, request.Url);
        if (request.PriceLevel is < 1 or > 4)
        {
            failure.Add("priceLevel", "The price level must be between 1 and 4.");
        }

        RestaurantStatus? status = null;
        if (InputText.Clean(request.Status) is { } statusText)
        {
            if (!TripInput.TryEnum(statusText, out RestaurantStatus parsedStatus) || parsedStatus != RestaurantStatus.Wishlist)
            {
                failure.Add("status", "Only Wishlist can be set here; use the visited action to mark a restaurant as visited.");
            }
            else
            {
                status = parsedStatus;
            }
        }

        return failure.Any ? (null, failure) : (new Parsed(name!, cuisine, city, url, notes, request.PriceLevel, request.TripId, status), failure);
    }

    private static async Task<bool> TripExistsAsync(FramilyDbContext db, Guid spaceId, Guid? tripId, CancellationToken ct) =>
        tripId is null || await TripEndpoints.ActiveTrips(db, spaceId).AnyAsync(trip => trip.Id == tripId, ct);

    private static async Task<IResult> CreateAsync(
        Guid id, RestaurantRequest request, HttpContext http, FramilyDbContext db, RestaurantViews views, IAuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var (parsed, failure) = Parse(request);
        if (parsed is null)
        {
            return failure.ToResult();
        }

        if (!await TripExistsAsync(db, id, parsed.TripId, ct))
        {
            return ValidationFailure.Single("tripId", "The trip must belong to this space.");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await TripInput.LockSpaceAsync(db, id, ct);
        if (await Active(db, id).CountAsync(ct) >= RestaurantRules.MaxPerSpace)
        {
            return TripInput.LimitReached($"A space can have at most {RestaurantRules.MaxPerSpace} restaurants.");
        }

        var now = clock.GetUtcNow();
        var restaurant = new Restaurant
        {
            Id = Guid.NewGuid(),
            SpaceId = id,
            TripId = parsed.TripId,
            CreatedById = membership.UserId,
            Name = parsed.Name,
            Cuisine = parsed.Cuisine,
            City = parsed.City,
            Url = parsed.Url,
            Notes = parsed.Notes,
            PriceLevel = parsed.PriceLevel,
            Status = RestaurantStatus.Wishlist,
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.Restaurants.Add(restaurant);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        await TripInput.AuditAsync(audit, "restaurant.created", membership.UserId, id, "Restaurant", restaurant.Id, new { restaurant.Name, restaurant.City }, ct);
        return Results.Created($"/api/spaces/{id}/restaurants/{restaurant.Id}", await views.ViewAsync(restaurant, membership, ct));
    }

    private static async Task<IResult> ListAsync(
        Guid id, string? status, string? city, bool? favorites, string? search, Guid? tripId, string? cursor, int? limit,
        HttpContext http, FramilyDbContext db, RestaurantViews views, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var query = Active(db, id).AsNoTracking();
        if (status is not null)
        {
            if (!TripInput.TryEnum(status, out RestaurantStatus parsedStatus))
            {
                return ValidationFailure.Single("status", "The status must be Wishlist or Visited.");
            }

            query = query.Where(restaurant => restaurant.Status == parsedStatus);
        }

        if (InputText.Clean(city) is { } cityText)
        {
            var pattern = TripInput.EscapeLike(cityText);
            query = query.Where(restaurant => restaurant.City != null && EF.Functions.ILike(restaurant.City, pattern, "\\"));
        }

        if (search is not null)
        {
            var term = search.Trim();
            if (term.Length < RestaurantRules.MinSearchLength || term.Length > RestaurantRules.MaxSearchLength || !InputText.IsStorable(term))
            {
                return ValidationFailure.Single("search", $"The search must be {RestaurantRules.MinSearchLength} to {RestaurantRules.MaxSearchLength} characters.");
            }

            var pattern = "%" + TripInput.EscapeLike(term) + "%";
            query = query.Where(restaurant =>
                EF.Functions.ILike(restaurant.Name, pattern, "\\")
                || (restaurant.Cuisine != null && EF.Functions.ILike(restaurant.Cuisine, pattern, "\\"))
                || (restaurant.City != null && EF.Functions.ILike(restaurant.City, pattern, "\\"))
                || (restaurant.Notes != null && EF.Functions.ILike(restaurant.Notes, pattern, "\\")));
        }

        if (favorites == true)
        {
            var me = membership.UserId;
            query = query.Where(restaurant => db.RestaurantFavorites.Any(favorite => favorite.RestaurantId == restaurant.Id && favorite.UserId == me));
        }

        if (tripId is not null)
        {
            query = query.Where(restaurant => restaurant.TripId == tripId);
        }

        if (cursor is not null)
        {
            if (!ListCursor.TryDecode(cursor, out var createdAt, out var lastId))
            {
                return KeysetCursor.InvalidCursor();
            }

            query = query.Where(restaurant => restaurant.CreatedAt < createdAt || (restaurant.CreatedAt == createdAt && restaurant.Id.CompareTo(lastId) < 0));
        }

        var take = KeysetCursor.ClampLimit(limit);
        var rows = await query.OrderByDescending(restaurant => restaurant.CreatedAt).ThenByDescending(restaurant => restaurant.Id).Take(take + 1).ToListAsync(ct);
        var page = rows.Take(take).ToList();
        var next = rows.Count > take ? ListCursor.Encode(page[^1].CreatedAt, page[^1].Id) : null;
        return Results.Ok(new CursorPage<RestaurantView>(await views.ViewsAsync(page, membership, ct), next));
    }

    private static async Task<IResult> RandomAsync(Guid id, HttpContext http, FramilyDbContext db, RestaurantViews views, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var restaurant = await Active(db, id).AsNoTracking()
            .Where(item => item.Status == RestaurantStatus.Wishlist)
            .OrderBy(_ => EF.Functions.Random())
            .FirstOrDefaultAsync(ct);
        return restaurant is null ? Results.NoContent() : Results.Ok(await views.ViewAsync(restaurant, membership, ct));
    }

    private static async Task<IResult> GetAsync(Guid id, Guid restaurantId, HttpContext http, FramilyDbContext db, RestaurantViews views, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var restaurant = await Active(db, id).AsNoTracking().FirstOrDefaultAsync(item => item.Id == restaurantId, ct);
        return restaurant is null ? SpaceProblems.NotFound() : Results.Ok(await views.ViewAsync(restaurant, membership, ct));
    }

    private static async Task<IResult> UpdateAsync(
        Guid id, Guid restaurantId, RestaurantRequest request, HttpContext http, FramilyDbContext db, RestaurantViews views,
        IAuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var restaurant = await Active(db, id).FirstOrDefaultAsync(item => item.Id == restaurantId, ct);
        if (restaurant is null)
        {
            return SpaceProblems.NotFound();
        }

        if (!CanManage(restaurant, membership))
        {
            return SpaceProblems.Forbidden();
        }

        var (parsed, failure) = Parse(request);
        if (parsed is null)
        {
            return failure.ToResult();
        }

        if (!await TripExistsAsync(db, id, parsed.TripId, ct))
        {
            return ValidationFailure.Single("tripId", "The trip must belong to this space.");
        }

        restaurant.Name = parsed.Name;
        restaurant.Cuisine = parsed.Cuisine;
        restaurant.City = parsed.City;
        restaurant.Url = parsed.Url;
        restaurant.Notes = parsed.Notes;
        restaurant.PriceLevel = parsed.PriceLevel;
        restaurant.TripId = parsed.TripId;
        if (parsed.Status == RestaurantStatus.Wishlist)
        {
            restaurant.Status = RestaurantStatus.Wishlist;
            restaurant.VisitedOn = null;
            restaurant.Rating = null;
        }

        restaurant.UpdatedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await TripInput.AuditAsync(audit, "restaurant.updated", membership.UserId, id, "Restaurant", restaurant.Id, new { restaurant.Name }, ct);
        return Results.Ok(await views.ViewAsync(restaurant, membership, ct));
    }

    private static async Task<IResult> DeleteAsync(
        Guid id, Guid restaurantId, HttpContext http, FramilyDbContext db, IAuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var restaurant = await Active(db, id).FirstOrDefaultAsync(item => item.Id == restaurantId, ct);
        if (restaurant is null)
        {
            return SpaceProblems.NotFound();
        }

        if (!CanManage(restaurant, membership))
        {
            return SpaceProblems.Forbidden();
        }

        restaurant.DeletedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await TripInput.AuditAsync(audit, "restaurant.deleted", membership.UserId, id, "Restaurant", restaurant.Id, new { restaurant.Name }, ct);
        return Results.NoContent();
    }

    private static async Task<IResult> VisitedAsync(
        Guid id, Guid restaurantId, RestaurantVisitedRequest? request, HttpContext http, FramilyDbContext db, RestaurantViews views,
        IAuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var restaurant = await Active(db, id).FirstOrDefaultAsync(item => item.Id == restaurantId, ct);
        if (restaurant is null)
        {
            return SpaceProblems.NotFound();
        }

        var failure = new ValidationFailure();
        var visitedOn = TripInput.Today(clock);
        if (InputText.Clean(request?.VisitedOn) is { } dateText)
        {
            if (!InputText.TryParseDate(dateText, out visitedOn) || visitedOn < TripRules.EarliestDate || visitedOn > TripInput.Today(clock).AddDays(1))
            {
                failure.Add("visitedOn", "The date must be formatted as YYYY-MM-DD, after 1999 and not in the future.");
            }
        }

        if (request?.Rating is < 1 or > 5)
        {
            failure.Add("rating", "The rating must be between 1 and 5.");
        }

        if (failure.Any)
        {
            return failure.ToResult();
        }

        restaurant.Status = RestaurantStatus.Visited;
        restaurant.VisitedOn = visitedOn;
        restaurant.Rating = request?.Rating;
        restaurant.UpdatedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await TripInput.AuditAsync(audit, "restaurant.visited", membership.UserId, id, "Restaurant", restaurant.Id, new { restaurant.Name, restaurant.Rating }, ct);
        return Results.Ok(await views.ViewAsync(restaurant, membership, ct));
    }

    private static async Task<IResult> FavoriteAsync(
        Guid id, Guid restaurantId, HttpContext http, FramilyDbContext db, RestaurantViews views, TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var restaurant = await Active(db, id).AsNoTracking().FirstOrDefaultAsync(item => item.Id == restaurantId, ct);
        if (restaurant is null)
        {
            return SpaceProblems.NotFound();
        }

        var userId = membership.UserId;
        var now = clock.GetUtcNow();
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO restaurant_favorites (\"RestaurantId\", \"UserId\", \"CreatedAt\") VALUES ({restaurantId}, {userId}, {now}) ON CONFLICT DO NOTHING", ct);
        return Results.Ok(await views.ViewAsync(restaurant, membership, ct));
    }

    private static async Task<IResult> UnfavoriteAsync(
        Guid id, Guid restaurantId, HttpContext http, FramilyDbContext db, RestaurantViews views, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var restaurant = await Active(db, id).AsNoTracking().FirstOrDefaultAsync(item => item.Id == restaurantId, ct);
        if (restaurant is null)
        {
            return SpaceProblems.NotFound();
        }

        var userId = membership.UserId;
        await db.RestaurantFavorites.Where(favorite => favorite.RestaurantId == restaurantId && favorite.UserId == userId).ExecuteDeleteAsync(ct);
        return Results.Ok(await views.ViewAsync(restaurant, membership, ct));
    }
}
