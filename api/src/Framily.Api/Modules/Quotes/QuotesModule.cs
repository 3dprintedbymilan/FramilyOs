using System.Text.Json;
using Framily.Api.Modules.Spaces;
using Framily.Api.Shared.Audit;
using Framily.Api.Shared.Persistence;
using Framily.Api.Shared.Web;
using Microsoft.EntityFrameworkCore;
using Accounts = Framily.Api.Modules.Accounts;

namespace Framily.Api.Modules.Quotes;

public sealed class QuotesModule : FramilyModule
{
    public override string Name => "Quotes";

    public override void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<MemberAuthors>();
        services.AddScoped<QuoteViews>();
        services.AddScoped<Accounts.IPersonalDataSource, QuotesPersonalData>();
    }

    public override void MapRootEndpoints(IEndpointRouteBuilder app)
    {
        var quotes = app.MapGroup("/api/spaces/{id:guid}/quotes").RequireAuthorization();
        quotes.AddEndpointFilter(new SpaceAccessFilter(SpaceRole.Member, QuoteRules.ModuleKey));

        quotes.MapPost("", CreateAsync);
        quotes.MapGet("", ListAsync);
        quotes.MapGet("/random", RandomAsync);
        quotes.MapGet("/{quoteId:guid}", GetAsync);
        quotes.MapPut("/{quoteId:guid}", UpdateAsync);
        quotes.MapDelete("/{quoteId:guid}", DeleteAsync);
        quotes.MapPut("/{quoteId:guid}/favorite", FavoriteAsync);
        quotes.MapDelete("/{quoteId:guid}/favorite", UnfavoriteAsync);
    }

    private sealed record ParsedQuote(string Text, string? AttributedToName, Guid? AttributedToUserId, DateOnly? SaidOn, string? Context);

    private static string Json(object details) => JsonSerializer.Serialize(details, JsonSerializerOptions.Web);

    private static Task AuditAsync(IAuditLog audit, string action, Guid actor, Guid spaceId, Guid quoteId, object? details, CancellationToken ct) =>
        audit.RecordAsync(
            new AuditRecord(action, ActorUserId: actor, SpaceId: spaceId, TargetType: "Quote", TargetId: quoteId.ToString(), DetailsJson: details is null ? null : Json(details)),
            ct);

    private static IQueryable<Quote> ActiveQuotes(FramilyDbContext db, Guid spaceId) =>
        db.Quotes.Where(quote => quote.SpaceId == spaceId && quote.DeletedAt == null);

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

    private static async Task<(ParsedQuote? Value, ValidationFailure Failure)> ParseAsync(
        QuoteRequest request, Guid spaceId, Guid? currentAttribution, FramilyDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var failure = new ValidationFailure();
        var text = request.Text?.Trim();
        CheckText(failure, "text", text, 1, QuoteRules.MaxTextLength, "The quote");

        var name = InputText.Clean(request.AttributedToName);
        if (request.AttributedToUserId is null && name is not null)
        {
            CheckText(failure, "attributedToName", name, 1, QuoteRules.MaxNameLength, "The name");
        }

        var context = InputText.Clean(request.Context);
        if (context is not null)
        {
            CheckText(failure, "context", context, 0, QuoteRules.MaxContextLength, "The context");
        }

        DateOnly? saidOn = null;
        if (!string.IsNullOrWhiteSpace(request.SaidOn))
        {
            var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
            if (!InputText.TryParseDate(request.SaidOn.Trim(), out var date) || date < QuoteRules.EarliestDate || date > today.AddDays(QuoteRules.MaxDaysAhead))
            {
                failure.Add("saidOn", "The date must be between 1900-01-01 and tomorrow, formatted as YYYY-MM-DD.");
            }
            else
            {
                saidOn = date;
            }
        }

        if (request.AttributedToUserId is { } userId && userId != currentAttribution
            && !await db.SpaceMembers.AsNoTracking().AnyAsync(member => member.SpaceId == spaceId && member.UserId == userId, ct))
        {
            failure.Add("attributedToUserId", "The person must be a member of this space.");
        }

        if (failure.Any)
        {
            return (null, failure);
        }

        return (new ParsedQuote(text!, request.AttributedToUserId is null ? name : null, request.AttributedToUserId, saidOn, context), failure);
    }

    private static async Task<IResult> CreateAsync(
        Guid id, QuoteRequest request, HttpContext http, FramilyDbContext db, QuoteViews views,
        IAuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var (parsed, failure) = await ParseAsync(request, id, null, db, clock, ct);
        if (parsed is null)
        {
            return failure.ToResult();
        }

        var quote = new Quote
        {
            Id = Guid.NewGuid(),
            SpaceId = id,
            CreatedById = membership.UserId,
            Text = parsed.Text,
            AttributedToName = parsed.AttributedToName,
            AttributedToUserId = parsed.AttributedToUserId,
            SaidOn = parsed.SaidOn,
            Context = parsed.Context,
            CreatedAt = clock.GetUtcNow(),
        };
        db.Quotes.Add(quote);
        await db.SaveChangesAsync(ct);
        await AuditAsync(audit, "quote.created", membership.UserId, id, quote.Id, new { quote.AttributedToUserId }, ct);
        return Results.Created($"/api/spaces/{id}/quotes/{quote.Id}", await views.QuoteAsync(quote, membership, ct));
    }

    public static string EscapeLike(string text) =>
        text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal);

    private static async Task<IResult> ListAsync(
        Guid id, string? search, Guid? attributedTo, bool? favorites, string? cursor, int? limit,
        HttpContext http, FramilyDbContext db, QuoteViews views, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var query = ActiveQuotes(db, id).AsNoTracking();

        if (search is not null)
        {
            var term = search.Trim();
            if (term.Length < QuoteRules.MinSearchLength || term.Length > QuoteRules.MaxSearchLength || !InputText.IsStorable(term))
            {
                return ValidationFailure.Single("search", $"The search must be {QuoteRules.MinSearchLength} to {QuoteRules.MaxSearchLength} characters.");
            }

            var pattern = "%" + EscapeLike(term) + "%";
            query = query.Where(quote =>
                EF.Functions.ILike(quote.Text, pattern, "\\")
                || (quote.Context != null && EF.Functions.ILike(quote.Context, pattern, "\\"))
                || (quote.AttributedToName != null && EF.Functions.ILike(quote.AttributedToName, pattern, "\\"))
                || (quote.AttributedToUserId != null
                    && db.Users.Any(user => user.Id == quote.AttributedToUserId && EF.Functions.ILike(user.DisplayName, pattern, "\\"))));
        }

        if (attributedTo is { } person)
        {
            query = query.Where(quote => quote.AttributedToUserId == person);
        }

        if (favorites == true)
        {
            var me = membership.UserId;
            query = query.Where(quote => db.QuoteFavorites.Any(favorite => favorite.QuoteId == quote.Id && favorite.UserId == me));
        }

        if (cursor is not null)
        {
            if (!QuoteCursor.TryDecode(cursor, out var saidOn, out var createdAt, out var lastId))
            {
                return KeysetCursor.InvalidCursor();
            }

            query = saidOn is { } day
                ? query.Where(quote => quote.SaidOn == null
                    || quote.SaidOn < day
                    || (quote.SaidOn == day && (quote.CreatedAt < createdAt || (quote.CreatedAt == createdAt && quote.Id.CompareTo(lastId) < 0))))
                : query.Where(quote => quote.SaidOn == null
                    && (quote.CreatedAt < createdAt || (quote.CreatedAt == createdAt && quote.Id.CompareTo(lastId) < 0)));
        }

        var take = KeysetCursor.ClampLimit(limit);
        var rows = await query
            .OrderBy(quote => quote.SaidOn == null)
            .ThenByDescending(quote => quote.SaidOn)
            .ThenByDescending(quote => quote.CreatedAt)
            .ThenByDescending(quote => quote.Id)
            .Take(take + 1)
            .ToListAsync(ct);
        var page = rows.Take(take).ToList();
        var next = rows.Count > take ? QuoteCursor.Encode(page[^1].SaidOn, page[^1].CreatedAt, page[^1].Id) : null;
        return Results.Ok(new CursorPage<QuoteView>(await views.QuotesAsync(page, membership, ct), next));
    }

    private static async Task<IResult> RandomAsync(Guid id, HttpContext http, FramilyDbContext db, QuoteViews views, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var quote = await ActiveQuotes(db, id).AsNoTracking().OrderBy(_ => EF.Functions.Random()).FirstOrDefaultAsync(ct);
        return quote is null ? Results.NoContent() : Results.Ok(await views.QuoteAsync(quote, membership, ct));
    }

    private static async Task<IResult> GetAsync(Guid id, Guid quoteId, HttpContext http, FramilyDbContext db, QuoteViews views, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var quote = await ActiveQuotes(db, id).AsNoTracking().FirstOrDefaultAsync(item => item.Id == quoteId, ct);
        return quote is null ? SpaceProblems.NotFound() : Results.Ok(await views.QuoteAsync(quote, membership, ct));
    }

    private static async Task<IResult> UpdateAsync(
        Guid id, Guid quoteId, QuoteRequest request, HttpContext http, FramilyDbContext db, QuoteViews views,
        IAuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var quote = await ActiveQuotes(db, id).FirstOrDefaultAsync(item => item.Id == quoteId, ct);
        if (quote is null)
        {
            return SpaceProblems.NotFound();
        }

        if (!QuoteAccess.CanManage(quote.CreatedById, membership))
        {
            return SpaceProblems.Forbidden();
        }

        var (parsed, failure) = await ParseAsync(request, id, quote.AttributedToUserId, db, clock, ct);
        if (parsed is null)
        {
            return failure.ToResult();
        }

        quote.Text = parsed.Text;
        quote.AttributedToName = parsed.AttributedToName;
        quote.AttributedToUserId = parsed.AttributedToUserId;
        quote.SaidOn = parsed.SaidOn;
        quote.Context = parsed.Context;
        quote.UpdatedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await AuditAsync(audit, "quote.updated", membership.UserId, id, quote.Id, new { quote.AttributedToUserId }, ct);
        return Results.Ok(await views.QuoteAsync(quote, membership, ct));
    }

    private static async Task<IResult> DeleteAsync(
        Guid id, Guid quoteId, HttpContext http, FramilyDbContext db, IAuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var quote = await ActiveQuotes(db, id).FirstOrDefaultAsync(item => item.Id == quoteId, ct);
        if (quote is null)
        {
            return SpaceProblems.NotFound();
        }

        if (!QuoteAccess.CanManage(quote.CreatedById, membership))
        {
            return SpaceProblems.Forbidden();
        }

        quote.DeletedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await AuditAsync(audit, "quote.deleted", membership.UserId, id, quote.Id, null, ct);
        return Results.NoContent();
    }

    private static async Task<IResult> FavoriteAsync(Guid id, Guid quoteId, HttpContext http, FramilyDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        if (!await ActiveQuotes(db, id).AnyAsync(item => item.Id == quoteId, ct))
        {
            return SpaceProblems.NotFound();
        }

        var userId = membership.UserId;
        var now = clock.GetUtcNow();
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO quote_favorites (\"QuoteId\", \"UserId\", \"CreatedAt\") VALUES ({quoteId}, {userId}, {now}) ON CONFLICT DO NOTHING", ct);
        return Results.NoContent();
    }

    private static async Task<IResult> UnfavoriteAsync(Guid id, Guid quoteId, HttpContext http, FramilyDbContext db, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        if (!await ActiveQuotes(db, id).AnyAsync(item => item.Id == quoteId, ct))
        {
            return SpaceProblems.NotFound();
        }

        var userId = membership.UserId;
        await db.QuoteFavorites.Where(favorite => favorite.QuoteId == quoteId && favorite.UserId == userId).ExecuteDeleteAsync(ct);
        return Results.NoContent();
    }
}
