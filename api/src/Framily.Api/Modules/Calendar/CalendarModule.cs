using System.Buffers.Text;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.RateLimiting;
using Framily.Api.Modules.Accounts;
using Framily.Api.Modules.Calendar.Sync;
using Framily.Api.Modules.Spaces;
using Framily.Api.Shared.Audit;
using Framily.Api.Shared.Persistence;
using Framily.Api.Shared.Web;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Framily.Api.Modules.Calendar;

public sealed class CalendarModule : FramilyModule
{
    public override string Name => "Calendar";

    public override void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.TryAddScoped<MemberAuthors>();
        services.AddScoped<ImportantDateViews>();
        services.AddScoped<CalendarQueries>();
        services.AddScoped<CalendarReminderService>();
        services.AddScoped<CalendarFeedService>();
        services.AddScoped<IPersonalDataSource, CalendarPersonalData>();
        CalendarSyncEndpoints.ConfigureServices(services, configuration);
        services.AddRateLimiter(options => options.AddPolicy(CalendarRules.FeedRateLimitPolicy, context =>
        {
            var limit = context.RequestServices.GetRequiredService<IConfiguration>().GetValue("Calendar:FeedRequestsPerMinute", 30);
            var key = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            return RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = Math.Max(1, limit),
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
            });
        }));
    }

    public override void MapEndpoints(RouteGroupBuilder routes)
    {
        routes.MapGet("/feed/{token}.ics", ServeFeedAsync).RequireRateLimiting(CalendarRules.FeedRateLimitPolicy);
        CalendarSyncEndpoints.MapConnections(routes);
    }

    public override void MapRootEndpoints(IEndpointRouteBuilder app)
    {
        var space = app.MapGroup("/api/spaces/{id:guid}").RequireAuthorization();
        space.AddEndpointFilter(new SpaceAccessFilter(SpaceRole.Member, CalendarRules.ModuleKey));
        space.MapGet("/calendar", SpaceCalendarAsync);

        var dates = space.MapGroup("/important-dates");
        dates.MapPost("", CreateDateAsync);
        dates.MapGet("", ListDatesAsync);
        dates.MapPut("/{dateId:guid}", UpdateDateAsync);
        dates.MapDelete("/{dateId:guid}", DeleteDateAsync);

        var me = app.MapGroup("/api/me").RequireAuthorization();
        me.MapGet("/calendar", MyCalendarAsync);
        me.MapGet("/calendar-feed", GetFeedAsync);
        me.MapPost("/calendar-feed", RotateFeedAsync);
        me.MapDelete("/calendar-feed", RevokeFeedAsync);
        CalendarSyncEndpoints.MapMe(me);
    }

    private sealed record ParsedDate(string Title, DateOnly Date, ImportantDateKind Kind, bool RepeatsYearly, int RemindDaysBefore, string? Notes);

    private static Guid CurrentUserId(HttpContext http) => Guid.Parse(http.User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    private static string Json(object details) => JsonSerializer.Serialize(details, JsonSerializerOptions.Web);

    private static Task AuditAsync(IAuditLog audit, string action, Guid actor, Guid? spaceId, string targetType, Guid targetId, object? details, CancellationToken ct) =>
        audit.RecordAsync(
            new AuditRecord(action, ActorUserId: actor, SpaceId: spaceId, TargetType: targetType, TargetId: targetId.ToString(), DetailsJson: details is null ? null : Json(details)),
            ct);

    private static IQueryable<ImportantDate> ActiveDates(FramilyDbContext db, Guid spaceId) =>
        db.ImportantDates.Where(item => item.SpaceId == spaceId && item.DeletedAt == null);

    private static (ParsedDate? Value, ValidationFailure Failure) Parse(ImportantDateRequest request, TimeProvider clock)
    {
        var failure = new ValidationFailure();
        var title = request.Title?.Trim();
        if (title is null || title.Length is < 1 or > CalendarRules.MaxTitleLength)
        {
            failure.Add("title", $"The title must be 1 to {CalendarRules.MaxTitleLength} characters.");
        }
        else if (!InputText.IsStorable(title))
        {
            failure.Add("title", "The title contains characters that cannot be stored.");
        }

        var date = default(DateOnly);
        if (!InputText.TryParseDate(request.Date, out date))
        {
            failure.Add("date", "The date must be formatted as YYYY-MM-DD.");
        }
        else if (date < CalendarRules.EarliestDate || date > CalendarDates.Today(clock).AddYears(CalendarRules.MaxYearsAhead))
        {
            failure.Add("date", $"The date must be between 1900-01-01 and {CalendarRules.MaxYearsAhead} years ahead.");
        }

        var kind = ImportantDateKind.Custom;
        if (request.Kind is null
            || int.TryParse(request.Kind, out _)
            || !Enum.TryParse(request.Kind, true, out kind)
            || !Enum.IsDefined(kind))
        {
            failure.Add("kind", "The kind must be Anniversary, Milestone or Custom.");
        }

        var remind = request.RemindDaysBefore ?? 1;
        if (!CalendarRules.AllowedRemindDays.Contains(remind))
        {
            failure.Add("remindDaysBefore", "The reminder must be 0, 1 or 7 days before.");
        }

        var notes = InputText.Clean(request.Notes);
        if (notes is not null && (notes.Length > CalendarRules.MaxNotesLength || !InputText.IsStorable(notes)))
        {
            failure.Add("notes", $"The notes must be at most {CalendarRules.MaxNotesLength} characters and storable.");
        }

        return failure.Any
            ? (null, failure)
            : (new ParsedDate(title!, date, kind, request.RepeatsYearly ?? true, remind, notes), failure);
    }

    private static async Task<IResult> CreateDateAsync(
        Guid id, ImportantDateRequest request, HttpContext http, FramilyDbContext db, ImportantDateViews views,
        IAuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var (parsed, failure) = Parse(request, clock);
        if (parsed is null)
        {
            return failure.ToResult();
        }

        if (await ActiveDates(db, id).CountAsync(ct) >= CalendarRules.MaxDatesPerSpace)
        {
            return SpaceProblems.Problem(StatusCodes.Status409Conflict, "limit_reached", $"A space can hold at most {CalendarRules.MaxDatesPerSpace} important dates.");
        }

        var item = new ImportantDate
        {
            Id = Guid.NewGuid(),
            SpaceId = id,
            CreatedById = membership.UserId,
            Title = parsed.Title,
            Date = parsed.Date,
            Kind = parsed.Kind,
            RepeatsYearly = parsed.RepeatsYearly,
            RemindDaysBefore = parsed.RemindDaysBefore,
            Notes = parsed.Notes,
            CreatedAt = clock.GetUtcNow(),
        };
        db.ImportantDates.Add(item);
        await db.SaveChangesAsync(ct);
        await AuditAsync(audit, "date.created", membership.UserId, id, "ImportantDate", item.Id, new { item.Title, Kind = item.Kind.ToString(), item.RepeatsYearly }, ct);
        return Results.Created($"/api/spaces/{id}/important-dates/{item.Id}", (await views.ViewsAsync(id, [item], membership, ct))[0]);
    }

    private static async Task<IResult> ListDatesAsync(Guid id, HttpContext http, FramilyDbContext db, ImportantDateViews views, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var rows = await ActiveDates(db, id).AsNoTracking().ToListAsync(ct);
        return Results.Ok(new ImportantDateList(await views.ViewsAsync(id, rows, membership, ct)));
    }

    private static async Task<IResult> UpdateDateAsync(
        Guid id, Guid dateId, ImportantDateRequest request, HttpContext http, FramilyDbContext db, ImportantDateViews views,
        IAuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var item = await ActiveDates(db, id).FirstOrDefaultAsync(row => row.Id == dateId, ct);
        if (item is null)
        {
            return SpaceProblems.NotFound();
        }

        if (!CalendarAccess.CanManage(item.CreatedById, membership))
        {
            return SpaceProblems.Forbidden();
        }

        var (parsed, failure) = Parse(request, clock);
        if (parsed is null)
        {
            return failure.ToResult();
        }

        item.Title = parsed.Title;
        item.Date = parsed.Date;
        item.Kind = parsed.Kind;
        item.RepeatsYearly = parsed.RepeatsYearly;
        item.RemindDaysBefore = parsed.RemindDaysBefore;
        item.Notes = parsed.Notes;
        item.UpdatedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await AuditAsync(audit, "date.updated", membership.UserId, id, "ImportantDate", item.Id, new { item.Title }, ct);
        return Results.Ok((await views.ViewsAsync(id, [item], membership, ct))[0]);
    }

    private static async Task<IResult> DeleteDateAsync(
        Guid id, Guid dateId, HttpContext http, FramilyDbContext db, IAuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var item = await ActiveDates(db, id).FirstOrDefaultAsync(row => row.Id == dateId, ct);
        if (item is null)
        {
            return SpaceProblems.NotFound();
        }

        if (!CalendarAccess.CanManage(item.CreatedById, membership))
        {
            return SpaceProblems.Forbidden();
        }

        item.DeletedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await AuditAsync(audit, "date.deleted", membership.UserId, id, "ImportantDate", item.Id, new { byCreator = item.CreatedById == membership.UserId }, ct);
        return Results.NoContent();
    }

    private static (DateOnly From, DateOnly To, IResult? Error) ParseRange(string? from, string? to, TimeProvider clock)
    {
        var start = CalendarDates.Today(clock);
        if (from is not null && !InputText.TryParseDate(from, out start))
        {
            return (default, default, ValidationFailure.Single("from", "The from date must be formatted as YYYY-MM-DD."));
        }

        var end = start.AddDays(CalendarRules.DefaultRangeDays);
        if (to is not null && !InputText.TryParseDate(to, out end))
        {
            return (default, default, ValidationFailure.Single("to", "The to date must be formatted as YYYY-MM-DD."));
        }

        if (end < start || end.DayNumber - start.DayNumber > CalendarRules.MaxRangeDays)
        {
            return (default, default, ValidationFailure.Single("to", $"The range must be positive and at most {CalendarRules.MaxRangeDays} days."));
        }

        return (start, end, null);
    }

    private static async Task<IResult> SpaceCalendarAsync(
        Guid id, string? from, string? to, HttpContext http, CalendarQueries queries, TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var (start, end, error) = ParseRange(from, to, clock);
        if (error is not null)
        {
            return error;
        }

        var spaces = await queries.SpacesAsync(membership.UserId, id, ct);
        return Results.Ok(new CalendarResponse(await queries.ItemsAsync(membership.UserId, spaces, start, end, ct)));
    }

    private static async Task<IResult> MyCalendarAsync(
        string? from, string? to, bool? external, HttpContext http, CalendarQueries queries, TimeProvider clock, CancellationToken ct)
    {
        var userId = CurrentUserId(http);
        var (start, end, error) = ParseRange(from, to, clock);
        if (error is not null)
        {
            return error;
        }

        var spaces = await queries.SpacesAsync(userId, null, ct);
        var items = await queries.ItemsAsync(userId, spaces, start, end, ct, external ?? true);
        http.Response.Headers.CacheControl = "private, no-store";
        return Results.Ok(new CalendarResponse(items));
    }

    public static string HashToken(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static async Task<IResult> GetFeedAsync(HttpContext http, FramilyDbContext db, CancellationToken ct)
    {
        var userId = CurrentUserId(http);
        var enabled = await db.CalendarFeeds.AsNoTracking().AnyAsync(feed => feed.UserId == userId, ct);
        return Results.Ok(new CalendarFeedView(null, enabled));
    }

    private static async Task<IResult> RotateFeedAsync(
        HttpContext http, FramilyDbContext db, IOptions<AccountsOptions> accounts, IAuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var userId = CurrentUserId(http);
        var token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(CalendarRules.FeedTokenBytes));
        var hash = HashToken(token);
        var now = clock.GetUtcNow();

        var rotated = await db.CalendarFeeds
            .Where(feed => feed.UserId == userId)
            .ExecuteUpdateAsync(set => set.SetProperty(feed => feed.TokenHash, hash).SetProperty(feed => feed.RotatedAt, now), ct);
        if (rotated == 0)
        {
            db.CalendarFeeds.Add(new CalendarFeed { UserId = userId, TokenHash = hash, CreatedAt = now });
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                db.ChangeTracker.Clear();
                await db.CalendarFeeds
                    .Where(feed => feed.UserId == userId)
                    .ExecuteUpdateAsync(set => set.SetProperty(feed => feed.TokenHash, hash).SetProperty(feed => feed.RotatedAt, now), ct);
            }
        }

        await AuditAsync(audit, rotated == 0 ? "calendar_feed.created" : "calendar_feed.rotated", userId, null, "CalendarFeed", userId, null, ct);
        var url = $"{accounts.Value.WebBaseUrl.TrimEnd('/')}/api/calendar/feed/{token}.ics";
        http.Response.Headers.CacheControl = "no-store";
        return Results.Ok(new CalendarFeedView(url, true));
    }

    private static async Task<IResult> RevokeFeedAsync(HttpContext http, FramilyDbContext db, IAuditLog audit, CancellationToken ct)
    {
        var userId = CurrentUserId(http);
        var removed = await db.CalendarFeeds.Where(feed => feed.UserId == userId).ExecuteDeleteAsync(ct);
        if (removed > 0)
        {
            await AuditAsync(audit, "calendar_feed.revoked", userId, null, "CalendarFeed", userId, null, ct);
        }

        return Results.NoContent();
    }

    private static async Task<IResult> ServeFeedAsync(string token, HttpContext http, CalendarFeedService feeds, CancellationToken ct)
    {
        var candidate = token.Length <= 200 ? token : token[..200];
        var content = await feeds.BuildAsync(HashToken(candidate), ct);
        if (content is null || candidate != token)
        {
            return Results.NotFound();
        }

        http.Response.Headers.CacheControl = "private, max-age=300";
        http.Response.Headers.ContentDisposition = "inline; filename=\"framily.ics\"";
        return Results.Text(content, "text/calendar; charset=utf-8", new UTF8Encoding(false));
    }
}
