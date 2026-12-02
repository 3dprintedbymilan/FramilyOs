using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Framily.Api.Modules.Expenses;
using Framily.Api.Modules.Lists;
using Framily.Api.Modules.Spaces;
using Framily.Api.Shared.Audit;
using Framily.Api.Shared.Persistence;
using Framily.Api.Shared.Web;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Modules.Trips;

public sealed record TripRequest(
    string? Name,
    string? Destination,
    string? StartDate,
    string? EndDate,
    string? Description,
    Guid? CoverMediaItemId,
    string? Status,
    long? BudgetCents,
    string? Currency,
    List<Guid>? ParticipantUserIds);

public sealed record ItineraryItemRequest(
    string? Day, string? StartTime, string? EndTime, string? Title, string? Location, string? Notes, string? Url, string? Kind);

public sealed record ItineraryReorderRequest(string? Day, List<string?>? ItemIds);

public sealed record BookingRequest(
    string? Kind,
    string? Title,
    string? Provider,
    string? ConfirmationCode,
    DateTimeOffset? StartsAt,
    DateTimeOffset? EndsAt,
    string? Location,
    string? Url,
    long? CostCents,
    string? Currency,
    Guid? PaidByUserId,
    string? Notes,
    string? Status);

public sealed record ShareExpenseRequest(List<Guid>? SplitAmong);

public sealed record TripCounts(int ItineraryItems, int Bookings, int PackingItems, int PackedItems);

public sealed record TripView(
    Guid Id,
    Guid SpaceId,
    string Name,
    string? Destination,
    DateOnly? StartDate,
    DateOnly? EndDate,
    string? Description,
    Guid? CoverMediaItemId,
    string Status,
    long? BudgetCents,
    string Currency,
    IReadOnlyList<MemberAuthor> Participants,
    MemberAuthor CreatedBy,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    bool CanManage,
    bool CanEdit,
    bool IsParticipant,
    TripCounts Counts,
    long SpentCents);

public sealed record ItineraryItemView(
    Guid Id,
    Guid TripId,
    DateOnly Day,
    string? StartTime,
    string? EndTime,
    string Title,
    string? Location,
    string? Notes,
    string? Url,
    string Kind,
    int Position,
    MemberAuthor CreatedBy,
    DateTimeOffset CreatedAt);

public sealed record ItineraryDayView(DateOnly Day, IReadOnlyList<ItineraryItemView> Items);

public sealed record ItineraryView(IReadOnlyList<ItineraryDayView> Days);

public sealed record BookingView(
    Guid Id,
    Guid TripId,
    string Kind,
    string Title,
    string? Provider,
    string? ConfirmationCode,
    DateTimeOffset? StartsAt,
    DateTimeOffset? EndsAt,
    string? Location,
    string? Url,
    long? CostCents,
    string Currency,
    MemberAuthor? PaidBy,
    Guid? SharedExpenseId,
    string? Notes,
    string Status,
    MemberAuthor CreatedBy,
    DateTimeOffset CreatedAt);

public sealed record BudgetKindView(string Kind, long Cents);

public sealed record BudgetPersonView(MemberAuthor User, long PaidCents);

public sealed record BudgetView(
    long? BudgetCents,
    long SpentCents,
    string Currency,
    IReadOnlyList<BudgetKindView> ByKind,
    IReadOnlyList<BudgetPersonView> ByPerson,
    long? RemainingCents);

public sealed record TripNotificationPayload(
    Guid SpaceId,
    string SpaceName,
    Guid TripId,
    string TripName,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? By,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Change = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? DaysBefore = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? StartDate = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? InvitedBy = null);

public static class TripCursor
{
    public static string Encode(DateOnly sortDate, Guid id) =>
        KeysetCursor.Encode($"{sortDate.ToDateTime(TimeOnly.MinValue).Ticks}.{id:N}");

    public static bool TryDecode(string? cursor, out DateOnly sortDate, out Guid id)
    {
        sortDate = default;
        id = default;
        var parts = KeysetCursor.Split(cursor, 2);
        if (parts is null || !KeysetCursor.TryTicks(parts[0], out var instant) || !Guid.TryParseExact(parts[1], "N", out id))
        {
            return false;
        }

        sortDate = DateOnly.FromDateTime(instant.UtcDateTime);
        return true;
    }
}

