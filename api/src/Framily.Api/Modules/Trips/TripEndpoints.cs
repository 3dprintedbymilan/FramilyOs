using Framily.Api.Modules.Expenses;
using Framily.Api.Modules.Lists;
using Framily.Api.Modules.Spaces;
using Framily.Api.Shared.Audit;
using Framily.Api.Shared.Persistence;
using Framily.Api.Shared.Web;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Modules.Trips;

public static class TripEndpoints
{
    public static void Map(RouteGroupBuilder space)
    {
        space.MapPost("/trips", CreateAsync);
        space.MapGet("/trips", ListAsync);
        space.MapGet("/trips/{tripId:guid}", GetAsync);
        space.MapPut("/trips/{tripId:guid}", UpdateAsync);
        space.MapDelete("/trips/{tripId:guid}", DeleteAsync);
        space.MapPost("/trips/{tripId:guid}/cancel", CancelAsync);
        space.MapPut("/trips/{tripId:guid}/participants/{userId:guid}", AddParticipantAsync);
        space.MapDelete("/trips/{tripId:guid}/participants/{userId:guid}", RemoveParticipantAsync);
    }

    internal static IQueryable<Trip> ActiveTrips(FramilyDbContext db, Guid spaceId) =>
        db.Trips.Where(trip => trip.SpaceId == spaceId && trip.DeletedAt == null);

    internal static Task<bool> IsParticipantAsync(FramilyDbContext db, Guid tripId, Guid userId, CancellationToken ct) =>
        db.TripParticipants.AnyAsync(participant => participant.TripId == tripId && participant.UserId == userId, ct);

    private sealed record ParsedTrip(
        string Name, string? Destination, DateOnly? Start, DateOnly? End, string? Description, Guid? Cover,
        TripStatus? Status, long? Budget, string? Currency);

    private static (ParsedTrip? Value, ValidationFailure Failure) Parse(TripRequest request, TimeProvider clock)
    {
        var failure = new ValidationFailure();
        var name = request.Name?.Trim();
        TripInput.CheckText(failure, "name", name, 1, TripRules.MaxNameLength, "The name");
        var destination = TripInput.OptionalText(failure, "destination", request.Destination, TripRules.MaxDestinationLength, "The destination");
        var description = TripInput.OptionalText(failure, "description", request.Description, TripRules.MaxDescriptionLength, "The description");

        DateOnly? start = null;
        var startText = InputText.Clean(request.StartDate);
        if (startText is not null)
        {
            if (!InputText.TryParseDate(startText, out var parsedStart) || !TripInput.InRange(parsedStart, clock))
            {
                failure.Add("startDate", "The start date must be formatted as YYYY-MM-DD, after 1999 and not too far ahead.");
            }
            else
            {
                start = parsedStart;
            }
        }

        DateOnly? end = null;
        var endText = InputText.Clean(request.EndDate);
        if (endText is not null)
        {
            if (!InputText.TryParseDate(endText, out var parsedEnd) || !TripInput.InRange(parsedEnd, clock))
            {
                failure.Add("endDate", "The end date must be formatted as YYYY-MM-DD, after 1999 and not too far ahead.");
            }
            else if (startText is null)
            {
                failure.Add("endDate", "A trip with an end date needs a start date.");
            }
            else
            {
                end = parsedEnd;
            }
        }

        if (start is { } from && end is { } to)
        {
            if (to < from)
            {
                failure.Add("endDate", "The end date must be on or after the start date.");
            }
            else if (to.DayNumber - from.DayNumber + 1 > TripRules.MaxTripDays)
            {
                failure.Add("endDate", $"A trip can last at most {TripRules.MaxTripDays} days.");
            }
        }

        TripStatus? status = null;
        if (InputText.Clean(request.Status) is { } statusText)
        {
            if (!TripInput.TryEnum(statusText, out TripStatus parsedStatus) || parsedStatus is not (TripStatus.Planning or TripStatus.Booked))
            {
                failure.Add("status", "The status must be Planning or Booked; Ongoing and Done follow the dates and a trip is cancelled with its own action.");
            }
            else
            {
                status = parsedStatus;
            }
        }

        if (request.BudgetCents is < 0 or > TripRules.MaxCostCents)
        {
            failure.Add("budgetCents", "The budget must be zero or more and not unreasonably large.");
        }

        var currency = InputText.Clean(request.Currency)?.ToUpperInvariant();
        if (currency is not null && !ExpenseCurrencies.TryGetExponent(currency, out _))
        {
            failure.Add("currency", "The currency is not supported.");
        }

        return failure.Any
            ? (null, failure)
            : (new ParsedTrip(name!, destination, start, end, description, request.CoverMediaItemId, status, request.BudgetCents, currency), failure);
    }

