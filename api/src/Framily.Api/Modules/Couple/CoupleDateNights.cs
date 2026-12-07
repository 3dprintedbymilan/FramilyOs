using Framily.Api.Modules.Events;
using Framily.Api.Modules.Spaces;
using Framily.Api.Shared.Audit;
using Framily.Api.Shared.Notifications;
using Framily.Api.Shared.Persistence;
using Framily.Api.Shared.Web;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Modules.Couple;

public sealed partial class CoupleModule
{
    private sealed record ParsedDateNight(string Title, string? Notes, string? Location, long? EstimatedCostCents);

    private static IQueryable<CoupleDateNight> ActiveDateNights(FramilyDbContext db, Guid spaceId) =>
        db.CoupleDateNights.Where(idea => idea.SpaceId == spaceId && idea.DeletedAt == null);

    private static (ParsedDateNight? Value, ValidationFailure Failure) ParseDateNight(DateNightRequest request)
    {
        var failure = new ValidationFailure();
        var title = request.Title?.Trim();
        CheckText(failure, "title", title, 1, CoupleRules.MaxDateNightTitleLength, "The title");
        var notes = InputText.Clean(request.Notes);
        if (notes is not null)
        {
            CheckText(failure, "notes", notes, 0, CoupleRules.MaxDateNightNotesLength, "The notes");
        }

        var location = InputText.Clean(request.Location);
        if (location is not null)
        {
            CheckText(failure, "location", location, 0, CoupleRules.MaxDateNightLocationLength, "The location");
        }

        if (request.EstimatedCostCents is < 0 or > CoupleRules.MaxCostCents)
        {
            failure.Add("estimatedCostCents", "The estimated cost must be zero or more and not unreasonably large.");
        }

        return failure.Any ? (null, failure) : (new ParsedDateNight(title!, notes, location, request.EstimatedCostCents), failure);
    }

    private static async Task<IResult> CreateDateNightAsync(
        Guid id, DateNightRequest request, HttpContext http, FramilyDbContext db, CoupleViews views, IAuditLog audit,
        TimeProvider clock, CancellationToken cancellationToken)
    {
        var membership = http.GetSpaceMembership();
        var (parsed, failure) = ParseDateNight(request);
        if (parsed is null)
        {
            return failure.ToResult();
        }

        if (await ActiveDateNights(db, id).CountAsync(cancellationToken) >= CoupleRules.MaxDateNightsPerSpace)
        {
            return SpaceProblems.Problem(StatusCodes.Status409Conflict, "limit_reached", $"A couple space can hold at most {CoupleRules.MaxDateNightsPerSpace} date night ideas.");
        }

        var idea = new CoupleDateNight
        {
            Id = Guid.NewGuid(),
            SpaceId = id,
            CreatedById = membership.UserId,
            Title = parsed.Title,
            Notes = parsed.Notes,
            Location = parsed.Location,
            EstimatedCostCents = parsed.EstimatedCostCents,
            Status = DateNightStatus.Idea,
            CreatedAt = clock.GetUtcNow(),
        };
        db.CoupleDateNights.Add(idea);
        await db.SaveChangesAsync(cancellationToken);
        await AuditAsync(audit, "couple.datenight.created", membership.UserId, id, "DateNight", idea.Id, null, cancellationToken);
        return Results.Created($"/api/spaces/{id}/couple/date-nights/{idea.Id}", (await views.DateNightsAsync(id, [idea], cancellationToken))[0]);
    }

    private static async Task<IResult> ListDateNightsAsync(
        Guid id, string? status, FramilyDbContext db, CoupleViews views, CancellationToken cancellationToken)
    {
        DateNightStatus? wanted = null;
        if (status is not null)
        {
            if (!TryEnum(status, out DateNightStatus parsed))
            {
                return ValidationFailure.Single("status", "The status must be Idea, Planned or Done.");
            }

            wanted = parsed;
        }

        var rows = await ActiveDateNights(db, id).AsNoTracking().OrderByDescending(idea => idea.CreatedAt).ThenByDescending(idea => idea.Id).ToListAsync(cancellationToken);
        var items = await views.DateNightsAsync(id, rows, cancellationToken);
        if (wanted is { } filter)
        {
            items = items.Where(item => item.Status == filter.ToString()).ToList();
        }

        return Results.Ok(new CursorPage<DateNightIdeaView>(items, null));
    }