public static class TripAccess
{
    public static bool CanManage(Trip trip, SpaceMembership membership) =>
        (trip.CreatedById is not null && trip.CreatedById == membership.UserId) || membership.Role >= SpaceRole.Admin;

    public static bool CanEdit(Trip trip, bool participant, SpaceMembership membership) => participant || CanManage(trip, membership);

    public static TripStatus EffectiveStatus(Trip trip, DateOnly today)
    {
        if (trip.Status == TripStatus.Cancelled || trip.StartDate is not { } start)
        {
            return trip.Status;
        }

        var end = trip.EndDate ?? start;
        if (today > end)
        {
            return TripStatus.Done;
        }

        return today >= start ? TripStatus.Ongoing : trip.Status;
    }
}

public static class TripInput
{
    public static string Json(object details) => JsonSerializer.Serialize(details, JsonSerializerOptions.Web);

    public static Task AuditAsync(
        IAuditLog audit, string action, Guid actor, Guid spaceId, string targetType, Guid targetId, object? details, CancellationToken ct) =>
        audit.RecordAsync(
            new AuditRecord(action, ActorUserId: actor, SpaceId: spaceId, TargetType: targetType, TargetId: targetId.ToString(), DetailsJson: details is null ? null : Json(details)),
            ct);

    public static bool TryEnum<T>(string? text, out T value) where T : struct, Enum =>
        Enum.TryParse(text, true, out value) && Enum.IsDefined(value) && !int.TryParse(text, out _);

    public static DateOnly Today(TimeProvider clock) => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    public static void CheckText(ValidationFailure failure, string field, string? text, int min, int max, string label)
    {
        if (text is null || text.Length < min || text.Length > max)
        {
            failure.Add(field, min == 0 ? $"{label} must be at most {max} characters." : $"{label} must be {min} to {max} characters.");
        }
        else if (!InputText.IsStorable(text))
        {
            failure.Add(field, $"{label} contains characters that cannot be stored.");
        }
    }

    public static string? OptionalText(ValidationFailure failure, string field, string? raw, int max, string label)
    {
        var text = InputText.Clean(raw);
        if (text is not null)
        {
            CheckText(failure, field, text, 0, max, label);
        }

        return text;
    }

    public static string? OptionalUrl(ValidationFailure failure, string? raw)
    {
        var url = InputText.Clean(raw);
        if (url is not null && !IsSafeUrl(url))
        {
            failure.Add("url", "The link must be a valid https address of at most 500 characters.");
        }

        return url;
    }

    public static bool IsSafeUrl(string url) =>
        url.Length <= TripRules.MaxUrlLength
        && !url.Any(character => char.IsWhiteSpace(character) || char.IsControl(character))
        && Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && string.IsNullOrEmpty(uri.UserInfo)
        && uri.Host.Length > 0;

