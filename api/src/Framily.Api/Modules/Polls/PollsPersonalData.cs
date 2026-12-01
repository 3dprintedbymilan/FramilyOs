using Framily.Api.Modules.Accounts;
using Framily.Api.Shared.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Modules.Polls;

public sealed class PollsPersonalData(FramilyDbContext db) : IPersonalDataSource
{
    public string Name => "Polls";

    public async Task<object?> ExportAsync(Guid userId, CancellationToken cancellationToken)
    {
        var polls = await db.Polls
            .AsNoTracking()
            .Where(poll => poll.DeletedAt == null && poll.CreatedById == userId)
            .OrderBy(poll => poll.CreatedAt)
            .Select(poll => new
            {
                poll.Id,
                poll.SpaceId,
                poll.Question,
                poll.Description,
                Kind = poll.Kind.ToString(),
                OptionType = poll.OptionType.ToString(),
                poll.AllowAddOptions,
                poll.Anonymous,
                poll.ClosesAt,
                poll.ClosedAt,
                poll.CreatedAt,
            })
            .ToListAsync(cancellationToken);
        var votes = await (
                from vote in db.PollVotes.AsNoTracking()
                join option in db.PollOptions.AsNoTracking() on vote.OptionId equals option.Id
                join poll in db.Polls.AsNoTracking() on vote.PollId equals poll.Id
                where vote.UserId == userId && poll.DeletedAt == null
                orderby vote.CreatedAt, vote.Id
                select new { PollId = poll.Id, poll.SpaceId, poll.Question, OptionId = option.Id, OptionText = option.Text, OptionDate = option.Date, VotedAt = vote.CreatedAt })
            .ToListAsync(cancellationToken);
        return new { Polls = polls, Votes = votes };
    }

    public async Task DeleteAsync(Guid userId, CancellationToken cancellationToken)
    {
        await db.PollVotes.Where(vote => vote.UserId == userId).ExecuteDeleteAsync(cancellationToken);
        await db.Polls.Where(poll => poll.CreatedById == userId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(poll => poll.CreatedById, (Guid?)null), cancellationToken);
    }
}