    private static async Task<IResult> RandomDateNightAsync(Guid id, FramilyDbContext db, CoupleViews views, CancellationToken cancellationToken)
    {
        var rows = await ActiveDateNights(db, id).AsNoTracking().ToListAsync(cancellationToken);
        var live = await views.LiveEventsAsync(rows, cancellationToken);
        var ideas = rows.Where(idea => CoupleViews.EffectiveStatus(idea, live) == DateNightStatus.Idea).ToList();
        if (ideas.Count == 0)
        {
            return Results.NoContent();
        }

        var pick = ideas[Random.Shared.Next(ideas.Count)];
        return Results.Ok((await views.DateNightsAsync(id, [pick], cancellationToken))[0]);
    }

    private static async Task<IResult> GetDateNightAsync(Guid id, Guid ideaId, FramilyDbContext db, CoupleViews views, CancellationToken cancellationToken)
    {
        var idea = await ActiveDateNights(db, id).AsNoTracking().FirstOrDefaultAsync(row => row.Id == ideaId, cancellationToken);
        return idea is null ? SpaceProblems.NotFound() : Results.Ok((await views.DateNightsAsync(id, [idea], cancellationToken))[0]);
    }

    private static async Task<IResult> UpdateDateNightAsync(
        Guid id, Guid ideaId, DateNightRequest request, HttpContext http, FramilyDbContext db, CoupleViews views, IAuditLog audit,
        TimeProvider clock, CancellationToken cancellationToken)
    {
        var membership = http.GetSpaceMembership();
        var idea = await ActiveDateNights(db, id).FirstOrDefaultAsync(row => row.Id == ideaId, cancellationToken);
        if (idea is null)
        {
            return SpaceProblems.NotFound();
        }

        var (parsed, failure) = ParseDateNight(request);
        if (parsed is null)
        {
            return failure.ToResult();
        }

        idea.Title = parsed.Title;
        idea.Notes = parsed.Notes;
        idea.Location = parsed.Location;
        idea.EstimatedCostCents = parsed.EstimatedCostCents;
        idea.UpdatedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(cancellationToken);
        await AuditAsync(audit, "couple.datenight.updated", membership.UserId, id, "DateNight", idea.Id, null, cancellationToken);
        return Results.Ok((await views.DateNightsAsync(id, [idea], cancellationToken))[0]);
    }

