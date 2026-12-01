using System.Globalization;
using System.Text.Json;
using Framily.Api.Modules.Accounts;
using Framily.Api.Modules.Spaces;
using Framily.Api.Shared.Audit;
using Framily.Api.Shared.Notifications;
using Framily.Api.Shared.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Modules.Expenses;

public sealed class ExpensesModule : FramilyModule
{
    public override string Name => "Expenses";

    public override void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<ExpenseViews>();
        services.AddScoped<IPersonalDataSource, ExpensesPersonalData>();
    }

    public override void MapRootEndpoints(IEndpointRouteBuilder app)
    {
        var space = app.MapGroup("/api/spaces/{id:guid}").RequireAuthorization();
        space.AddEndpointFilter(new SpaceAccessFilter(SpaceRole.Member, ExpenseRules.ModuleKey));

        space.MapPost("/expenses", CreateExpenseAsync);
        space.MapGet("/expenses", ListExpensesAsync);
        space.MapGet("/expenses/{expenseId:guid}", GetExpenseAsync);
        space.MapPut("/expenses/{expenseId:guid}", UpdateExpenseAsync);
        space.MapDelete("/expenses/{expenseId:guid}", DeleteExpenseAsync);
        space.MapPost("/settlements", CreateSettlementAsync);
        space.MapGet("/settlements", ListSettlementsAsync);
        space.MapDelete("/settlements/{settlementId:guid}", DeleteSettlementAsync);
        space.MapGet("/balances", GetBalancesAsync);
    }

    private sealed record ParsedExpense(
        string Description,
        long AmountMinor,
        string Currency,
        DateOnly Date,
        Guid PaidBy,
        SplitType SplitType,
        IReadOnlyList<ShareAllocation> Shares);

    private sealed class Failure
    {
        public Dictionary<string, string[]> Errors { get; } = [];

        public string Code { get; private set; } = "validation_failed";

        private bool coded;

        public void Add(string field, string message, string? code = null)
        {
            Errors[field] = [message];
            if (code is not null && !coded)
            {
                Code = code;
                coded = true;
            }
        }

        public IResult ToResult() =>
            Results.ValidationProblem(Errors, extensions: new Dictionary<string, object?> { ["code"] = Code });
    }

    private static string Json(object details) => JsonSerializer.Serialize(details, JsonSerializerOptions.Web);

    private static Task AuditAsync(IAuditLog audit, string action, Guid actor, Guid spaceId, string targetType, Guid targetId, object? details, CancellationToken ct) =>
        audit.RecordAsync(
            new AuditRecord(action, ActorUserId: actor, SpaceId: spaceId, TargetType: targetType, TargetId: targetId.ToString(), DetailsJson: details is null ? null : Json(details)),
            ct);

    private static bool TryParseDate(string? text, out DateOnly date) =>
        DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    private static DateOnly Today(TimeProvider clock) => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    private static bool DateInRange(DateOnly date, TimeProvider clock) =>
        date >= ExpenseRules.EarliestDate && date <= Today(clock).AddDays(ExpenseRules.MaxDaysAhead);

    private static string DateRangeMessage => "The date must be between 2000-01-01 and tomorrow.";

    private static (ParsedExpense? Value, Failure Failure) ParseExpense(ExpenseRequest request, TimeProvider clock)
    {
        var failure = new Failure();

        var description = request.Description?.Trim() ?? "";
        if (description.Length is < 1 or > ExpenseRules.MaxDescriptionLength)
        {
            failure.Add("description", $"Description must be 1 to {ExpenseRules.MaxDescriptionLength} characters.");
        }

        long total = 0;
        if (request.AmountMinor is not { } amount || amount < 1 || amount > ExpenseRules.MaxAmountMinor)
        {
            failure.Add("amountMinor", $"Amount must be between 1 and {ExpenseRules.MaxAmountMinor} minor units.");
        }
        else
        {
            total = amount;
        }

        var currency = request.Currency?.Trim().ToUpperInvariant();
        if (!ExpenseCurrencies.TryGetExponent(currency, out _))
        {
            failure.Add("currency", "This currency is not supported.", "unsupported_currency");
        }

        var date = default(DateOnly);
        if (!TryParseDate(request.Date, out date) || !DateInRange(date, clock))
        {
            failure.Add("date", DateRangeMessage);
        }

        if (request.PaidByUserId is null)
        {
            failure.Add("paidByUserId", "Choose who paid.");
        }

        var splitType = SplitType.Equal;
        var participants = request.Split?.Participants ?? [];
        if (request.Split is null || !Enum.TryParse(request.Split.Type, true, out splitType) || !Enum.IsDefined(splitType) || int.TryParse(request.Split.Type, out _))
        {
            failure.Add("split.type", "The split type must be Equal, Percentage or Exact.");
        }
        else if (participants.Count == 0 || participants.Any(participant => participant is null || participant.UserId is null))
        {
            failure.Add("split.participants", "Choose at least one participant.", "invalid_participant");
        }
        else if (participants.Select(participant => participant.UserId).Distinct().Count() != participants.Count)
        {
            failure.Add("split.participants", "Each participant may appear only once.", "invalid_participant");
        }
        else if (splitType == SplitType.Percentage)
        {
            if (participants.Any(participant => participant.PercentBasisPoints is not { } points || points < 1 || points > ExpenseSplitter.FullBasisPoints))
            {
                failure.Add("split.participants", "Each percentage must be between 1 and 10000 basis points.");
            }
            else if (participants.Sum(participant => (long)participant.PercentBasisPoints!.Value) != ExpenseSplitter.FullBasisPoints)
            {
                failure.Add("split", "Percentages must add up to 100%.", "percentages_must_sum_to_100");
            }
        }
        else if (splitType == SplitType.Exact)
        {
            if (participants.Any(participant => participant.AmountMinor is not { } share || share < 0))
            {
                failure.Add("split.participants", "Each amount must be zero or more.");
            }
            else if (total > 0 && (participants.Any(participant => participant.AmountMinor!.Value > total)
                || participants.Sum(participant => participant.AmountMinor!.Value) != total))
            {
                failure.Add("split", "The amounts must add up to the total.", "amounts_must_sum_to_total");
            }
        }

        if (failure.Errors.Count > 0)
        {
            return (null, failure);
        }

        var users = participants.Select(participant => participant.UserId!.Value).ToList();
        var shares = splitType switch
        {
            SplitType.Percentage => ExpenseSplitter.Percentage(total, participants.Select(participant => (participant.UserId!.Value, participant.PercentBasisPoints!.Value)).ToList()),
            SplitType.Exact => ExpenseSplitter.Exact(total, participants.Select(participant => (participant.UserId!.Value, participant.AmountMinor!.Value)).ToList()),
            _ => ExpenseSplitter.Equal(total, users),
        };

        return (new ParsedExpense(description, total, currency!, date, request.PaidByUserId!.Value, splitType, shares), failure);
    }

    private static async Task<Failure?> CheckMembersAsync(FramilyDbContext db, Guid spaceId, ParsedExpense parsed, CancellationToken ct)
    {
        var wanted = parsed.Shares.Select(share => share.UserId).Append(parsed.PaidBy).Distinct().ToList();
        var present = (await db.SpaceMembers
            .AsNoTracking()
            .Where(member => member.SpaceId == spaceId && wanted.Contains(member.UserId))
            .Select(member => member.UserId)
            .ToListAsync(ct)).ToHashSet();

        var failure = new Failure();
        if (!present.Contains(parsed.PaidBy))
        {
            failure.Add("paidByUserId", "The payer must be a member of this space.", "invalid_participant");
        }

        if (parsed.Shares.Any(share => !present.Contains(share.UserId)))
        {
            failure.Add("split.participants", "Every participant must be a member of this space.", "invalid_participant");
        }

        return failure.Errors.Count > 0 ? failure : null;
    }

    private static IQueryable<Expense> ActiveExpenses(FramilyDbContext db, Guid spaceId) =>
        db.Expenses.Where(expense => expense.SpaceId == spaceId && expense.DeletedAt == null);

    private static async Task NotifySafelyAsync(Func<Task> notify, ILogger logger, string what)
    {
        try
        {
            await notify();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "Could not send {What} notifications", what);
        }
    }

    private static async Task<IResult> CreateExpenseAsync(
        Guid id, ExpenseRequest request, HttpContext http, FramilyDbContext db, ExpenseViews views,
        IAuditLog audit, INotifier notifier, TimeProvider clock, ILogger<ExpensesModule> logger, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var (parsed, failure) = ParseExpense(request, clock);
        if (parsed is null)
        {
            return failure.ToResult();
        }

        if (await CheckMembersAsync(db, id, parsed, ct) is { } memberFailure)
        {
            return memberFailure.ToResult();
        }

        var expense = new Expense
        {
            Id = Guid.NewGuid(),
            SpaceId = id,
            CreatedById = membership.UserId,
            PaidById = parsed.PaidBy,
            Description = parsed.Description,
            AmountMinor = parsed.AmountMinor,
            Currency = parsed.Currency,
            Date = parsed.Date,
            SplitType = parsed.SplitType,
            CreatedAt = clock.GetUtcNow(),
        };
        expense.Shares.AddRange(NewShares(expense.Id, parsed));
        db.Expenses.Add(expense);
        await db.SaveChangesAsync(ct);

        await AuditAsync(audit, "expense.created", membership.UserId, id, "Expense", expense.Id,
            new { expense.Description, expense.AmountMinor, expense.Currency }, ct);

        await NotifySafelyAsync(async () =>
        {
            var spaceName = await db.Spaces.Where(space => space.Id == id).Select(space => space.Name).FirstAsync(ct);
            var addedBy = await db.Users.Where(user => user.Id == membership.UserId).Select(user => user.DisplayName).FirstAsync(ct);
            var recipients = expense.Shares.Select(share => share.UserId).OfType<Guid>().Where(user => user != membership.UserId).ToList();
            await notifier.NotifyAsync(
                recipients,
                ExpenseRules.Types.ExpenseAdded,
                new ExpenseNotificationPayload(expense.Id, expense.Description, expense.AmountMinor, expense.Currency, spaceName, addedBy),
                id,
                ct);
        }, logger, "expense");

        return Results.Created($"/api/spaces/{id}/expenses/{expense.Id}", await views.ExpenseAsync(expense, membership, ct));
    }

    private static IEnumerable<ExpenseShare> NewShares(Guid expenseId, ParsedExpense parsed) =>
        parsed.Shares.Select(share => new ExpenseShare
        {
            Id = Guid.NewGuid(),
            ExpenseId = expenseId,
            UserId = share.UserId,
            AmountMinor = share.AmountMinor,
            PercentBasisPoints = share.PercentBasisPoints,
        });

    private static async Task<IResult> ListExpensesAsync(
        Guid id, string? cursor, int? limit, HttpContext http, FramilyDbContext db, ExpenseViews views, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var query = ActiveExpenses(db, id).AsNoTracking().Include(expense => expense.Shares).AsSplitQuery();
        if (cursor is not null)
        {
            if (!ExpenseCursor.TryDecode(cursor, out var date, out var createdAt, out var lastId))
            {
                return Results.ValidationProblem(
                    new Dictionary<string, string[]> { ["cursor"] = ["The cursor is not valid."] },
                    extensions: new Dictionary<string, object?> { ["code"] = "validation_failed" });
            }

            query = query.Where(expense => expense.Date < date
                || (expense.Date == date && (expense.CreatedAt < createdAt || (expense.CreatedAt == createdAt && expense.Id.CompareTo(lastId) < 0))));
        }

        var take = ExpenseCursor.ClampLimit(limit);
        var rows = await query
            .OrderByDescending(expense => expense.Date)
            .ThenByDescending(expense => expense.CreatedAt)
            .ThenByDescending(expense => expense.Id)
            .Take(take + 1)
            .ToListAsync(ct);
        var page = rows.Take(take).ToList();
        var next = rows.Count > take ? ExpenseCursor.Encode(page[^1].Date, page[^1].CreatedAt, page[^1].Id) : null;
        return Results.Ok(new ExpensesPage<ExpenseView>(await views.ExpensesAsync(page, membership, ct), next));
    }

    private static async Task<IResult> GetExpenseAsync(Guid id, Guid expenseId, HttpContext http, FramilyDbContext db, ExpenseViews views, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var expense = await ActiveExpenses(db, id).AsNoTracking().Include(item => item.Shares).FirstOrDefaultAsync(item => item.Id == expenseId, ct);
        return expense is null ? SpaceProblems.NotFound() : Results.Ok(await views.ExpenseAsync(expense, membership, ct));
    }

    private static async Task<IResult> UpdateExpenseAsync(
        Guid id, Guid expenseId, ExpenseRequest request, HttpContext http, FramilyDbContext db, ExpenseViews views,
        IAuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var expense = await ActiveExpenses(db, id).Include(item => item.Shares).FirstOrDefaultAsync(item => item.Id == expenseId, ct);
        if (expense is null)
        {
            return SpaceProblems.NotFound();
        }

        if (!ExpenseAccess.CanManage(expense.CreatedById, membership))
        {
            return SpaceProblems.Forbidden();
        }

        var (parsed, failure) = ParseExpense(request, clock);
        if (parsed is null)
        {
            return failure.ToResult();
        }

        if (await CheckMembersAsync(db, id, parsed, ct) is { } memberFailure)
        {
            return memberFailure.ToResult();
        }

        db.ExpenseShares.RemoveRange(expense.Shares);
        expense.Description = parsed.Description;
        expense.AmountMinor = parsed.AmountMinor;
        expense.Currency = parsed.Currency;
        expense.Date = parsed.Date;
        expense.PaidById = parsed.PaidBy;
        expense.SplitType = parsed.SplitType;
        expense.UpdatedAt = clock.GetUtcNow();
        var shares = NewShares(expense.Id, parsed).ToList();
        db.ExpenseShares.AddRange(shares);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return SpaceProblems.Problem(StatusCodes.Status409Conflict, "conflict", "The expense was changed by someone else. Reload and try again.");
        }

        await AuditAsync(audit, "expense.updated", membership.UserId, id, "Expense", expense.Id,
            new { expense.Description, expense.AmountMinor, expense.Currency }, ct);
        var saved = await ActiveExpenses(db, id).AsNoTracking().Include(item => item.Shares).FirstAsync(item => item.Id == expenseId, ct);
        return Results.Ok(await views.ExpenseAsync(saved, membership, ct));
    }

    private static async Task<IResult> DeleteExpenseAsync(
        Guid id, Guid expenseId, HttpContext http, FramilyDbContext db, IAuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var expense = await ActiveExpenses(db, id).FirstOrDefaultAsync(item => item.Id == expenseId, ct);
        if (expense is null)
        {
            return SpaceProblems.NotFound();
        }

        if (!ExpenseAccess.CanManage(expense.CreatedById, membership))
        {
            return SpaceProblems.Forbidden();
        }

        expense.DeletedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await AuditAsync(audit, "expense.deleted", membership.UserId, id, "Expense", expense.Id,
            new { expense.Description, expense.AmountMinor, expense.Currency }, ct);
        return Results.NoContent();
    }

    private static async Task<IResult> CreateSettlementAsync(
        Guid id, SettlementRequest request, HttpContext http, FramilyDbContext db, ExpenseViews views,
        IAuditLog audit, INotifier notifier, TimeProvider clock, ILogger<ExpensesModule> logger, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var failure = new Failure();

        if (request.FromUserId is null)
        {
            failure.Add("fromUserId", "Choose who pays.");
        }

        if (request.ToUserId is null)
        {
            failure.Add("toUserId", "Choose who is paid.");
        }
        else if (request.ToUserId == request.FromUserId)
        {
            failure.Add("toUserId", "A payment needs two different people.");
        }

        long amount = 0;
        if (request.AmountMinor is not { } requestedAmount || requestedAmount < 1 || requestedAmount > ExpenseRules.MaxAmountMinor)
        {
            failure.Add("amountMinor", $"Amount must be between 1 and {ExpenseRules.MaxAmountMinor} minor units.");
        }
        else
        {
            amount = requestedAmount;
        }

        var currency = request.Currency?.Trim().ToUpperInvariant();
        if (!ExpenseCurrencies.TryGetExponent(currency, out _))
        {
            failure.Add("currency", "This currency is not supported.", "unsupported_currency");
        }

        var date = Today(clock);
        if (!string.IsNullOrWhiteSpace(request.Date) && (!TryParseDate(request.Date, out date) || !DateInRange(date, clock)))
        {
            failure.Add("date", DateRangeMessage);
        }

        var note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim();
        if (note?.Length > ExpenseRules.MaxNoteLength)
        {
            failure.Add("note", $"The note must be at most {ExpenseRules.MaxNoteLength} characters.");
        }

        if (failure.Errors.Count > 0)
        {
            return failure.ToResult();
        }

        var from = request.FromUserId!.Value;
        var to = request.ToUserId!.Value;
        if (membership.UserId != from && membership.UserId != to && membership.Role < SpaceRole.Admin)
        {
            return SpaceProblems.Forbidden();
        }

        var present = (await db.SpaceMembers
            .AsNoTracking()
            .Where(member => member.SpaceId == id && (member.UserId == from || member.UserId == to))
            .Select(member => member.UserId)
            .ToListAsync(ct)).ToHashSet();
        if (!present.Contains(from))
        {
            failure.Add("fromUserId", "The payer must be a member of this space.", "invalid_participant");
        }

        if (!present.Contains(to))
        {
            failure.Add("toUserId", "The receiver must be a member of this space.", "invalid_participant");
        }

        if (failure.Errors.Count > 0)
        {
            return failure.ToResult();
        }

        var settlement = new Settlement
        {
            Id = Guid.NewGuid(),
            SpaceId = id,
            FromUserId = from,
            ToUserId = to,
            CreatedById = membership.UserId,
            AmountMinor = amount,
            Currency = currency!,
            Date = date,
            Note = note,
            CreatedAt = clock.GetUtcNow(),
        };
        db.Settlements.Add(settlement);
        await db.SaveChangesAsync(ct);

        await AuditAsync(audit, "settlement.created", membership.UserId, id, "Settlement", settlement.Id,
            new { settlement.AmountMinor, settlement.Currency, From = from, To = to }, ct);

        await NotifySafelyAsync(async () =>
        {
            var spaceName = await db.Spaces.Where(space => space.Id == id).Select(space => space.Name).FirstAsync(ct);
            var names = await db.Users.Where(user => user.Id == from || user.Id == to).ToDictionaryAsync(user => user.Id, user => user.DisplayName, ct);
            await notifier.NotifyAsync(
                new[] { from, to }.Where(user => user != membership.UserId).ToList(),
                ExpenseRules.Types.SettlementRecorded,
                new SettlementNotificationPayload(settlement.Id, settlement.AmountMinor, settlement.Currency, spaceName, names.GetValueOrDefault(from, ""), names.GetValueOrDefault(to, "")),
                id,
                ct);
        }, logger, "settlement");

        return Results.Created($"/api/spaces/{id}/settlements/{settlement.Id}", await views.SettlementAsync(settlement, membership, ct));
    }

    private static async Task<IResult> ListSettlementsAsync(
        Guid id, string? cursor, int? limit, HttpContext http, FramilyDbContext db, ExpenseViews views, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var query = db.Settlements.AsNoTracking().Where(settlement => settlement.SpaceId == id && settlement.DeletedAt == null);
        if (cursor is not null)
        {
            if (!ExpenseCursor.TryDecode(cursor, out var date, out var createdAt, out var lastId))
            {
                return Results.ValidationProblem(
                    new Dictionary<string, string[]> { ["cursor"] = ["The cursor is not valid."] },
                    extensions: new Dictionary<string, object?> { ["code"] = "validation_failed" });
            }

            query = query.Where(settlement => settlement.Date < date
                || (settlement.Date == date && (settlement.CreatedAt < createdAt || (settlement.CreatedAt == createdAt && settlement.Id.CompareTo(lastId) < 0))));
        }

        var take = ExpenseCursor.ClampLimit(limit);
        var rows = await query
            .OrderByDescending(settlement => settlement.Date)
            .ThenByDescending(settlement => settlement.CreatedAt)
            .ThenByDescending(settlement => settlement.Id)
            .Take(take + 1)
            .ToListAsync(ct);
        var page = rows.Take(take).ToList();
        var next = rows.Count > take ? ExpenseCursor.Encode(page[^1].Date, page[^1].CreatedAt, page[^1].Id) : null;
        return Results.Ok(new ExpensesPage<SettlementView>(await views.SettlementsAsync(page, membership, ct), next));
    }

    private static async Task<IResult> DeleteSettlementAsync(
        Guid id, Guid settlementId, HttpContext http, FramilyDbContext db, IAuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var settlement = await db.Settlements.FirstOrDefaultAsync(
            item => item.Id == settlementId && item.SpaceId == id && item.DeletedAt == null, ct);
        if (settlement is null)
        {
            return SpaceProblems.NotFound();
        }

        if (!ExpenseAccess.CanManage(settlement.CreatedById, membership))
        {
            return SpaceProblems.Forbidden();
        }

        settlement.DeletedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await AuditAsync(audit, "settlement.deleted", membership.UserId, id, "Settlement", settlement.Id,
            new { settlement.AmountMinor, settlement.Currency }, ct);
        return Results.NoContent();
    }

    private static async Task<IResult> GetBalancesAsync(Guid id, HttpContext http, ExpenseViews views, CancellationToken ct) =>
        Results.Ok(await views.BalancesAsync(http.GetSpaceMembership(), ct));
}
