using Framily.Api.Modules.Expenses;
using Framily.Api.Modules.Spaces;
using Framily.Api.Shared.Audit;
using Framily.Api.Shared.Persistence;
using Framily.Api.Shared.Web;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Modules.Trips;

public static class BookingEndpoints
{
    public static void Map(RouteGroupBuilder space)
    {
        space.MapPost("/trips/{tripId:guid}/bookings", CreateAsync);
        space.MapGet("/trips/{tripId:guid}/bookings", ListAsync);
        space.MapGet("/trips/{tripId:guid}/bookings/{bookingId:guid}", GetAsync);
        space.MapPut("/trips/{tripId:guid}/bookings/{bookingId:guid}", UpdateAsync);
        space.MapDelete("/trips/{tripId:guid}/bookings/{bookingId:guid}", DeleteAsync);
        space.MapPost("/trips/{tripId:guid}/bookings/{bookingId:guid}/share-expense", ShareExpenseAsync);
        space.MapGet("/trips/{tripId:guid}/budget", BudgetAsync);
    }

    private sealed record ParsedBooking(
        BookingKind Kind, string Title, string? Provider, string? Code, DateTimeOffset? StartsAt, DateTimeOffset? EndsAt, string? Location,
        string? Url, long? Cost, string Currency, Guid? PaidBy, string? Notes, BookingStatus Status);

    private static async Task<(ParsedBooking? Value, ValidationFailure Failure)> ParseAsync(
        BookingRequest request, Trip trip, FramilyDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var failure = new ValidationFailure();
        var kind = BookingKind.Other;
        if (!TripInput.TryEnum(request.Kind, out kind))
        {
            failure.Add("kind", "The kind must be Flight, Train, Hotel, Car, Activity or Other.");
        }

        var title = request.Title?.Trim();
        TripInput.CheckText(failure, "title", title, 1, TripRules.MaxItemTitleLength, "The title");
        var provider = TripInput.OptionalText(failure, "provider", request.Provider, TripRules.MaxProviderLength, "The provider");
        var code = TripInput.OptionalText(failure, "confirmationCode", request.ConfirmationCode, TripRules.MaxConfirmationCodeLength, "The confirmation code");
        var location = TripInput.OptionalText(failure, "location", request.Location, TripRules.MaxItemLocationLength, "The location");
        var notes = TripInput.OptionalText(failure, "notes", request.Notes, TripRules.MaxItemNotesLength, "The notes");
        var url = TripInput.OptionalUrl(failure, request.Url);

        if (request.StartsAt is { } starts && !TripInput.InstantInRange(starts, clock))
        {
            failure.Add("startsAt", "The start must be after 1999 and not too far ahead.");
        }

        if (request.EndsAt is { } ends)
        {
            if (!TripInput.InstantInRange(ends, clock))
            {
                failure.Add("endsAt", "The end must be after 1999 and not too far ahead.");
            }
            else if (request.StartsAt is null)
            {
                failure.Add("endsAt", "An end needs a start.");
            }
            else if (ends < request.StartsAt)
            {
                failure.Add("endsAt", "The end must not be before the start.");
            }
        }

        if (request.CostCents is < 0 or > TripRules.MaxCostCents)
        {
            failure.Add("costCents", "The cost must be zero or more and not unreasonably large.");
        }

        var currency = InputText.Clean(request.Currency)?.ToUpperInvariant() ?? trip.Currency;
        if (currency != trip.Currency)
        {
            failure.Add("currency", $"The currency must match the currency of the trip ({trip.Currency}).");
        }

        if (request.PaidByUserId is { } payer
            && !await db.SpaceMembers.AnyAsync(member => member.SpaceId == trip.SpaceId && member.UserId == payer, ct))
        {
            failure.Add("paidByUserId", "The payer must be a member of this space.");
        }

        var status = BookingStatus.Booked;
        if (InputText.Clean(request.Status) is { } statusText && !TripInput.TryEnum(statusText, out status))
        {
            failure.Add("status", "The status must be Idea, Booked or Cancelled.");
        }

        return failure.Any
            ? (null, failure)
            : (new ParsedBooking(kind, title!, provider, code, request.StartsAt?.ToUniversalTime(), request.EndsAt?.ToUniversalTime(), location, url, request.CostCents, currency, request.PaidByUserId, notes, status), failure);
    }

    private static async Task<(Trip? Trip, bool Participant)> LoadAsync(FramilyDbContext db, Guid spaceId, Guid tripId, Guid userId, CancellationToken ct)
    {
        var trip = await TripEndpoints.ActiveTrips(db, spaceId).AsNoTracking().FirstOrDefaultAsync(item => item.Id == tripId, ct);
        return trip is null ? (null, false) : (trip, await TripEndpoints.IsParticipantAsync(db, tripId, userId, ct));
    }