    private static async Task<IResult> DeleteDateNightAsync(
        Guid id, Guid ideaId, HttpContext http, FramilyDbContext db, IAuditLog audit, TimeProvider clock, CancellationToken cancellationToken)
    {
        var membership = http.GetSpaceMembership();
        var idea = await ActiveDateNights(db, id).FirstOrDefaultAsync(row => row.Id == ideaId, cancellationToken);
        if (idea is null)
        {
            return SpaceProblems.NotFound();
        }

        idea.DeletedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(cancellationToken);
        await AuditAsync(audit, "couple.datenight.deleted", membership.UserId, id, "DateNight", idea.Id, null, cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> PlanDateNightAsync(
        Guid id, Guid ideaId, PlanDateNightRequest request, HttpContext http, FramilyDbContext db, CoupleViews views, ISpaceAccess access,
        IAuditLog audit, INotifier notifier, TimeProvider clock, CancellationToken cancellationToken)
    {
        var membership = http.GetSpaceMembership();
        if (!await access.IsModuleEnabledAsync(membership, EventRules.ModuleKey, cancellationToken))
        {
            return SpaceProblems.ModuleDisabled();
        }

        var idea = await ActiveDateNights(db, id).FirstOrDefaultAsync(row => row.Id == ideaId, cancellationToken);
        if (idea is null)
        {
            return SpaceProblems.NotFound();
        }

        var now = clock.GetUtcNow();
        var failure = new ValidationFailure();
        if (request.StartsAt is null)
        {
            failure.Add("startsAt", "A start time is required.");
        }
        else if (request.StartsAt.Value.ToUniversalTime() < now - EventRules.MaxPastStart)
        {
            failure.Add("startsAt", "The start may not be more than a day in the past.");
        }

        if (request.StartsAt is { } far && far.ToUniversalTime() > now.AddYears(CoupleRules.MaxYearsAhead))
        {
            failure.Add("startsAt", "The start may not be more than five years ahead.");
        }

        if (!EventTimeZones.IsValid(request.TimeZone))
        {
            failure.Add("timeZone", "Choose a valid IANA time zone, for example Europe/Brussels.");
        }

        var minutes = request.DurationMinutes ?? CoupleRules.DefaultDurationMinutes;
        if (minutes < CoupleRules.MinDurationMinutes || minutes > CoupleRules.MaxDurationMinutes)
        {
            failure.Add("durationMinutes", $"The duration must be between {CoupleRules.MinDurationMinutes} and {CoupleRules.MaxDurationMinutes} minutes.");
        }

        if (failure.Any)
        {
            return failure.ToResult();
        }

        var live = await views.LiveEventsAsync([idea], cancellationToken);
        var status = CoupleViews.EffectiveStatus(idea, live);
        if (status == DateNightStatus.Done)
        {
            return SpaceProblems.Problem(StatusCodes.Status409Conflict, "already_done", "This date night is already done.");
        }

        if (status == DateNightStatus.Planned)
        {
            return SpaceProblems.Problem(StatusCodes.Status409Conflict, "already_planned", "This date night is already planned.");
        }

        var startsAt = request.StartsAt!.Value.ToUniversalTime();
        var planned = new Event
        {
            Id = Guid.NewGuid(),
            SpaceId = id,
            CreatedById = membership.UserId,
            Title = idea.Title,
            Description = idea.Notes,
            StartsAt = startsAt,
            EndsAt = startsAt.AddMinutes(minutes),
            TimeZone = request.TimeZone!,
            Location = idea.Location,
            CreatedAt = now,
        };
        var members = await db.SpaceMembers.AsNoTracking().Where(member => member.SpaceId == id).Select(member => member.UserId).ToListAsync(cancellationToken);
        db.Events.Add(planned);
        db.EventRsvps.AddRange(members.Select(member => new EventRsvp { EventId = planned.Id, UserId = member, Status = RsvpStatus.Going, RespondedAt = now }));
        idea.Status = DateNightStatus.Planned;
        idea.PlannedFor = startsAt;
        idea.EventId = planned.Id;
        idea.UpdatedAt = now;
        await db.SaveChangesAsync(cancellationToken);
        await AuditAsync(audit, "couple.datenight.planned", membership.UserId, id, "DateNight", idea.Id, new { eventId = planned.Id }, cancellationToken);

        var partners = members.Where(member => member != membership.UserId).ToList();
        await notifier.NotifyAsync(
            partners, EventRules.Types.Invited,
            new EventNotificationPayload(planned.Id, planned.Title, planned.StartsAt, planned.TimeZone, await SpaceNameAsync(db, id, cancellationToken)),
            id, cancellationToken);
        return Results.Ok((await views.DateNightsAsync(id, [idea], cancellationToken))[0]);
    }

    private static async Task<IResult> MarkDateNightDoneAsync(
        Guid id, Guid ideaId, DateNightDoneRequest request, HttpContext http, FramilyDbContext db, CoupleViews views, IAuditLog audit,
        TimeProvider clock, CancellationToken cancellationToken)
    {
        var membership = http.GetSpaceMembership();
        var idea = await ActiveDateNights(db, id).FirstOrDefaultAsync(row => row.Id == ideaId, cancellationToken);
        if (idea is null)
        {
            return SpaceProblems.NotFound();
        }

        if (request.Rating is < 1 or > 5)
        {
            return ValidationFailure.Single("rating", "The rating must be between 1 and 5.");
        }

        if (idea.Status == DateNightStatus.Done)
        {
            return SpaceProblems.Problem(StatusCodes.Status409Conflict, "already_done", "This date night is already done.");
        }

        var now = clock.GetUtcNow();
        idea.Status = DateNightStatus.Done;
        idea.Rating = request.Rating;
        idea.DoneAt = now;
        idea.UpdatedAt = now;
        await db.SaveChangesAsync(cancellationToken);
        await AuditAsync(audit, "couple.datenight.done", membership.UserId, id, "DateNight", idea.Id, new { rated = request.Rating is not null }, cancellationToken);
        return Results.Ok((await views.DateNightsAsync(id, [idea], cancellationToken))[0]);
    }
}
