using Framily.Api.Modules.Spaces;
using Framily.Api.Shared.Persistence;
using Framily.Api.Shared.Web;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Modules.Trips;

public static class ItineraryEndpoints
{
    public static void Map(RouteGroupBuilder space)
    {
        space.MapGet("/trips/{tripId:guid}/itinerary", GetAsync);
        space.MapPost("/trips/{tripId:guid}/itinerary", AddAsync);
        space.MapPost("/trips/{tripId:guid}/itinerary/reorder", ReorderAsync);
        space.MapPut("/trips/{tripId:guid}/itinerary/{itineraryItemId:guid}", UpdateAsync);
        space.MapDelete("/trips/{tripId:guid}/itinerary/{itineraryItemId:guid}", DeleteAsync);
    }

    private sealed record ParsedItem(
        DateOnly Day, TimeOnly? Start, TimeOnly? End, string Title, string? Location, string? Notes, string? Url, ItineraryKind Kind);

    private static (ParsedItem? Value, ValidationFailure Failure) Parse(ItineraryItemRequest request, Trip trip, TimeProvider clock)
    {
        var failure = new ValidationFailure();
        var day = default(DateOnly);
        if (!InputText.TryParseDate(request.Day, out day) || !TripInput.InRange(day, clock))
        {
            failure.Add("day", "The day must be formatted as YYYY-MM-DD.");
        }
        else if ((trip.StartDate is { } first && day < first) || (trip.EndDate is { } last && day > last))
        {
            failure.Add("day", "The day must fall within the dates of the trip.");
        }

        TimeOnly? start = null;
        if (InputText.Clean(request.StartTime) is { } startText)
        {
            if (TripInput.TryParseTime(startText, out var parsedStart))
            {
                start = parsedStart;
            }
            else
            {
                failure.Add("startTime", "The start time must be formatted as HH:mm.");
            }
        }

        TimeOnly? end = null;
        if (InputText.Clean(request.EndTime) is { } endText)
        {
            if (!TripInput.TryParseTime(endText, out var parsedEnd))
            {
                failure.Add("endTime", "The end time must be formatted as HH:mm.");
            }
            else if (start is null && !failure.Errors.ContainsKey("startTime"))
            {
                failure.Add("endTime", "An end time needs a start time.");
            }
            else if (start is { } from && parsedEnd < from)
            {
                failure.Add("endTime", "The end time must not be before the start time.");
            }
            else
            {
                end = parsedEnd;
            }
        }

        var title = request.Title?.Trim();
        TripInput.CheckText(failure, "title", title, 1, TripRules.MaxItemTitleLength, "The title");
        var location = TripInput.OptionalText(failure, "location", request.Location, TripRules.MaxItemLocationLength, "The location");
        var notes = TripInput.OptionalText(failure, "notes", request.Notes, TripRules.MaxItemNotesLength, "The notes");
        var url = TripInput.OptionalUrl(failure, request.Url);

        var kind = ItineraryKind.Activity;
        if (InputText.Clean(request.Kind) is { } kindText && !TripInput.TryEnum(kindText, out kind))
        {
            failure.Add("kind", "The kind must be Activity, Transport, Stay, Food or Other.");
        }

        return failure.Any ? (null, failure) : (new ParsedItem(day, start, end, title!, location, notes, url, kind), failure);
    }

    private static async Task<IResult> GetAsync(Guid id, Guid tripId, FramilyDbContext db, TripViews views, CancellationToken ct)
    {
        if (!await TripEndpoints.ActiveTrips(db, id).AnyAsync(trip => trip.Id == tripId, ct))
        {
            return SpaceProblems.NotFound();
        }

        return Results.Ok(await views.ItineraryAsync(id, tripId, ct));
    }

    private static async Task<IResult> AddAsync(
        Guid id, Guid tripId, ItineraryItemRequest request, HttpContext http, FramilyDbContext db, TripViews views, TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await TripInput.LockTripAsync(db, tripId, ct);
        var trip = await TripEndpoints.ActiveTrips(db, id).AsNoTracking().FirstOrDefaultAsync(item => item.Id == tripId, ct);
        if (trip is null)
        {
            return SpaceProblems.NotFound();
        }

        if (!TripAccess.CanEdit(trip, await TripEndpoints.IsParticipantAsync(db, tripId, membership.UserId, ct), membership))
        {
            return SpaceProblems.Forbidden();
        }

        var (parsed, failure) = Parse(request, trip, clock);
        if (parsed is null)
        {
            return failure.ToResult();
        }

        var existing = await db.TripItineraryItems
            .Where(item => item.TripId == tripId)
            .Select(item => new { item.Day, item.Position })
            .ToListAsync(ct);
        if (existing.Count >= TripRules.MaxItineraryItemsPerTrip)
        {
            return TripInput.LimitReached($"A trip can have at most {TripRules.MaxItineraryItemsPerTrip} itinerary items.");
        }

        var onDay = existing.Where(item => item.Day == parsed.Day).Select(item => item.Position).ToList();
        var item = new ItineraryItem
        {
            Id = Guid.NewGuid(),
            TripId = tripId,
            Day = parsed.Day,
            StartTime = parsed.Start,
            EndTime = parsed.End,
            Title = parsed.Title,
            Location = parsed.Location,
            Notes = parsed.Notes,
            Url = parsed.Url,
            Kind = parsed.Kind,
            Position = onDay.Count == 0 ? 0 : onDay.Max() + 1,
            CreatedById = membership.UserId,
            CreatedAt = clock.GetUtcNow(),
        };
        db.TripItineraryItems.Add(item);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.Created($"/api/spaces/{id}/trips/{tripId}/itinerary", (await views.ItemsAsync(id, [item], ct))[0]);
    }