    private static async Task<IResult> ListAsync(Guid id, Guid tripId, HttpContext http, FramilyDbContext db, TripViews views, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var (trip, participant) = await LoadAsync(db, id, tripId, membership.UserId, ct);
        if (trip is null)
        {
            return SpaceProblems.NotFound();
        }

        var rows = await db.TripBookings.AsNoTracking().Where(booking => booking.TripId == tripId).ToListAsync(ct);
        var ordered = rows
            .OrderBy(booking => booking.StartsAt is null ? 1 : 0)
            .ThenBy(booking => booking.StartsAt)
            .ThenBy(booking => booking.CreatedAt)
            .ThenBy(booking => booking.Id)
            .ToList();
        return Results.Ok(new CursorPage<BookingView>(await views.BookingsAsync(id, ordered, participant, ct), null));
    }

    private static async Task<IResult> GetAsync(Guid id, Guid tripId, Guid bookingId, HttpContext http, FramilyDbContext db, TripViews views, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var (trip, participant) = await LoadAsync(db, id, tripId, membership.UserId, ct);
        var booking = trip is null ? null : await db.TripBookings.AsNoTracking().FirstOrDefaultAsync(entry => entry.Id == bookingId && entry.TripId == tripId, ct);
        return booking is null ? SpaceProblems.NotFound() : Results.Ok(await views.BookingAsync(id, booking, participant, ct));
    }

    private static async Task<IResult> CreateAsync(
        Guid id, Guid tripId, BookingRequest request, HttpContext http, FramilyDbContext db, TripViews views, IAuditLog audit,
        TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await TripInput.LockTripAsync(db, tripId, ct);
        var (trip, participant) = await LoadAsync(db, id, tripId, membership.UserId, ct);
        if (trip is null)
        {
            return SpaceProblems.NotFound();
        }

        if (!TripAccess.CanEdit(trip, participant, membership))
        {
            return SpaceProblems.Forbidden();
        }

        var (parsed, failure) = await ParseAsync(request, trip, db, clock, ct);
        if (parsed is null)
        {
            return failure.ToResult();
        }

        if (await db.TripBookings.CountAsync(booking => booking.TripId == tripId, ct) >= TripRules.MaxBookingsPerTrip)
        {
            return TripInput.LimitReached($"A trip can have at most {TripRules.MaxBookingsPerTrip} bookings.");
        }

        var now = clock.GetUtcNow();
        var booking = new Booking
        {
            Id = Guid.NewGuid(),
            TripId = tripId,
            Kind = parsed.Kind,
            Title = parsed.Title,
            Provider = parsed.Provider,
            ConfirmationCode = participant ? parsed.Code : null,
            StartsAt = parsed.StartsAt,
            EndsAt = parsed.EndsAt,
            Location = parsed.Location,
            Url = parsed.Url,
            CostCents = parsed.Cost,
            Currency = parsed.Currency,
            PaidById = parsed.PaidBy,
            Notes = parsed.Notes,
            Status = parsed.Status,
            CreatedById = membership.UserId,
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.TripBookings.Add(booking);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        await TripInput.AuditAsync(audit, "booking.created", membership.UserId, id, "Booking", booking.Id, new { TripId = tripId, Kind = booking.Kind.ToString(), booking.Title }, ct);
        return Results.Created($"/api/spaces/{id}/trips/{tripId}/bookings/{booking.Id}", await views.BookingAsync(id, booking, participant, ct));
    }

    private static async Task<IResult> UpdateAsync(
        Guid id, Guid tripId, Guid bookingId, BookingRequest request, HttpContext http, FramilyDbContext db, TripViews views,
        IAuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var (trip, participant) = await LoadAsync(db, id, tripId, membership.UserId, ct);
        var booking = trip is null ? null : await db.TripBookings.FirstOrDefaultAsync(entry => entry.Id == bookingId && entry.TripId == tripId, ct);
        if (trip is null || booking is null)
        {
            return SpaceProblems.NotFound();
        }

        if (!TripAccess.CanEdit(trip, participant, membership))
        {
            return SpaceProblems.Forbidden();
        }

        var (parsed, failure) = await ParseAsync(request, trip, db, clock, ct);
        if (parsed is null)
        {
            return failure.ToResult();
        }

        booking.Kind = parsed.Kind;
        booking.Title = parsed.Title;
        booking.Provider = parsed.Provider;
        if (participant)
        {
            booking.ConfirmationCode = parsed.Code;
        }

        booking.StartsAt = parsed.StartsAt;
        booking.EndsAt = parsed.EndsAt;
        booking.Location = parsed.Location;
        booking.Url = parsed.Url;
        booking.CostCents = parsed.Cost;
        booking.PaidById = parsed.PaidBy;
        booking.Notes = parsed.Notes;
        booking.Status = parsed.Status;
        booking.UpdatedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);

        await TripInput.AuditAsync(audit, "booking.updated", membership.UserId, id, "Booking", booking.Id, new { TripId = tripId, Kind = booking.Kind.ToString(), booking.Title }, ct);
        return Results.Ok(await views.BookingAsync(id, booking, participant, ct));
    }

