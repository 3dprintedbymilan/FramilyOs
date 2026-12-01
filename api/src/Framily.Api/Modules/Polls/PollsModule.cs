using System.Text.Json;
using Framily.Api.Modules.Spaces;
using Framily.Api.Shared.Audit;
using Framily.Api.Shared.Notifications;
using Framily.Api.Shared.Persistence;
using Framily.Api.Shared.Web;
using Microsoft.EntityFrameworkCore;
using Accounts = Framily.Api.Modules.Accounts;

namespace Framily.Api.Modules.Polls;

public sealed class PollsModule : FramilyModule
{
    public override string Name => "Polls";

    public override void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<MemberAuthors>();
        services.AddScoped<PollViews>();
        services.AddScoped<Accounts.IPersonalDataSource, PollsPersonalData>();
    }

    public override void MapRootEndpoints(IEndpointRouteBuilder app)
    {
        var polls = app.MapGroup("/api/spaces/{id:guid}/polls").RequireAuthorization();
        polls.AddEndpointFilter(new SpaceAccessFilter(SpaceRole.Member, PollRules.ModuleKey));

        polls.MapPost("", CreateAsync);
        polls.MapGet("", ListAsync);
        polls.MapGet("/{pollId:guid}", GetAsync);
        polls.MapPut("/{pollId:guid}", UpdateAsync);
        polls.MapDelete("/{pollId:guid}", DeleteAsync);
        polls.MapPost("/{pollId:guid}/options", AddOptionAsync);
        polls.MapDelete("/{pollId:guid}/options/{optionId:guid}", RemoveOptionAsync);
        polls.MapPut("/{pollId:guid}/vote", VoteAsync);
        polls.MapDelete("/{pollId:guid}/vote", ClearVoteAsync);
        polls.MapPost("/{pollId:guid}/close", CloseAsync);
        polls.MapPost("/{pollId:guid}/reopen", ReopenAsync);
    }

    private sealed record ParsedOption(string? Text, DateOnly? Date);

    private sealed record ParsedPoll(
        string Question,
        string? Description,
        PollKind Kind,
        PollOptionType OptionType,
        IReadOnlyList<ParsedOption> Options,
        bool AllowAddOptions,
        bool Anonymous,
        DateTimeOffset? ClosesAt);

    private static string Json(object details) => JsonSerializer.Serialize(details, JsonSerializerOptions.Web);

    private static Task AuditAsync(IAuditLog audit, string action, Guid actor, Guid spaceId, Guid pollId, object? details, CancellationToken ct) =>
        audit.RecordAsync(
            new AuditRecord(action, ActorUserId: actor, SpaceId: spaceId, TargetType: "Poll", TargetId: pollId.ToString(), DetailsJson: details is null ? null : Json(details)),
            ct);

    private static IQueryable<Poll> ActivePolls(FramilyDbContext db, Guid spaceId) =>
        db.Polls.Where(poll => poll.SpaceId == spaceId && poll.DeletedAt == null);

    private static bool TryEnum<T>(string? text, out T value) where T : struct, Enum =>
        Enum.TryParse(text, true, out value) && Enum.IsDefined(value) && !int.TryParse(text, out _);

    private static DateOnly Today(TimeProvider clock) => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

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

    private static ParsedOption? ParseOption(PollOptionType type, PollOptionRequest? request, string field, DateOnly today, ValidationFailure failure)
    {
        if (request is null)
        {
            failure.Add(field, "An option is required.");
            return null;
        }

        if (type == PollOptionType.Text)
        {
            var text = request.Text?.Trim();
            var before = failure.Errors.Count;
            CheckText(failure, field + ".text", text, 1, PollRules.MaxOptionTextLength, "The option text");
            return failure.Errors.Count == before ? new ParsedOption(text, null) : null;
        }

        if (!InputText.TryParseDate(request.Date, out var date))
        {
            failure.Add(field + ".date", "The date must be formatted as YYYY-MM-DD.");
            return null;
        }

        if (date < PollRules.EarliestDate || date < today.AddDays(-1) || date > today.AddYears(PollRules.MaxYearsAhead))
        {
            failure.Add(field + ".date", "The date must not be in the past and must be after 1999.");
            return null;
        }

        return new ParsedOption(null, date);
    }

    private static string OptionKey(ParsedOption option) =>
        option.Date is { } date ? date.ToString("yyyy-MM-dd") : option.Text!.ToUpperInvariant();

    private static void CheckClosesAt(ValidationFailure failure, DateTimeOffset? closesAt, DateTimeOffset now, DateTimeOffset? unchanged = null)
    {
        if (closesAt is not { } value || (unchanged is { } same && (same - value).Duration() < TimeSpan.FromMilliseconds(1)))
        {
            return;
        }

        if (value <= now)
        {
            failure.Add("closesAt", "The closing time must be in the future.");
        }
        else if (value > now.AddYears(PollRules.MaxYearsAhead))
        {
            failure.Add("closesAt", "The closing time is too far ahead.");
        }
    }

    private static (ParsedPoll? Value, ValidationFailure Failure) ParseCreate(PollRequest request, TimeProvider clock)
    {
        var failure = new ValidationFailure();
        var now = clock.GetUtcNow();

        var question = request.Question?.Trim();
        CheckText(failure, "question", question, 1, PollRules.MaxQuestionLength, "The question");
        var description = InputText.Clean(request.Description);
        if (description is not null)
        {
            CheckText(failure, "description", description, 0, PollRules.MaxDescriptionLength, "The description");
        }

        var kind = PollKind.Single;
        if (!TryEnum(request.Kind, out kind))
        {
            failure.Add("kind", "The kind must be Single or Multiple.");
        }

        var optionType = PollOptionType.Text;
        if (!TryEnum(request.OptionType, out optionType))
        {
            failure.Add("optionType", "The option type must be Text or Date.");
        }

        CheckClosesAt(failure, request.ClosesAt, now);

        var options = new List<ParsedOption>();
        if (request.Options is null || request.Options.Count < PollRules.MinOptions || request.Options.Count > PollRules.MaxOptions)
        {
            failure.Add("options", $"A poll needs {PollRules.MinOptions} to {PollRules.MaxOptions} options.");
        }
        else if (!failure.Errors.ContainsKey("optionType"))
        {
            var today = Today(clock);
            for (var index = 0; index < request.Options.Count; index++)
            {
                if (ParseOption(optionType, request.Options[index], $"options[{index}]", today, failure) is { } parsed)
                {
                    options.Add(parsed);
                }
            }

            if (!failure.Any && options.Select(OptionKey).Distinct().Count() != options.Count)
            {
                failure.Add("options", "Every option must be different.");
            }
        }

        if (failure.Any)
        {
            return (null, failure);
        }

        return (new ParsedPoll(question!, description, kind, optionType, options, request.AllowAddOptions ?? false, request.Anonymous ?? false, request.ClosesAt), failure);
    }

    private static async Task NotifySafelyAsync(Func<Task> notify, ILogger logger)
    {
        try
        {
            await notify();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "Could not send poll notifications");
        }
    }

    private static async Task<IResult> CreateAsync(
        Guid id, PollRequest request, HttpContext http, FramilyDbContext db, PollViews views,
        IAuditLog audit, INotifier notifier, TimeProvider clock, ILogger<PollsModule> logger, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var (parsed, failure) = ParseCreate(request, clock);
        if (parsed is null)
        {
            return failure.ToResult();
        }

        var now = clock.GetUtcNow();
        var poll = new Poll
        {
            Id = Guid.NewGuid(),
            SpaceId = id,
            CreatedById = membership.UserId,
            Question = parsed.Question,
            Description = parsed.Description,
            Kind = parsed.Kind,
            OptionType = parsed.OptionType,
            AllowAddOptions = parsed.AllowAddOptions,
            Anonymous = parsed.Anonymous,
            ClosesAt = parsed.ClosesAt,
            CreatedAt = now,
        };
        for (var index = 0; index < parsed.Options.Count; index++)
        {
            poll.Options.Add(new PollOption
            {
                Id = Guid.NewGuid(),
                PollId = poll.Id,
                Position = index,
                Text = parsed.Options[index].Text,
                Date = parsed.Options[index].Date,
                CreatedAt = now,
            });
        }

        db.Polls.Add(poll);
        await db.SaveChangesAsync(ct);

        await AuditAsync(audit, "poll.created", membership.UserId, id, poll.Id,
            new { poll.Question, Kind = poll.Kind.ToString(), OptionType = poll.OptionType.ToString(), poll.Anonymous }, ct);

        await NotifySafelyAsync(async () =>
        {
            var spaceName = await db.Spaces.Where(space => space.Id == id).Select(space => space.Name).FirstAsync(ct);
            var createdBy = await db.Users.Where(user => user.Id == membership.UserId).Select(user => user.DisplayName).FirstAsync(ct);
            var recipients = await db.SpaceMembers
                .AsNoTracking()
                .Where(member => member.SpaceId == id && member.UserId != membership.UserId)
                .Select(member => member.UserId)
                .ToListAsync(ct);
            await notifier.NotifyAsync(
                recipients,
                PollRules.Types.PollCreated,
                new PollNotificationPayload(poll.Id, poll.Question, spaceName, createdBy),
                id,
                ct);
        }, logger);

        return Results.Created($"/api/spaces/{id}/polls/{poll.Id}", await views.PollAsync(poll, membership, ct));
    }

    private static async Task<IResult> ListAsync(
        Guid id, string? status, string? cursor, int? limit, HttpContext http, FramilyDbContext db, PollViews views, TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var filter = (status ?? "open").Trim().ToLowerInvariant();
        if (filter is not ("open" or "closed" or "all"))
        {
            return ValidationFailure.Single("status", "The status must be open, closed or all.");
        }

        var now = clock.GetUtcNow();
        var query = ActivePolls(db, id).AsNoTracking();
        if (filter == "open")
        {
            query = query.Where(poll => poll.ClosedAt == null && (poll.ClosesAt == null || poll.ClosesAt > now));
        }
        else if (filter == "closed")
        {
            query = query.Where(poll => poll.ClosedAt != null || (poll.ClosesAt != null && poll.ClosesAt <= now));
        }

        if (cursor is not null)
        {
            if (!PollCursor.TryDecode(cursor, out var createdAt, out var lastId))
            {
                return KeysetCursor.InvalidCursor();
            }

            query = query.Where(poll => poll.CreatedAt < createdAt || (poll.CreatedAt == createdAt && poll.Id.CompareTo(lastId) < 0));
        }

        var take = KeysetCursor.ClampLimit(limit);
        var rows = await query
            .OrderByDescending(poll => poll.CreatedAt)
            .ThenByDescending(poll => poll.Id)
            .Take(take + 1)
            .Include(poll => poll.Options)
            .AsSplitQuery()
            .ToListAsync(ct);
        var page = rows.Take(take).ToList();
        var next = rows.Count > take ? PollCursor.Encode(page[^1].CreatedAt, page[^1].Id) : null;
        return Results.Ok(new CursorPage<PollView>(await views.PollsAsync(page, membership, ct), next));
    }

    private static async Task<IResult> GetAsync(Guid id, Guid pollId, HttpContext http, FramilyDbContext db, PollViews views, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var poll = await ActivePolls(db, id).AsNoTracking().Include(item => item.Options).FirstOrDefaultAsync(item => item.Id == pollId, ct);
        return poll is null ? SpaceProblems.NotFound() : Results.Ok(await views.PollAsync(poll, membership, ct));
    }

    private static async Task<IResult> UpdateAsync(
        Guid id, Guid pollId, PollUpdateRequest request, HttpContext http, FramilyDbContext db, PollViews views,
        IAuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var poll = await ActivePolls(db, id).Include(item => item.Options).FirstOrDefaultAsync(item => item.Id == pollId, ct);
        if (poll is null)
        {
            return SpaceProblems.NotFound();
        }

        if (!PollAccess.CanManage(poll.CreatedById, membership))
        {
            return SpaceProblems.Forbidden();
        }

        var failure = new ValidationFailure();
        var question = request.Question?.Trim();
        CheckText(failure, "question", question, 1, PollRules.MaxQuestionLength, "The question");
        var description = InputText.Clean(request.Description);
        if (description is not null)
        {
            CheckText(failure, "description", description, 0, PollRules.MaxDescriptionLength, "The description");
        }

        CheckClosesAt(failure, request.ClosesAt, clock.GetUtcNow(), poll.ClosesAt);
        if (failure.Any)
        {
            return failure.ToResult();
        }

        poll.Question = question!;
        poll.Description = description;
        poll.ClosesAt = request.ClosesAt;
        poll.AllowAddOptions = request.AllowAddOptions ?? poll.AllowAddOptions;
        await db.SaveChangesAsync(ct);

        await AuditAsync(audit, "poll.updated", membership.UserId, id, poll.Id, new { poll.Question }, ct);
        return Results.Ok(await views.PollAsync(poll, membership, ct));
    }

    private static async Task<IResult> DeleteAsync(
        Guid id, Guid pollId, HttpContext http, FramilyDbContext db, IAuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var poll = await ActivePolls(db, id).FirstOrDefaultAsync(item => item.Id == pollId, ct);
        if (poll is null)
        {
            return SpaceProblems.NotFound();
        }

        if (!PollAccess.CanManage(poll.CreatedById, membership))
        {
            return SpaceProblems.Forbidden();
        }

        poll.DeletedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await AuditAsync(audit, "poll.deleted", membership.UserId, id, poll.Id, new { poll.Question }, ct);
        return Results.NoContent();
    }

    private static Task LockPollAsync(FramilyDbContext db, Guid pollId, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM polls WHERE \"Id\" = {pollId} FOR UPDATE", ct);

    private static IResult Closed() =>
        SpaceProblems.Problem(StatusCodes.Status409Conflict, "poll_closed", "This poll is closed.");

    private static async Task<IResult> AddOptionAsync(
        Guid id, Guid pollId, PollOptionRequest request, HttpContext http, FramilyDbContext db, PollViews views, TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockPollAsync(db, pollId, ct);
        var poll = await ActivePolls(db, id).Include(item => item.Options).FirstOrDefaultAsync(item => item.Id == pollId, ct);
        if (poll is null)
        {
            return SpaceProblems.NotFound();
        }

        if (!poll.AllowAddOptions && !PollAccess.CanManage(poll.CreatedById, membership))
        {
            return SpaceProblems.Forbidden();
        }

        var failure = new ValidationFailure();
        var parsed = ParseOption(poll.OptionType, request, poll.OptionType == PollOptionType.Text ? "text" : "date", Today(clock), failure);
        if (failure.Any)
        {
            var remapped = new ValidationFailure();
            foreach (var (field, messages) in failure.Errors)
            {
                remapped.Add(field.Contains('.') ? field[(field.LastIndexOf('.') + 1)..] : field, messages[0]);
            }

            return remapped.ToResult();
        }

        if (PollAccess.IsClosed(poll, clock.GetUtcNow()))
        {
            return Closed();
        }

        if (poll.Options.Count >= PollRules.MaxOptions)
        {
            return SpaceProblems.Problem(StatusCodes.Status409Conflict, "too_many_options", $"A poll can have at most {PollRules.MaxOptions} options.");
        }

        if (poll.Options.Any(option => OptionKey(new ParsedOption(option.Text, option.Date)) == OptionKey(parsed!)))
        {
            return ValidationFailure.Single(poll.OptionType == PollOptionType.Text ? "text" : "date", "This option already exists.");
        }

        db.PollOptions.Add(new PollOption
        {
            Id = Guid.NewGuid(),
            PollId = poll.Id,
            Position = poll.Options.Max(option => option.Position) + 1,
            Text = parsed!.Text,
            Date = parsed.Date,
            CreatedAt = clock.GetUtcNow(),
        });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.Created($"/api/spaces/{id}/polls/{poll.Id}", await views.PollAsync(poll, membership, ct));
    }

    private static async Task<IResult> RemoveOptionAsync(
        Guid id, Guid pollId, Guid optionId, HttpContext http, FramilyDbContext db, PollViews views, TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockPollAsync(db, pollId, ct);
        var poll = await ActivePolls(db, id).Include(item => item.Options).FirstOrDefaultAsync(item => item.Id == pollId, ct);
        var option = poll?.Options.FirstOrDefault(item => item.Id == optionId);
        if (poll is null || option is null)
        {
            return SpaceProblems.NotFound();
        }

        if (!PollAccess.CanManage(poll.CreatedById, membership))
        {
            return SpaceProblems.Forbidden();
        }

        if (PollAccess.IsClosed(poll, clock.GetUtcNow()))
        {
            return Closed();
        }

        if (await db.PollVotes.AnyAsync(vote => vote.OptionId == optionId, ct))
        {
            return SpaceProblems.Problem(StatusCodes.Status409Conflict, "option_has_votes", "An option that already has votes cannot be removed.");
        }

        if (poll.Options.Count <= PollRules.MinOptions)
        {
            return SpaceProblems.Problem(StatusCodes.Status409Conflict, "min_options", $"A poll needs at least {PollRules.MinOptions} options.");
        }

        poll.Options.Remove(option);
        db.PollOptions.Remove(option);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.Ok(await views.PollAsync(poll, membership, ct));
    }

    private static async Task<IResult> VoteAsync(
        Guid id, Guid pollId, VoteRequest request, HttpContext http, FramilyDbContext db, PollViews views, TimeProvider clock, CancellationToken ct)
    {
        var raw = request.OptionIds;
        if (raw is null || raw.Count == 0)
        {
            return ValidationFailure.Single("optionIds", "Choose at least one option.");
        }

        if (raw.Count > PollRules.MaxOptions)
        {
            return ValidationFailure.Single("optionIds", $"Choose at most {PollRules.MaxOptions} options.");
        }

        var optionIds = new List<Guid>();
        foreach (var text in raw)
        {
            if (!Guid.TryParse(text, out var optionId))
            {
                return ValidationFailure.Single("optionIds", "One of the options does not exist in this poll.", "invalid_option");
            }

            optionIds.Add(optionId);
        }

        if (optionIds.Distinct().Count() != optionIds.Count)
        {
            return ValidationFailure.Single("optionIds", "Each option may be chosen only once.");
        }

        return await ReplaceVotesAsync(id, pollId, optionIds, http, db, views, clock, ct);
    }

    private static Task<IResult> ClearVoteAsync(
        Guid id, Guid pollId, HttpContext http, FramilyDbContext db, PollViews views, TimeProvider clock, CancellationToken ct) =>
        ReplaceVotesAsync(id, pollId, [], http, db, views, clock, ct);

    private static async Task<IResult> ReplaceVotesAsync(
        Guid id, Guid pollId, List<Guid> optionIds, HttpContext http, FramilyDbContext db, PollViews views, TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockPollAsync(db, pollId, ct);
        var poll = await ActivePolls(db, id).Include(item => item.Options).FirstOrDefaultAsync(item => item.Id == pollId, ct);
        if (poll is null)
        {
            return SpaceProblems.NotFound();
        }

        var now = clock.GetUtcNow();
        if (PollAccess.IsClosed(poll, now))
        {
            return Closed();
        }

        if (optionIds.Count > 0)
        {
            if (poll.Kind == PollKind.Single && optionIds.Count != 1)
            {
                return ValidationFailure.Single("optionIds", "Choose exactly one option.");
            }

            var known = poll.Options.Select(option => option.Id).ToHashSet();
            if (optionIds.Any(optionId => !known.Contains(optionId)))
            {
                return ValidationFailure.Single("optionIds", "One of the options does not exist in this poll.", "invalid_option");
            }
        }

        await db.PollVotes.Where(vote => vote.PollId == pollId && vote.UserId == membership.UserId).ExecuteDeleteAsync(ct);
        db.PollVotes.AddRange(optionIds.Select(optionId => new PollVote
        {
            Id = Guid.NewGuid(),
            PollId = pollId,
            OptionId = optionId,
            UserId = membership.UserId,
            CreatedAt = now,
        }));
        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException)
        {
            return SpaceProblems.Problem(StatusCodes.Status409Conflict, "conflict", "Your vote was changed at the same time. Try again.");
        }

        return Results.Ok(await views.PollAsync(poll, membership, ct));
    }

    private static async Task<IResult> CloseAsync(
        Guid id, Guid pollId, HttpContext http, FramilyDbContext db, PollViews views, IAuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var poll = await ActivePolls(db, id).Include(item => item.Options).FirstOrDefaultAsync(item => item.Id == pollId, ct);
        if (poll is null)
        {
            return SpaceProblems.NotFound();
        }

        if (!PollAccess.CanManage(poll.CreatedById, membership))
        {
            return SpaceProblems.Forbidden();
        }

        if (poll.ClosedAt is null)
        {
            poll.ClosedAt = clock.GetUtcNow();
            await db.SaveChangesAsync(ct);
            await AuditAsync(audit, "poll.closed", membership.UserId, id, poll.Id, new { poll.Question }, ct);
        }

        return Results.Ok(await views.PollAsync(poll, membership, ct));
    }

    private static async Task<IResult> ReopenAsync(
        Guid id, Guid pollId, HttpContext http, FramilyDbContext db, PollViews views, IAuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var poll = await ActivePolls(db, id).Include(item => item.Options).FirstOrDefaultAsync(item => item.Id == pollId, ct);
        if (poll is null)
        {
            return SpaceProblems.NotFound();
        }

        if (!PollAccess.CanManage(poll.CreatedById, membership))
        {
            return SpaceProblems.Forbidden();
        }

        var now = clock.GetUtcNow();
        if (PollAccess.IsClosed(poll, now))
        {
            poll.ClosedAt = null;
            if (poll.ClosesAt is { } closesAt && closesAt <= now)
            {
                poll.ClosesAt = null;
            }

            await db.SaveChangesAsync(ct);
            await AuditAsync(audit, "poll.reopened", membership.UserId, id, poll.Id, new { poll.Question }, ct);
        }

        return Results.Ok(await views.PollAsync(poll, membership, ct));
    }
}
