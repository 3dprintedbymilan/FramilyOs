using Framily.Api.Modules.Spaces;
using Framily.Api.Shared.Persistence;
using Framily.Api.Shared.Web;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Modules.Polls;

public sealed record PollOptionRequest(string? Text, string? Date);

public sealed record PollRequest(
    string? Question,
    string? Description,
    string? Kind,
    string? OptionType,
    List<PollOptionRequest?>? Options,
    bool? AllowAddOptions,
    bool? Anonymous,
    DateTimeOffset? ClosesAt);

public sealed record PollUpdateRequest(string? Question, string? Description, DateTimeOffset? ClosesAt, bool? AllowAddOptions);

public sealed record VoteRequest(List<string?>? OptionIds);

public sealed record PollOptionView(Guid Id, string? Text, DateOnly? Date, int VoteCount, bool VotedByMe, IReadOnlyList<MemberAuthor> Voters);

public sealed record PollView(
    Guid Id,
    Guid SpaceId,
    string Question,
    string? Description,
    string Kind,
    string OptionType,
    IReadOnlyList<PollOptionView> Options,
    bool AllowAddOptions,
    bool Anonymous,
    DateTimeOffset? ClosesAt,
    DateTimeOffset? ClosedAt,
    bool IsClosed,
    int TotalVoters,
    IReadOnlyList<Guid> MyOptionIds,
    MemberAuthor CreatedBy,
    DateTimeOffset CreatedAt,
    bool CanManage);

public sealed record PollNotificationPayload(Guid PollId, string Question, string SpaceName, string CreatedBy);

public static class PollCursor
{
    public static string Encode(DateTimeOffset createdAt, Guid id) => KeysetCursor.Encode($"{createdAt.UtcTicks}.{id:N}");

    public static bool TryDecode(string? cursor, out DateTimeOffset createdAt, out Guid id)
    {
        createdAt = default;
        id = default;
        var parts = KeysetCursor.Split(cursor, 2);
        return parts is not null && KeysetCursor.TryTicks(parts[0], out createdAt) && Guid.TryParseExact(parts[1], "N", out id);
    }
}

public static class PollAccess
{
    public static bool CanManage(Guid? createdById, SpaceMembership membership) =>
        (createdById is not null && createdById == membership.UserId) || membership.Role >= SpaceRole.Admin;

    public static bool IsClosed(Poll poll, DateTimeOffset now) =>
        poll.ClosedAt is not null || (poll.ClosesAt is { } closesAt && closesAt <= now);
}

public sealed class PollViews(FramilyDbContext db, MemberAuthors authors, TimeProvider clock)
{
    public async Task<List<PollView>> PollsAsync(IReadOnlyList<Poll> polls, SpaceMembership membership, CancellationToken cancellationToken)
    {
        if (polls.Count == 0)
        {
            return [];
        }

        var now = clock.GetUtcNow();
        var pollIds = polls.Select(poll => poll.Id).ToList();
        var openIds = polls.Where(poll => !poll.Anonymous).Select(poll => poll.Id).ToList();
        var me = membership.UserId;

        var counts = await db.PollVotes
            .AsNoTracking()
            .Where(vote => pollIds.Contains(vote.PollId))
            .GroupBy(vote => vote.OptionId)
            .Select(group => new { OptionId = group.Key, Count = group.Count() })
            .ToDictionaryAsync(row => row.OptionId, row => row.Count, cancellationToken);
        var totals = await db.PollVotes
            .AsNoTracking()
            .Where(vote => pollIds.Contains(vote.PollId))
            .GroupBy(vote => vote.PollId)
            .Select(group => new { PollId = group.Key, Count = group.Select(vote => vote.UserId).Distinct().Count() })
            .ToDictionaryAsync(row => row.PollId, row => row.Count, cancellationToken);
        var mine = await db.PollVotes
            .AsNoTracking()
            .Where(vote => vote.UserId == me && pollIds.Contains(vote.PollId))
            .Select(vote => new { vote.PollId, vote.OptionId })
            .ToListAsync(cancellationToken);
        var mineOptions = mine.Select(vote => vote.OptionId).ToHashSet();

        var votersByOption = new Dictionary<Guid, List<Guid>>();
        if (openIds.Count > 0)
        {
            var limit = PollRules.MaxListedVoters;
            var rows = await db.PollVotes
                .AsNoTracking()
                .Where(vote => openIds.Contains(vote.PollId)
                    && db.PollVotes.Count(other => other.OptionId == vote.OptionId
                        && (other.CreatedAt < vote.CreatedAt || (other.CreatedAt == vote.CreatedAt && other.Id.CompareTo(vote.Id) < 0))) < limit)
                .OrderBy(vote => vote.CreatedAt)
                .ThenBy(vote => vote.Id)
                .Select(vote => new { vote.OptionId, vote.UserId })
                .ToListAsync(cancellationToken);
            foreach (var row in rows)
            {
                if (!votersByOption.TryGetValue(row.OptionId, out var list))
                {
                    list = votersByOption[row.OptionId] = [];
                }

                list.Add(row.UserId);
            }
        }

        var author = await authors.ResolveAsync(
            membership.SpaceId,
            polls.Select(poll => poll.CreatedById).Concat(votersByOption.Values.SelectMany(list => list).Select(id => (Guid?)id)),
            cancellationToken);

        return polls.Select(poll => new PollView(
            poll.Id,
            poll.SpaceId,
            poll.Question,
            poll.Description,
            poll.Kind.ToString(),
            poll.OptionType.ToString(),
            poll.Options
                .OrderBy(option => option.Position)
                .Select(option => new PollOptionView(
                    option.Id,
                    option.Text,
                    option.Date,
                    counts.GetValueOrDefault(option.Id),
                    mineOptions.Contains(option.Id),
                    poll.Anonymous || !votersByOption.TryGetValue(option.Id, out var voters)
                        ? []
                        : voters.Select(voter => author(voter)).ToList()))
                .ToList(),
            poll.AllowAddOptions,
            poll.Anonymous,
            poll.ClosesAt,
            poll.ClosedAt,
            PollAccess.IsClosed(poll, now),
            totals.GetValueOrDefault(poll.Id),
            poll.Options.OrderBy(option => option.Position).Where(option => mineOptions.Contains(option.Id)).Select(option => option.Id).ToList(),
            author(poll.CreatedById),
            poll.CreatedAt,
            PollAccess.CanManage(poll.CreatedById, membership))).ToList();
    }

    public async Task<PollView> PollAsync(Poll poll, SpaceMembership membership, CancellationToken cancellationToken) =>
        (await PollsAsync([poll], membership, cancellationToken))[0];
}