    private static async Task<bool> CoverIsValidAsync(FramilyDbContext db, Guid spaceId, Guid? cover, CancellationToken ct) =>
        cover is null || await db.MediaItems.AnyAsync(media => media.Id == cover && media.SpaceId == spaceId && media.DeletedAt == null, ct);

    private static IResult InvalidCover() => ValidationFailure.Single("coverMediaItemId", "The cover must be a photo or video of this space.");

    private static async Task<IResult> CreateAsync(
        Guid id, TripRequest request, HttpContext http, FramilyDbContext db, TripViews views, IAuditLog audit,
        TripNotifier notifier, TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var (parsed, failure) = Parse(request, clock);
        if (parsed is null)
        {
            return failure.ToResult();
        }

        var people = (request.ParticipantUserIds ?? []).Append(membership.UserId).Distinct().ToList();
        if (people.Count > 1)
        {
            var found = await db.SpaceMembers.CountAsync(member => member.SpaceId == id && people.Contains(member.UserId), ct);
            if (found != people.Count)
            {
                return ValidationFailure.Single("participantUserIds", "Every participant must be a member of this space.");
            }
        }

        if (!await CoverIsValidAsync(db, id, parsed.Cover, ct))
        {
            return InvalidCover();
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await TripInput.LockSpaceAsync(db, id, ct);
        if (await ActiveTrips(db, id).CountAsync(ct) >= TripRules.MaxTripsPerSpace)
        {
            return TripInput.LimitReached($"A space can have at most {TripRules.MaxTripsPerSpace} trips.");
        }

        var now = clock.GetUtcNow();
        var trip = new Trip
        {
            Id = Guid.NewGuid(),
            SpaceId = id,
            CreatedById = membership.UserId,
            Name = parsed.Name,
            Destination = parsed.Destination,
            StartDate = parsed.Start,
            EndDate = parsed.End,
            Description = parsed.Description,
            CoverMediaItemId = parsed.Cover,
            Status = parsed.Status ?? TripStatus.Planning,
            BudgetCents = parsed.Budget,
            Currency = parsed.Currency ?? TripRules.DefaultCurrency,
            SortDate = parsed.Start ?? DateOnly.FromDateTime(now.UtcDateTime),
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.Trips.Add(trip);
        db.TripParticipants.AddRange(people.Select(user => new TripParticipant
        {
            TripId = trip.Id,
            UserId = user,
            AddedById = membership.UserId,
            JoinedAt = now,
        }));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        await TripInput.AuditAsync(audit, "trip.created", membership.UserId, id, "Trip", trip.Id, new { trip.Name, trip.Destination }, ct);
        await notifier.InvitedAsync(trip, people, membership.UserId, ct);
        return Results.Created($"/api/spaces/{id}/trips/{trip.Id}", await views.TripAsync(trip, membership, ct));
    }

    private static async Task<IResult> ListAsync(
        Guid id, string? status, string? when, string? cursor, int? limit, HttpContext http, FramilyDbContext db, TripViews views,
        TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var upcomingOrder = false;
        var wanted = new HashSet<TripStatus>();
        if (when is not null)
        {
            switch (when.ToLowerInvariant())
            {
                case "upcoming":
                    upcomingOrder = true;
                    wanted = [TripStatus.Planning, TripStatus.Booked, TripStatus.Ongoing];
                    break;
                case "past":
                    wanted = [TripStatus.Done, TripStatus.Cancelled];
                    break;
                default:
                    return ValidationFailure.Single("when", "The value must be upcoming or past.");
            }
        }

        if (status is not null)
        {
            wanted = [];
            foreach (var piece in status.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                if (!TripInput.TryEnum(piece, out TripStatus parsedStatus))
                {
                    return ValidationFailure.Single("status", "The status must be Planning, Booked, Ongoing, Done or Cancelled.");
                }

                wanted.Add(parsedStatus);
            }

            if (wanted.Count == 0)
            {
                return ValidationFailure.Single("status", "The status must be Planning, Booked, Ongoing, Done or Cancelled.");
            }
        }

        var query = ActiveTrips(db, id).AsNoTracking();
        if (wanted.Count > 0)
        {
            var today = TripInput.Today(clock);
            var planning = wanted.Contains(TripStatus.Planning);
            var booked = wanted.Contains(TripStatus.Booked);
            var ongoing = wanted.Contains(TripStatus.Ongoing);
            var done = wanted.Contains(TripStatus.Done);
            var cancelled = wanted.Contains(TripStatus.Cancelled);
            query = query.Where(trip =>
                (planning && trip.Status == TripStatus.Planning && (trip.StartDate == null || trip.StartDate > today))
                || (booked && trip.Status == TripStatus.Booked && (trip.StartDate == null || trip.StartDate > today))
                || (ongoing && trip.Status != TripStatus.Cancelled && trip.StartDate <= today && (trip.EndDate ?? trip.StartDate) >= today)
                || (done && trip.Status != TripStatus.Cancelled && (trip.EndDate ?? trip.StartDate) < today)
                || (cancelled && trip.Status == TripStatus.Cancelled));
        }

        if (cursor is not null)
        {
            if (!TripCursor.TryDecode(cursor, out var sortDate, out var lastId))
            {
                return KeysetCursor.InvalidCursor();
            }

            query = upcomingOrder
                ? query.Where(trip => trip.SortDate > sortDate || (trip.SortDate == sortDate && trip.Id.CompareTo(lastId) > 0))
                : query.Where(trip => trip.SortDate < sortDate || (trip.SortDate == sortDate && trip.Id.CompareTo(lastId) < 0));
        }

        var take = KeysetCursor.ClampLimit(limit);
        var ordered = upcomingOrder
            ? query.OrderBy(trip => trip.SortDate).ThenBy(trip => trip.Id)
            : query.OrderByDescending(trip => trip.SortDate).ThenByDescending(trip => trip.Id);
        var rows = await ordered.Take(take + 1).ToListAsync(ct);
        var page = rows.Take(take).ToList();
        var next = rows.Count > take ? TripCursor.Encode(page[^1].SortDate, page[^1].Id) : null;
        return Results.Ok(new CursorPage<TripView>(await views.TripsAsync(page, membership, ct), next));
    }

    private static async Task<IResult> GetAsync(Guid id, Guid tripId, HttpContext http, FramilyDbContext db, TripViews views, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var trip = await ActiveTrips(db, id).AsNoTracking().FirstOrDefaultAsync(item => item.Id == tripId, ct);
        return trip is null ? SpaceProblems.NotFound() : Results.Ok(await views.TripAsync(trip, membership, ct));
    }

    private static async Task<IResult> UpdateAsync(
        Guid id, Guid tripId, TripRequest request, HttpContext http, FramilyDbContext db, TripViews views, IAuditLog audit,
        TripNotifier notifier, TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var trip = await ActiveTrips(db, id).FirstOrDefaultAsync(item => item.Id == tripId, ct);
        if (trip is null)
        {
            return SpaceProblems.NotFound();
        }

        var participating = await IsParticipantAsync(db, tripId, membership.UserId, ct);
        if (!TripAccess.CanEdit(trip, participating, membership))
        {
            return SpaceProblems.Forbidden();
        }

        var (parsed, failure) = Parse(request, clock);
        if (parsed is null)
        {
            return failure.ToResult();
        }

        if (!await CoverIsValidAsync(db, id, parsed.Cover, ct))
        {
            return InvalidCover();
        }

        var currency = parsed.Currency ?? trip.Currency;
        if (currency != trip.Currency && await db.TripBookings.AnyAsync(booking => booking.TripId == tripId && booking.CostCents != null, ct))
        {
            return ValidationFailure.Single("currency", "The currency cannot change while bookings have a cost.");
        }

        var datesChanged = trip.StartDate != parsed.Start || trip.EndDate != parsed.End;
        var destinationChanged = !string.Equals(trip.Destination, parsed.Destination, StringComparison.Ordinal);
        trip.Name = parsed.Name;
        trip.Destination = parsed.Destination;
        trip.StartDate = parsed.Start;
        trip.EndDate = parsed.End;
        trip.Description = parsed.Description;
        trip.CoverMediaItemId = parsed.Cover;
        trip.BudgetCents = parsed.Budget;
        trip.Currency = currency;
        trip.Status = parsed.Status ?? trip.Status;
        trip.SortDate = parsed.Start ?? DateOnly.FromDateTime(trip.CreatedAt.UtcDateTime);
        trip.UpdatedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);

        await TripInput.AuditAsync(audit, "trip.updated", membership.UserId, id, "Trip", trip.Id, new { trip.Name, trip.Destination }, ct);
        if (datesChanged || destinationChanged)
        {
            var change = datesChanged && destinationChanged ? "dates_and_destination" : datesChanged ? "dates" : "destination";
            await notifier.UpdatedAsync(trip, change, membership.UserId, ct);
        }

        return Results.Ok(await views.TripAsync(trip, membership, ct));
    }

    private static async Task<IResult> DeleteAsync(
        Guid id, Guid tripId, HttpContext http, FramilyDbContext db, IAuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var trip = await ActiveTrips(db, id).FirstOrDefaultAsync(item => item.Id == tripId, ct);
        if (trip is null)
        {
            return SpaceProblems.NotFound();
        }

        if (!TripAccess.CanManage(trip, membership))
        {
            return SpaceProblems.Forbidden();
        }

        var now = clock.GetUtcNow();
        trip.DeletedAt = now;
        await db.Lists.Where(list => list.TripId == tripId && list.DeletedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(list => list.DeletedAt, now), ct);
        await db.SaveChangesAsync(ct);
        await TripInput.AuditAsync(audit, "trip.deleted", membership.UserId, id, "Trip", trip.Id, new { trip.Name }, ct);
        return Results.NoContent();
    }

    private static async Task<IResult> CancelAsync(
        Guid id, Guid tripId, HttpContext http, FramilyDbContext db, TripViews views, IAuditLog audit, TripNotifier notifier,
        TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var trip = await ActiveTrips(db, id).FirstOrDefaultAsync(item => item.Id == tripId, ct);
        if (trip is null)
        {
            return SpaceProblems.NotFound();
        }

        if (!TripAccess.CanManage(trip, membership))
        {
            return SpaceProblems.Forbidden();
        }

        if (trip.Status != TripStatus.Cancelled)
        {
            trip.Status = TripStatus.Cancelled;
            trip.UpdatedAt = clock.GetUtcNow();
            await db.SaveChangesAsync(ct);
            await TripInput.AuditAsync(audit, "trip.cancelled", membership.UserId, id, "Trip", trip.Id, new { trip.Name }, ct);
            await notifier.UpdatedAsync(trip, "cancelled", membership.UserId, ct);
        }

        return Results.Ok(await views.TripAsync(trip, membership, ct));
    }

    private static async Task<IResult> AddParticipantAsync(
        Guid id, Guid tripId, Guid userId, HttpContext http, FramilyDbContext db, TripViews views, TripNotifier notifier,
        TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var trip = await ActiveTrips(db, id).FirstOrDefaultAsync(item => item.Id == tripId, ct);
        if (trip is null)
        {
            return SpaceProblems.NotFound();
        }

        if (userId != membership.UserId && !TripAccess.CanManage(trip, membership))
        {
            return SpaceProblems.Forbidden();
        }

        if (!await db.SpaceMembers.AnyAsync(member => member.SpaceId == id && member.UserId == userId, ct))
        {
            return SpaceProblems.NotFound();
        }

        var inserted = await db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO trip_participants (\"TripId\", \"UserId\", \"AddedById\", \"JoinedAt\") VALUES ({tripId}, {userId}, {membership.UserId}, {clock.GetUtcNow()}) ON CONFLICT DO NOTHING", ct);
        if (inserted > 0)
        {
            await notifier.InvitedAsync(trip, [userId], membership.UserId, ct);
        }

        return Results.Ok(await views.TripAsync(trip, membership, ct));
    }

    private static async Task<IResult> RemoveParticipantAsync(
        Guid id, Guid tripId, Guid userId, HttpContext http, FramilyDbContext db, TripViews views, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var trip = await ActiveTrips(db, id).FirstOrDefaultAsync(item => item.Id == tripId, ct);
        if (trip is null)
        {
            return SpaceProblems.NotFound();
        }

        if (userId != membership.UserId && !TripAccess.CanManage(trip, membership))
        {
            return SpaceProblems.Forbidden();
        }

        await db.TripParticipants.Where(participant => participant.TripId == tripId && participant.UserId == userId).ExecuteDeleteAsync(ct);
        return Results.Ok(await views.TripAsync(trip, membership, ct));
    }
}
