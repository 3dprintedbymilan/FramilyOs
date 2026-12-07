using Framily.Api.Modules.Spaces;
using Framily.Api.Shared.Audit;
using Framily.Api.Shared.Persistence;
using Framily.Api.Shared.Web;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Modules.Trips;

public static class FestivalEndpoints
{
    public static void Map(RouteGroupBuilder space)
    {
        space.MapPost("/festivals", CreateAsync);
        space.MapGet("/festivals", ListAsync);
        space.MapGet("/festivals/{festivalId:guid}", GetAsync);
        space.MapPut("/festivals/{festivalId:guid}", UpdateAsync);
        space.MapDelete("/festivals/{festivalId:guid}", DeleteAsync);
        space.MapPost("/festivals/{festivalId:guid}/acts", AddActAsync);
        space.MapPut("/festivals/{festivalId:guid}/acts/{actId:guid}", UpdateActAsync);
        space.MapDelete("/festivals/{festivalId:guid}/acts/{actId:guid}", DeleteActAsync);
        space.MapPut("/festivals/{festivalId:guid}/acts/{actId:guid}/want", WantAsync);
        space.MapDelete("/festivals/{festivalId:guid}/acts/{actId:guid}/want", UnwantAsync);
        space.MapGet("/festivals/{festivalId:guid}/schedule", ScheduleAsync);
        space.MapGet("/festivals/{festivalId:guid}/group", GroupAsync);
    }

    internal static IQueryable<Festival> Active(FramilyDbContext db, Guid spaceId) =>
        db.Festivals.Where(festival => festival.SpaceId == spaceId && festival.DeletedAt == null);

    private sealed record ParsedFestival(string Name, string? Location, DateOnly Start, DateOnly End, string? Url, string? Notes, Guid? TripId);

    private static (ParsedFestival? Value, ValidationFailure Failure) Parse(FestivalRequest request, TimeProvider clock)
    {
        var failure = new ValidationFailure();
        var name = request.Name?.Trim();
        TripInput.CheckText(failure, "name", name, 1, FestivalRules.MaxNameLength, "The name");
        var location = TripInput.OptionalText(failure, "location", request.Location, FestivalRules.MaxLocationLength, "The location");
        var notes = TripInput.OptionalText(failure, "notes", request.Notes, FestivalRules.MaxNotesLength, "The notes");
        var url = TripInput.OptionalUrl(failure, request.Url);

        var start = default(DateOnly);
        var end = default(DateOnly);
        var startOk = InputText.TryParseDate(request.StartDate, out start) && TripInput.InRange(start, clock);
        var endOk = InputText.TryParseDate(request.EndDate, out end) && TripInput.InRange(end, clock);
        if (!startOk)
        {
            failure.Add("startDate", "The start date must be formatted as YYYY-MM-DD, after 1999 and not too far ahead.");
        }

        if (!endOk)
        {
            failure.Add("endDate", "The end date must be formatted as YYYY-MM-DD, after 1999 and not too far ahead.");
        }

        if (startOk && endOk)
        {
            if (end < start)
            {
                failure.Add("endDate", "The end date must be on or after the start date.");
            }
            else if (end.DayNumber - start.DayNumber + 1 > FestivalRules.MaxDays)
            {
                failure.Add("endDate", $"A festival can last at most {FestivalRules.MaxDays} days.");
            }
        }

        return failure.Any ? (null, failure) : (new ParsedFestival(name!, location, start, end, url, notes, request.TripId), failure);
    }

    private sealed record ParsedAct(string Name, string? Stage, DateTimeOffset StartsAt, DateTimeOffset? EndsAt, string? Notes);