    private static async Task<IResult> UpdateAsync(
        Guid id, Guid tripId, Guid itineraryItemId, ItineraryItemRequest request, HttpContext http, FramilyDbContext db, TripViews views,
        TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await TripInput.LockTripAsync(db, tripId, ct);
        var trip = await TripEndpoints.ActiveTrips(db, id).AsNoTracking().FirstOrDefaultAsync(item => item.Id == tripId, ct);
        var item = trip is null ? null : await db.TripItineraryItems.FirstOrDefaultAsync(entry => entry.Id == itineraryItemId && entry.TripId == tripId, ct);
        if (trip is null || item is null)
        {
            return SpaceProblems.NotFound();
        }

        if (!TripAccess.CanEdit(trip, await TripEndpoints.IsParticipantAsync(db, tripId, membership.UserId, ct), membership))
        {
            return SpaceProblems.Forbidden();
        }

        var (parsed, failure) = Parse(request, trip, clock);
        if (parsed is null)
        {
            return failure.ToResult();
        }

        if (parsed.Day != item.Day)
        {
            var positions = await db.TripItineraryItems
                .Where(entry => entry.TripId == tripId && entry.Day == parsed.Day)
                .Select(entry => entry.Position)
                .ToListAsync(ct);
            item.Position = positions.Count == 0 ? 0 : positions.Max() + 1;
        }

        item.Day = parsed.Day;
        item.StartTime = parsed.Start;
        item.EndTime = parsed.End;
        item.Title = parsed.Title;
        item.Location = parsed.Location;
        item.Notes = parsed.Notes;
        item.Url = parsed.Url;
        item.Kind = parsed.Kind;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.Ok((await views.ItemsAsync(id, [item], ct))[0]);
    }

    private static async Task<IResult> DeleteAsync(
        Guid id, Guid tripId, Guid itineraryItemId, HttpContext http, FramilyDbContext db, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var trip = await TripEndpoints.ActiveTrips(db, id).AsNoTracking().FirstOrDefaultAsync(item => item.Id == tripId, ct);
        var item = trip is null ? null : await db.TripItineraryItems.FirstOrDefaultAsync(entry => entry.Id == itineraryItemId && entry.TripId == tripId, ct);
        if (trip is null || item is null)
        {
            return SpaceProblems.NotFound();
        }

        if (!TripAccess.CanEdit(trip, await TripEndpoints.IsParticipantAsync(db, tripId, membership.UserId, ct), membership))
        {
            return SpaceProblems.Forbidden();
        }

        db.TripItineraryItems.Remove(item);
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> ReorderAsync(
        Guid id, Guid tripId, ItineraryReorderRequest request, HttpContext http, FramilyDbContext db, TripViews views, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        if (!InputText.TryParseDate(request.Day, out var day))
        {
            return ValidationFailure.Single("day", "The day must be formatted as YYYY-MM-DD.");
        }

        var raw = request.ItemIds;
        if (raw is null || raw.Count > TripRules.MaxItineraryItemsPerTrip)
        {
            return ValidationFailure.Single("itemIds", "Send every item of the day, in the new order.");
        }

        var ordered = new List<Guid>();
        foreach (var text in raw)
        {
            if (!Guid.TryParse(text, out var itemId))
            {
                return ValidationFailure.Single("itemIds", "One of the items does not exist on this day.");
            }

            ordered.Add(itemId);
        }

        if (ordered.Distinct().Count() != ordered.Count)
        {
            return ValidationFailure.Single("itemIds", "Each item may appear only once.");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await TripInput.LockTripAsync(db, tripId, ct);
        var trip = await TripEndpoints.ActiveTrips(db, id).AsNoTracking().FirstOrDefaultAsync(item => item.Id == tripId, ct);
        if (trip is null)
        {
            return SpaceProblems.NotFound();
        }

        if (!TripAccess.CanEdit(trip, await TripEndpoints.IsParticipantAsync(db, tripId, membership.UserId, ct), membership))
        {
            return SpaceProblems.Forbidden();
        }

        var items = await db.TripItineraryItems.Where(item => item.TripId == tripId && item.Day == day).ToListAsync(ct);
        if (items.Count != ordered.Count || !items.Select(item => item.Id).ToHashSet().SetEquals(ordered))
        {
            return ValidationFailure.Single("itemIds", "The order must contain every item of the day exactly once.", "invalid_order");
        }

        var byId = items.ToDictionary(item => item.Id);
        for (var position = 0; position < ordered.Count; position++)
        {
            byId[ordered[position]].Position = position;
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.Ok(await views.ItineraryAsync(id, tripId, ct));
    }
}