    public static bool TryParseTime(string? text, out TimeOnly time) =>
        TimeOnly.TryParseExact(text, ["HH:mm", "H:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out time);

    public static string FormatTime(TimeOnly time) => time.ToString("HH:mm", CultureInfo.InvariantCulture);

    public static bool InRange(DateOnly date, TimeProvider clock) =>
        date >= TripRules.EarliestDate && date <= Today(clock).AddYears(TripRules.MaxYearsAhead);

    public static bool InstantInRange(DateTimeOffset instant, TimeProvider clock) =>
        instant >= new DateTimeOffset(TripRules.EarliestDate.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero)
        && instant <= clock.GetUtcNow().AddYears(TripRules.MaxYearsAhead);

    public static string EscapeLike(string text) =>
        text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal);

    public static Task LockTripAsync(FramilyDbContext db, Guid tripId, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM trips WHERE \"Id\" = {tripId} FOR UPDATE", ct);

    public static Task LockSpaceAsync(FramilyDbContext db, Guid spaceId, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM spaces WHERE \"Id\" = {spaceId} FOR UPDATE", ct);

    public static IResult LimitReached(string detail) =>
        SpaceProblems.Problem(StatusCodes.Status409Conflict, "limit_reached", detail);
}

public sealed class TripViews(FramilyDbContext db, MemberAuthors authors, TimeProvider clock)
{
    public async Task<List<TripView>> TripsAsync(IReadOnlyList<Trip> trips, SpaceMembership membership, CancellationToken cancellationToken)
    {
        if (trips.Count == 0)
        {
            return [];
        }

        var ids = trips.Select(trip => trip.Id).ToList();
        var participantRows = await db.TripParticipants
            .AsNoTracking()
            .Where(participant => ids.Contains(participant.TripId))
            .OrderBy(participant => participant.JoinedAt)
            .ThenBy(participant => participant.UserId)
            .ToListAsync(cancellationToken);
        var itinerary = await db.TripItineraryItems
            .AsNoTracking()
            .Where(item => ids.Contains(item.TripId))
            .GroupBy(item => item.TripId)
            .Select(group => new { TripId = group.Key, Total = group.Count() })
            .ToDictionaryAsync(row => row.TripId, row => row.Total, cancellationToken);
        var bookings = await db.TripBookings
            .AsNoTracking()
            .Where(booking => ids.Contains(booking.TripId))
            .GroupBy(booking => booking.TripId)
            .Select(group => new
            {
                TripId = group.Key,
                Total = group.Count(),
                Spent = group.Where(booking => booking.Status != BookingStatus.Cancelled).Sum(booking => booking.CostCents ?? 0),
            })
            .ToDictionaryAsync(row => row.TripId, cancellationToken);
        var packing = await db.ListItems
            .AsNoTracking()
            .Join(
                db.Lists.Where(list => list.TripId != null && ids.Contains(list.TripId.Value) && list.Kind == ListKind.Packing && list.DeletedAt == null),
                item => item.ListId,
                list => list.Id,
                (item, list) => new { TripId = list.TripId!.Value, item.Done })
            .GroupBy(row => row.TripId)
            .Select(group => new { TripId = group.Key, Total = group.Count(), Done = group.Count(row => row.Done) })
            .ToDictionaryAsync(row => row.TripId, cancellationToken);

        var author = await authors.ResolveAsync(
            membership.SpaceId,
            trips.Select(trip => trip.CreatedById).Concat(participantRows.Select(participant => (Guid?)participant.UserId)),
            cancellationToken);
        var today = TripInput.Today(clock);

        return trips.Select(trip =>
        {
            var people = participantRows.Where(participant => participant.TripId == trip.Id).ToList();
            var participating = people.Any(participant => participant.UserId == membership.UserId);
            bookings.TryGetValue(trip.Id, out var bookingRow);
            packing.TryGetValue(trip.Id, out var packingRow);
            return new TripView(
                trip.Id,
                trip.SpaceId,
                trip.Name,
                trip.Destination,
                trip.StartDate,
                trip.EndDate,
                trip.Description,
                trip.CoverMediaItemId,
                TripAccess.EffectiveStatus(trip, today).ToString(),
                trip.BudgetCents,
                trip.Currency,
                people.Select(participant => author(participant.UserId)).ToList(),
                author(trip.CreatedById),
                trip.CreatedAt,
                trip.UpdatedAt,
                TripAccess.CanManage(trip, membership),
                TripAccess.CanEdit(trip, participating, membership),
                participating,
                new TripCounts(itinerary.GetValueOrDefault(trip.Id), bookingRow?.Total ?? 0, packingRow?.Total ?? 0, packingRow?.Done ?? 0),
                bookingRow?.Spent ?? 0);
        }).ToList();
    }

    public async Task<TripView> TripAsync(Trip trip, SpaceMembership membership, CancellationToken cancellationToken) =>
        (await TripsAsync([trip], membership, cancellationToken))[0];

    public async Task<List<ItineraryItemView>> ItemsAsync(Guid spaceId, IReadOnlyList<ItineraryItem> items, CancellationToken cancellationToken)
    {
        var author = await authors.ResolveAsync(spaceId, items.Select(item => item.CreatedById), cancellationToken);
        return items.Select(item => new ItineraryItemView(
            item.Id,
            item.TripId,
            item.Day,
            item.StartTime is { } start ? TripInput.FormatTime(start) : null,
            item.EndTime is { } end ? TripInput.FormatTime(end) : null,
            item.Title,
            item.Location,
            item.Notes,
            item.Url,
            item.Kind.ToString(),
            item.Position,
            author(item.CreatedById),
            item.CreatedAt)).ToList();
    }

