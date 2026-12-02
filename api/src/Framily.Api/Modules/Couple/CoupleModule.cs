using System.Security.Claims;
using System.Text.Json;
using Framily.Api.Modules.Calendar;
using Framily.Api.Modules.Spaces;
using Framily.Api.Shared.Audit;
using Framily.Api.Shared.Notifications;
using Framily.Api.Shared.Persistence;
using Framily.Api.Shared.Web;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Accounts = Framily.Api.Modules.Accounts;

namespace Framily.Api.Modules.Couple;

public sealed partial class CoupleModule : FramilyModule
{
    public override string Name => "Couple";

    public override void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.TryAddScoped<MemberAuthors>();
        services.TryAddScoped<CalendarQueries>();
        services.AddScoped<CoupleNoteVault>();
        services.AddScoped<CoupleViews>();
        services.AddScoped<CoupleLifecycle>();
        services.AddScoped<CoupleReminderService>();
        services.AddScoped<Shared.Spaces.ISpaceMemberRemovalHook, CoupleMemberRemoval>();
        services.AddScoped<Accounts.IPersonalDataSource, CouplePersonalData>();
    }

    public override void MapRootEndpoints(IEndpointRouteBuilder app)
    {
        var couple = app.MapGroup("/api/spaces/{id:guid}/couple").RequireAuthorization();
        couple.AddEndpointFilter(new SpaceAccessFilter(SpaceRole.Member, CoupleRules.ModuleKey));
        couple.AddEndpointFilter(new CoupleSpaceOnlyFilter());

        couple.MapGet("", GetInfoAsync);
        couple.MapPut("", UpdateInfoAsync);
        couple.MapPost("/end", EndAsync);
        couple.MapGet("/overview", OverviewAsync);

        var timeline = couple.MapGroup("/timeline");
        timeline.MapPost("", CreateEntryAsync);
        timeline.MapGet("", ListEntriesAsync);
        timeline.MapGet("/{entryId:guid}", GetEntryAsync);
        timeline.MapPut("/{entryId:guid}", UpdateEntryAsync);
        timeline.MapDelete("/{entryId:guid}", DeleteEntryAsync);

        var notes = couple.MapGroup("/notes");
        notes.MapPost("", CreateNoteAsync);
        notes.MapGet("", ListNotesAsync);
        notes.MapGet("/{noteId:guid}", GetNoteAsync);
        notes.MapPut("/{noteId:guid}", UpdateNoteAsync);
        notes.MapDelete("/{noteId:guid}", DeleteNoteAsync).AllowWhenArchived();

        var nights = couple.MapGroup("/date-nights");
        nights.MapPost("", CreateDateNightAsync);
        nights.MapGet("", ListDateNightsAsync);
        nights.MapGet("/random", RandomDateNightAsync);
        nights.MapGet("/{ideaId:guid}", GetDateNightAsync);
        nights.MapPut("/{ideaId:guid}", UpdateDateNightAsync);
        nights.MapDelete("/{ideaId:guid}", DeleteDateNightAsync);
        nights.MapPost("/{ideaId:guid}/plan", PlanDateNightAsync);
        nights.MapPost("/{ideaId:guid}/done", MarkDateNightDoneAsync);
    }

    private static string Json(object details) => JsonSerializer.Serialize(details, JsonSerializerOptions.Web);

    private static Task AuditAsync(
        IAuditLog audit, string action, Guid actor, Guid spaceId, string targetType, Guid targetId, object? details, CancellationToken cancellationToken) =>
        audit.RecordAsync(
            new AuditRecord(action, ActorUserId: actor, SpaceId: spaceId, TargetType: targetType, TargetId: targetId.ToString(), DetailsJson: details is null ? null : Json(details)),
            cancellationToken);

    private static bool TryEnum<T>(string? text, out T value) where T : struct, Enum =>
        Enum.TryParse(text, true, out value) && Enum.IsDefined(value) && !int.TryParse(text, out _);

    private static void CheckText(ValidationFailure failure, string field, string? text, int min, int max, string label)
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

    private static async Task<List<Guid>> PartnersAsync(FramilyDbContext db, Guid spaceId, Guid me, CancellationToken cancellationToken) =>
        await db.SpaceMembers
            .AsNoTracking()
            .Where(member => member.SpaceId == spaceId && member.UserId != me)
            .Select(member => member.UserId)
            .ToListAsync(cancellationToken);

    private static Task<string> SpaceNameAsync(FramilyDbContext db, Guid spaceId, CancellationToken cancellationToken) =>
        db.Spaces.AsNoTracking().Where(space => space.Id == spaceId).Select(space => space.Name).FirstAsync(cancellationToken);

    private static Task<string> DisplayNameAsync(FramilyDbContext db, Guid userId, CancellationToken cancellationToken) =>
        db.Users.AsNoTracking().Where(user => user.Id == userId).Select(user => user.DisplayName).FirstAsync(cancellationToken);

    private static async Task<IResult> GetInfoAsync(Guid id, HttpContext http, CoupleViews views, CancellationToken cancellationToken) =>
        Results.Ok(await views.InfoAsync(id, http.GetSpaceMembership().UserId, cancellationToken));

    private static async Task<IResult> UpdateInfoAsync(
        Guid id, UpdateCoupleRequest request, HttpContext http, FramilyDbContext db, CoupleViews views, CoupleLifecycle lifecycle,
        IAuditLog audit, INotifier notifier, TimeProvider clock, CancellationToken cancellationToken)
    {
        var membership = http.GetSpaceMembership();
        var failure = new ValidationFailure();
        var today = CalendarDates.Today(clock);
        DateOnly? start = null;
        if (request.StartDate is not null)
        {
            if (!InputText.TryParseDate(request.StartDate, out var parsed))
            {
                failure.Add("startDate", "The start date must be formatted as YYYY-MM-DD.");
            }
            else if (parsed < CalendarRules.EarliestDate || parsed > today)
            {
                failure.Add("startDate", "The start date must be between 1900-01-01 and today.");
            }
            else
            {
                start = parsed;
            }
        }

        var nickname = InputText.Clean(request.Nickname);
        if (nickname is not null)
        {
            CheckText(failure, "nickname", nickname, 0, CoupleRules.MaxNicknameLength, "The nickname");
        }

        if (failure.Any)
        {
            return failure.ToResult();
        }

        var info = await db.CoupleInfos.FirstOrDefaultAsync(candidate => candidate.SpaceId == id, cancellationToken);
        if (info is null)
        {
            info = new CoupleInfo { SpaceId = id };
            db.CoupleInfos.Add(info);
        }

        var changed = info.StartDate != start || info.Nickname != nickname;
        info.StartDate = start;
        info.Nickname = nickname;
        info.UpdatedById = membership.UserId;
        info.UpdatedAt = clock.GetUtcNow();
        await lifecycle.SyncAnniversaryAsync(info, membership.UserId, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);

        if (changed)
        {
            await AuditAsync(audit, "couple.updated", membership.UserId, id, "Space", id, new { startDateSet = start is not null, nicknameSet = nickname is not null }, cancellationToken);
            var partners = await PartnersAsync(db, id, membership.UserId, cancellationToken);
            var payload = new CoupleNotificationPayload(id, await SpaceNameAsync(db, id, cancellationToken), By: await DisplayNameAsync(db, membership.UserId, cancellationToken));
            await notifier.NotifyAsync(partners, CoupleRules.Types.InfoUpdated, payload, id, cancellationToken);
        }

        return Results.Ok(await views.InfoAsync(id, membership.UserId, cancellationToken));
    }

    private static async Task<IResult> EndAsync(
        Guid id, HttpContext http, CoupleLifecycle lifecycle, IAuditLog audit, CancellationToken cancellationToken)
    {
        var membership = http.GetSpaceMembership();
        await lifecycle.ArchiveAsync(id, membership.UserId, cancellationToken);
        await AuditAsync(audit, "couple.ended", membership.UserId, id, "Space", id, null, cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> OverviewAsync(
        Guid id, HttpContext http, FramilyDbContext db, CoupleViews views, CalendarQueries calendar, TimeProvider clock, CancellationToken cancellationToken)
    {
        var membership = http.GetSpaceMembership();
        var info = await views.InfoAsync(id, membership.UserId, cancellationToken);
        var today = CalendarDates.Today(clock);
        var spaceName = await SpaceNameAsync(db, id, cancellationToken);

        var anniversaryId = await db.CoupleInfos
            .AsNoTracking()
            .Where(candidate => candidate.SpaceId == id)
            .Select(candidate => candidate.AnniversaryDateId)
            .FirstOrDefaultAsync(cancellationToken);
        var spaces = await calendar.SpacesAsync(membership.UserId, id, cancellationToken);
        var items = (await calendar.ItemsAsync(membership.UserId, spaces, today, today.AddDays(CoupleRules.UpcomingWindowDays), cancellationToken))
            .Where(item => anniversaryId is null || item.Id != anniversaryId)
            .ToList();
        if (info.StartDate is { } start)
        {
            var horizon = today.AddDays(CoupleRules.UpcomingWindowDays);
            items.AddRange(CoupleMilestones.All(start, today)
                .Where(milestone => milestone.Date >= today && milestone.Date <= horizon)
                .Select(milestone => new CalendarItem(
                    "milestone", Guid.Empty, id, spaceName, milestone.Label, CalendarQueries.FormatDay(milestone.Date), null, true, null, null, null, "Milestone", null)));
        }

        var upcoming = items
            .OrderBy(item => item.Start, StringComparer.Ordinal)
            .ThenBy(item => item.Type, StringComparer.Ordinal)
            .Take(CoupleRules.UpcomingCount)
            .ToList();

        var recent = await db.CoupleTimelineEntries
            .AsNoTracking()
            .Where(entry => entry.SpaceId == id && entry.DeletedAt == null)
            .OrderByDescending(entry => entry.Date)
            .ThenByDescending(entry => entry.Id)
            .Take(CoupleRules.RecentTimelineCount)
            .ToListAsync(cancellationToken);

        var nights = await db.CoupleDateNights.AsNoTracking().Where(idea => idea.SpaceId == id && idea.DeletedAt == null).ToListAsync(cancellationToken);
        var live = await views.LiveEventsAsync(nights, cancellationToken);
        var now = clock.GetUtcNow();
        var ideaCount = nights.Count(idea => CoupleViews.EffectiveStatus(idea, live) == DateNightStatus.Idea);
        var planned = nights
            .Where(idea => CoupleViews.EffectiveStatus(idea, live) == DateNightStatus.Planned && idea.PlannedFor >= now)
            .OrderBy(idea => idea.PlannedFor)
            .FirstOrDefault();
        var plannedView = planned is null ? null : (await views.DateNightsAsync(id, [planned], cancellationToken))[0];
        var lastDone = nights.Where(idea => idea.Status == DateNightStatus.Done).Max(idea => idea.DoneAt);
        var sharedNotes = await db.CoupleNotes.CountAsync(note => note.SpaceId == id && note.Visibility == NoteVisibility.Shared, cancellationToken);

        return Results.Ok(new CoupleOverview(info, upcoming, await views.EntriesAsync(id, recent, cancellationToken), ideaCount, plannedView, lastDone, sharedNotes));
    }
}