    private static async Task<IResult> DeleteAsync(
        Guid id, Guid tripId, Guid bookingId, HttpContext http, FramilyDbContext db, IAuditLog audit, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var (trip, participant) = await LoadAsync(db, id, tripId, membership.UserId, ct);
        var booking = trip is null ? null : await db.TripBookings.FirstOrDefaultAsync(entry => entry.Id == bookingId && entry.TripId == tripId, ct);
        if (trip is null || booking is null)
        {
            return SpaceProblems.NotFound();
        }

        if (!TripAccess.CanEdit(trip, participant, membership))
        {
            return SpaceProblems.Forbidden();
        }

        db.TripBookings.Remove(booking);
        await db.SaveChangesAsync(ct);
        await TripInput.AuditAsync(audit, "booking.deleted", membership.UserId, id, "Booking", booking.Id, new { TripId = tripId, Kind = booking.Kind.ToString(), booking.Title }, ct);
        return Results.NoContent();
    }

    private static async Task<IResult> ShareExpenseAsync(
        Guid id, Guid tripId, Guid bookingId, ShareExpenseRequest? request, HttpContext http, FramilyDbContext db, TripViews views,
        ExpenseWriter writer, IAuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM trip_bookings WHERE \"Id\" = {bookingId} FOR UPDATE", ct);
        var (trip, participant) = await LoadAsync(db, id, tripId, membership.UserId, ct);
        var booking = trip is null ? null : await db.TripBookings.FirstOrDefaultAsync(entry => entry.Id == bookingId && entry.TripId == tripId, ct);
        if (trip is null || booking is null)
        {
            return SpaceProblems.NotFound();
        }

        if (!TripAccess.CanEdit(trip, participant, membership))
        {
            return SpaceProblems.Forbidden();
        }

        if (booking.CostCents is not > 0)
        {
            return ValidationFailure.Single("costCents", "Only a booking with a cost can be shared as an expense.");
        }

        if (booking.Status == BookingStatus.Cancelled)
        {
            return SpaceProblems.Problem(StatusCodes.Status409Conflict, "booking_cancelled", "A cancelled booking cannot be shared as an expense.");
        }

        if (booking.SharedExpenseId is { } linked
            && await db.Expenses.AnyAsync(expense => expense.Id == linked && expense.DeletedAt == null, ct))
        {
            return SpaceProblems.Problem(StatusCodes.Status409Conflict, "already_shared", "This booking is already shared as an expense.");
        }

        List<Guid> users;
        if (request?.SplitAmong is { } chosen)
        {
            users = chosen.Distinct().ToList();
            if (users.Count == 0)
            {
                return ValidationFailure.Single("splitAmong", "Choose at least one person.");
            }
        }
        else
        {
            users = await db.TripParticipants.AsNoTracking().Where(entry => entry.TripId == tripId).Select(entry => entry.UserId).ToListAsync(ct);
            if (users.Count == 0)
            {
                return ValidationFailure.Single("splitAmong", "The trip has no participants; choose who shares this expense.");
            }
        }

        var payer = booking.PaidById ?? membership.UserId;
        var everyone = users.Append(payer).Distinct().ToList();
        var present = await db.SpaceMembers.CountAsync(member => member.SpaceId == id && everyone.Contains(member.UserId), ct);
        if (present != everyone.Count)
        {
            return ValidationFailure.Single("splitAmong", "Everyone involved must be a member of this space.");
        }

        var description = booking.Title.Length > ExpenseRules.MaxDescriptionLength ? booking.Title[..ExpenseRules.MaxDescriptionLength] : booking.Title;
        var expense = await writer.CreateAsync(
            new NewExpense(
                id, membership.UserId, payer, description, booking.CostCents.Value, booking.Currency, TripInput.Today(clock), SplitType.Equal,
                ExpenseSplitter.Equal(booking.CostCents.Value, users)),
            ct);
        booking.SharedExpenseId = expense.Id;
        booking.UpdatedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        await TripInput.AuditAsync(audit, "booking.shared", membership.UserId, id, "Booking", booking.Id, new { TripId = tripId, ExpenseId = expense.Id }, ct);
        return Results.Ok(await views.BookingAsync(id, booking, participant, ct));
    }

    private static async Task<IResult> BudgetAsync(Guid id, Guid tripId, FramilyDbContext db, TripViews views, CancellationToken ct)
    {
        var trip = await TripEndpoints.ActiveTrips(db, id).AsNoTracking().FirstOrDefaultAsync(item => item.Id == tripId, ct);
        return trip is null ? SpaceProblems.NotFound() : Results.Ok(await views.BudgetAsync(trip, ct));
    }
}