    public async Task<ItineraryView> ItineraryAsync(Guid spaceId, Guid tripId, CancellationToken cancellationToken)
    {
        var rows = await db.TripItineraryItems.AsNoTracking().Where(item => item.TripId == tripId).ToListAsync(cancellationToken);
        var ordered = rows
            .OrderBy(item => item.Day)
            .ThenBy(item => item.StartTime is null ? 0 : 1)
            .ThenBy(item => item.StartTime)
            .ThenBy(item => item.Position)
            .ThenBy(item => item.Id)
            .ToList();
        var views = await ItemsAsync(spaceId, ordered, cancellationToken);
        var days = views
            .GroupBy(view => view.Day)
            .Select(group => new ItineraryDayView(group.Key, group.ToList()))
            .ToList();
        return new ItineraryView(days);
    }

    public async Task<List<BookingView>> BookingsAsync(
        Guid spaceId, IReadOnlyList<Booking> bookings, bool revealCodes, CancellationToken cancellationToken)
    {
        if (bookings.Count == 0)
        {
            return [];
        }

        var sharedIds = bookings.Where(booking => booking.SharedExpenseId != null).Select(booking => booking.SharedExpenseId!.Value).ToList();
        var live = sharedIds.Count == 0
            ? []
            : (await db.Expenses.AsNoTracking()
                .Where(expense => sharedIds.Contains(expense.Id) && expense.DeletedAt == null)
                .Select(expense => expense.Id)
                .ToListAsync(cancellationToken)).ToHashSet();
        var author = await authors.ResolveAsync(
            spaceId, bookings.SelectMany(booking => new[] { booking.CreatedById, booking.PaidById }), cancellationToken);
        return bookings.Select(booking => new BookingView(
            booking.Id,
            booking.TripId,
            booking.Kind.ToString(),
            booking.Title,
            booking.Provider,
            revealCodes ? booking.ConfirmationCode : null,
            booking.StartsAt,
            booking.EndsAt,
            booking.Location,
            booking.Url,
            booking.CostCents,
            booking.Currency,
            booking.PaidById is null ? null : author(booking.PaidById),
            booking.SharedExpenseId is { } shared && live.Contains(shared) ? shared : null,
            booking.Notes,
            booking.Status.ToString(),
            author(booking.CreatedById),
            booking.CreatedAt)).ToList();
    }

    public async Task<BookingView> BookingAsync(Guid spaceId, Booking booking, bool revealCodes, CancellationToken cancellationToken) =>
        (await BookingsAsync(spaceId, [booking], revealCodes, cancellationToken))[0];

    public async Task<BudgetView> BudgetAsync(Trip trip, CancellationToken cancellationToken)
    {
        var counted = await db.TripBookings
            .AsNoTracking()
            .Where(booking => booking.TripId == trip.Id && booking.Status != BookingStatus.Cancelled && booking.CostCents != null)
            .Select(booking => new { booking.Kind, booking.PaidById, Cents = booking.CostCents!.Value })
            .ToListAsync(cancellationToken);
        var spent = counted.Sum(row => row.Cents);
        var byKind = counted
            .GroupBy(row => row.Kind)
            .Select(group => new BudgetKindView(group.Key.ToString(), group.Sum(row => row.Cents)))
            .Where(row => row.Cents > 0)
            .OrderByDescending(row => row.Cents)
            .ThenBy(row => row.Kind, StringComparer.Ordinal)
            .ToList();
        var payers = counted.Where(row => row.PaidById != null).GroupBy(row => row.PaidById!.Value).ToList();
        var author = await authors.ResolveAsync(trip.SpaceId, payers.Select(group => (Guid?)group.Key), cancellationToken);
        var byPerson = payers
            .Select(group => new BudgetPersonView(author(group.Key), group.Sum(row => row.Cents)))
            .Where(row => row.PaidCents > 0)
            .OrderByDescending(row => row.PaidCents)
            .ThenBy(row => row.User.DisplayName, StringComparer.Ordinal)
            .ToList();
        return new BudgetView(trip.BudgetCents, spent, trip.Currency, byKind, byPerson, trip.BudgetCents is { } budget ? budget - spent : null);
    }
}