    private static (ParsedAct? Value, ValidationFailure Failure) ParseAct(FestivalActRequest request, Festival festival)
    {
        var failure = new ValidationFailure();
        var name = request.Name?.Trim();
        TripInput.CheckText(failure, "name", name, 1, FestivalRules.MaxNameLength, "The name");
        var stage = TripInput.OptionalText(failure, "stage", request.Stage, FestivalRules.MaxStageLength, "The stage");
        var notes = TripInput.OptionalText(failure, "notes", request.Notes, FestivalRules.MaxActNotesLength, "The notes");

        var earliest = new DateTimeOffset(festival.StartDate.AddDays(-1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var latest = new DateTimeOffset(festival.EndDate.AddDays(2).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var starts = request.StartsAt?.ToUniversalTime();
        if (starts is not { } start)
        {
            failure.Add("startsAt", "The start time is required.");
        }
        else if (start < earliest || start > latest)
        {
            failure.Add("startsAt", "The start time must fall within the days of the festival.");
        }

        var ends = request.EndsAt?.ToUniversalTime();
        if (ends is { } end)
        {
            if (starts is null)
            {
                failure.Add("endsAt", "An end time needs a start time.");
            }
            else if (end < starts)
            {
                failure.Add("endsAt", "The end time must not be before the start time.");
            }
            else if (end - starts > TimeSpan.FromHours(FestivalRules.MaxActHours))
            {
                failure.Add("endsAt", $"An act can last at most {FestivalRules.MaxActHours} hours.");
            }
        }

        return failure.Any ? (null, failure) : (new ParsedAct(name!, stage, starts!.Value, ends, notes), failure);
    }

    private static async Task<IResult> CreateAsync(
        Guid id, FestivalRequest request, HttpContext http, FramilyDbContext db, FestivalViews views, IAuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var (parsed, failure) = Parse(request, clock);
        if (parsed is null)
        {
            return failure.ToResult();
        }

        if (parsed.TripId is not null && !await TripEndpoints.ActiveTrips(db, id).AnyAsync(trip => trip.Id == parsed.TripId, ct))
        {
            return ValidationFailure.Single("tripId", "The trip must belong to this space.");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await TripInput.LockSpaceAsync(db, id, ct);
        if (await Active(db, id).CountAsync(ct) >= FestivalRules.MaxPerSpace)
        {
            return TripInput.LimitReached($"A space can have at most {FestivalRules.MaxPerSpace} festivals.");
        }

        var now = clock.GetUtcNow();
        var festival = new Festival
        {
            Id = Guid.NewGuid(),
            SpaceId = id,
            TripId = parsed.TripId,
            CreatedById = membership.UserId,
            Name = parsed.Name,
            Location = parsed.Location,
            StartDate = parsed.Start,
            EndDate = parsed.End,
            Url = parsed.Url,
            Notes = parsed.Notes,
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.Festivals.Add(festival);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        await TripInput.AuditAsync(audit, "festival.created", membership.UserId, id, "Festival", festival.Id, new { festival.Name }, ct);
        return Results.Created($"/api/spaces/{id}/festivals/{festival.Id}", await views.FestivalAsync(festival, membership, ct));
    }

    private static async Task<IResult> ListAsync(
        Guid id, string? when, string? cursor, int? limit, HttpContext http, FramilyDbContext db, FestivalViews views, TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var query = Active(db, id).AsNoTracking();
        var upcoming = false;
        if (when is not null)
        {
            var today = TripInput.Today(clock);
            switch (when.ToLowerInvariant())
            {
                case "upcoming":
                    upcoming = true;
                    query = query.Where(festival => festival.EndDate >= today);
                    break;
                case "past":
                    query = query.Where(festival => festival.EndDate < today);
                    break;
                default:
                    return ValidationFailure.Single("when", "The value must be upcoming or past.");
            }
        }

        if (cursor is not null)
        {
            if (!TripCursor.TryDecode(cursor, out var startDate, out var lastId))
            {
                return KeysetCursor.InvalidCursor();
            }

            query = upcoming
                ? query.Where(festival => festival.StartDate > startDate || (festival.StartDate == startDate && festival.Id.CompareTo(lastId) > 0))
                : query.Where(festival => festival.StartDate < startDate || (festival.StartDate == startDate && festival.Id.CompareTo(lastId) < 0));
        }

        var take = KeysetCursor.ClampLimit(limit);
        var ordered = upcoming
            ? query.OrderBy(festival => festival.StartDate).ThenBy(festival => festival.Id)
            : query.OrderByDescending(festival => festival.StartDate).ThenByDescending(festival => festival.Id);
        var rows = await ordered.Take(take + 1).ToListAsync(ct);
        var page = rows.Take(take).ToList();
        var next = rows.Count > take ? TripCursor.Encode(page[^1].StartDate, page[^1].Id) : null;
        return Results.Ok(new CursorPage<FestivalView>(await views.FestivalsAsync(page, membership, ct), next));
    }

    private static async Task<IResult> GetAsync(Guid id, Guid festivalId, HttpContext http, FramilyDbContext db, FestivalViews views, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var festival = await Active(db, id).AsNoTracking().FirstOrDefaultAsync(item => item.Id == festivalId, ct);
        return festival is null ? SpaceProblems.NotFound() : Results.Ok(await views.FestivalAsync(festival, membership, ct));
    }

    private static async Task<IResult> UpdateAsync(
        Guid id, Guid festivalId, FestivalRequest request, HttpContext http, FramilyDbContext db, FestivalViews views, IAuditLog audit,
        TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var festival = await Active(db, id).FirstOrDefaultAsync(item => item.Id == festivalId, ct);
        if (festival is null)
        {
            return SpaceProblems.NotFound();
        }

        if (!FestivalAccess.CanManage(festival, membership))
        {
            return SpaceProblems.Forbidden();
        }

        var (parsed, failure) = Parse(request, clock);
        if (parsed is null)
        {
            return failure.ToResult();
        }

        if (parsed.TripId is not null && !await TripEndpoints.ActiveTrips(db, id).AnyAsync(trip => trip.Id == parsed.TripId, ct))
        {
            return ValidationFailure.Single("tripId", "The trip must belong to this space.");
        }

        festival.Name = parsed.Name;
        festival.Location = parsed.Location;
        festival.StartDate = parsed.Start;
        festival.EndDate = parsed.End;
        festival.Url = parsed.Url;
        festival.Notes = parsed.Notes;
        festival.TripId = parsed.TripId;
        festival.UpdatedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await TripInput.AuditAsync(audit, "festival.updated", membership.UserId, id, "Festival", festival.Id, new { festival.Name }, ct);
        return Results.Ok(await views.FestivalAsync(festival, membership, ct));
    }

    private static async Task<IResult> DeleteAsync(
        Guid id, Guid festivalId, HttpContext http, FramilyDbContext db, IAuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var festival = await Active(db, id).FirstOrDefaultAsync(item => item.Id == festivalId, ct);
        if (festival is null)
        {
            return SpaceProblems.NotFound();
        }

        if (!FestivalAccess.CanManage(festival, membership))
        {
            return SpaceProblems.Forbidden();
        }

        festival.DeletedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await TripInput.AuditAsync(audit, "festival.deleted", membership.UserId, id, "Festival", festival.Id, new { festival.Name }, ct);
        return Results.NoContent();
    }

    private static async Task<IResult> AddActAsync(
        Guid id, Guid festivalId, FestivalActRequest request, HttpContext http, FramilyDbContext db, FestivalViews views, IAuditLog audit,
        TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM festivals WHERE \"Id\" = {festivalId} FOR UPDATE", ct);
        var festival = await Active(db, id).AsNoTracking().FirstOrDefaultAsync(item => item.Id == festivalId, ct);
        if (festival is null)
        {
            return SpaceProblems.NotFound();
        }

        var (parsed, failure) = ParseAct(request, festival);
        if (parsed is null)
        {
            return failure.ToResult();
        }

        if (await db.FestivalActs.CountAsync(act => act.FestivalId == festivalId, ct) >= FestivalRules.MaxActsPerFestival)
        {
            return TripInput.LimitReached($"A festival can have at most {FestivalRules.MaxActsPerFestival} acts.");
        }

        var act = new FestivalAct
        {
            Id = Guid.NewGuid(),
            FestivalId = festivalId,
            CreatedById = membership.UserId,
            Name = parsed.Name,
            Stage = parsed.Stage,
            StartsAt = parsed.StartsAt,
            EndsAt = parsed.EndsAt,
            Notes = parsed.Notes,
            CreatedAt = clock.GetUtcNow(),
        };
        db.FestivalActs.Add(act);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        await TripInput.AuditAsync(audit, "festival.act_created", membership.UserId, id, "FestivalAct", act.Id, new { FestivalId = festivalId, act.Name }, ct);
        return Results.Created($"/api/spaces/{id}/festivals/{festivalId}/schedule", await views.ActAsync(act, membership.UserId, ct));
    }

    private static async Task<IResult> UpdateActAsync(
        Guid id, Guid festivalId, Guid actId, FestivalActRequest request, HttpContext http, FramilyDbContext db, FestivalViews views,
        IAuditLog audit, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var festival = await Active(db, id).AsNoTracking().FirstOrDefaultAsync(item => item.Id == festivalId, ct);
        var act = festival is null ? null : await db.FestivalActs.FirstOrDefaultAsync(entry => entry.Id == actId && entry.FestivalId == festivalId, ct);
        if (festival is null || act is null)
        {
            return SpaceProblems.NotFound();
        }

        if (!FestivalAccess.CanManageAct(festival, act, membership))
        {
            return SpaceProblems.Forbidden();
        }

        var (parsed, failure) = ParseAct(request, festival);
        if (parsed is null)
        {
            return failure.ToResult();
        }

        act.Name = parsed.Name;
        act.Stage = parsed.Stage;
        act.StartsAt = parsed.StartsAt;
        act.EndsAt = parsed.EndsAt;
        act.Notes = parsed.Notes;
        await db.SaveChangesAsync(ct);
        await TripInput.AuditAsync(audit, "festival.act_updated", membership.UserId, id, "FestivalAct", act.Id, new { FestivalId = festivalId, act.Name }, ct);
        return Results.Ok(await views.ActAsync(act, membership.UserId, ct));
    }

    private static async Task<IResult> DeleteActAsync(
        Guid id, Guid festivalId, Guid actId, HttpContext http, FramilyDbContext db, IAuditLog audit, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var festival = await Active(db, id).AsNoTracking().FirstOrDefaultAsync(item => item.Id == festivalId, ct);
        var act = festival is null ? null : await db.FestivalActs.FirstOrDefaultAsync(entry => entry.Id == actId && entry.FestivalId == festivalId, ct);
        if (festival is null || act is null)
        {
            return SpaceProblems.NotFound();
        }

        if (!FestivalAccess.CanManageAct(festival, act, membership))
        {
            return SpaceProblems.Forbidden();
        }

        db.FestivalActs.Remove(act);
        await db.SaveChangesAsync(ct);
        await TripInput.AuditAsync(audit, "festival.act_deleted", membership.UserId, id, "FestivalAct", act.Id, new { FestivalId = festivalId, act.Name }, ct);
        return Results.NoContent();
    }

    private static async Task<IResult> WantAsync(
        Guid id, Guid festivalId, Guid actId, HttpContext http, FramilyDbContext db, FestivalViews views, TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var festival = await Active(db, id).AsNoTracking().FirstOrDefaultAsync(item => item.Id == festivalId, ct);
        var act = festival is null ? null : await db.FestivalActs.AsNoTracking().FirstOrDefaultAsync(entry => entry.Id == actId && entry.FestivalId == festivalId, ct);
        if (festival is null || act is null)
        {
            return SpaceProblems.NotFound();
        }

        var userId = membership.UserId;
        var now = clock.GetUtcNow();
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO festival_act_wants (\"ActId\", \"UserId\", \"CreatedAt\") VALUES ({actId}, {userId}, {now}) ON CONFLICT DO NOTHING", ct);
        return Results.Ok(await views.ActAsync(act, userId, ct));
    }

    private static async Task<IResult> UnwantAsync(
        Guid id, Guid festivalId, Guid actId, HttpContext http, FramilyDbContext db, FestivalViews views, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var festival = await Active(db, id).AsNoTracking().FirstOrDefaultAsync(item => item.Id == festivalId, ct);
        var act = festival is null ? null : await db.FestivalActs.AsNoTracking().FirstOrDefaultAsync(entry => entry.Id == actId && entry.FestivalId == festivalId, ct);
        if (festival is null || act is null)
        {
            return SpaceProblems.NotFound();
        }

        var userId = membership.UserId;
        await db.FestivalActWants.Where(want => want.ActId == actId && want.UserId == userId).ExecuteDeleteAsync(ct);
        return Results.Ok(await views.ActAsync(act, userId, ct));
    }

    private static async Task<IResult> ScheduleAsync(
        Guid id, Guid festivalId, bool? mine, HttpContext http, FramilyDbContext db, FestivalViews views, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        if (!await Active(db, id).AnyAsync(item => item.Id == festivalId, ct))
        {
            return SpaceProblems.NotFound();
        }

        var userId = membership.UserId;
        var query = db.FestivalActs.AsNoTracking().Where(act => act.FestivalId == festivalId);
        if (mine == true)
        {
            query = query.Where(act => db.FestivalActWants.Any(want => want.ActId == act.Id && want.UserId == userId));
        }

        var rows = await query.ToListAsync(ct);
        var ordered = rows
            .OrderBy(act => act.StartsAt)
            .ThenBy(act => act.Stage, StringComparer.Ordinal)
            .ThenBy(act => act.Name, StringComparer.Ordinal)
            .ThenBy(act => act.Id)
            .ToList();
        return Results.Ok(new CursorPage<FestivalActView>(await views.ActsAsync(festivalId, ordered, userId, ct), null));
    }

    private static async Task<IResult> GroupAsync(Guid id, Guid festivalId, HttpContext http, FramilyDbContext db, FestivalViews views, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var festival = await Active(db, id).AsNoTracking().FirstOrDefaultAsync(item => item.Id == festivalId, ct);
        return festival is null ? SpaceProblems.NotFound() : Results.Ok(await views.GroupAsync(festival, membership.UserId, ct));
    }
}
