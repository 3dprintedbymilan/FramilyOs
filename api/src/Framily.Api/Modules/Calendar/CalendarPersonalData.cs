using Framily.Api.Modules.Accounts;
using Framily.Api.Shared.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Modules.Calendar;

public sealed class CalendarPersonalData(FramilyDbContext db) : IPersonalDataSource
{
    public string Name => "Calendar";

    public async Task<object?> ExportAsync(Guid userId, CancellationToken cancellationToken)
    {
        var dates = await db.ImportantDates
            .AsNoTracking()
            .Where(item => item.CreatedById == userId && item.DeletedAt == null)
            .OrderBy(item => item.CreatedAt)
            .Select(item => new
            {
                item.Id,
                item.SpaceId,
                item.Title,
                item.Date,
                Kind = item.Kind.ToString(),
                item.RepeatsYearly,
                item.RemindDaysBefore,
                item.Notes,
                item.CreatedAt,
            })
            .ToListAsync(cancellationToken);
        var feed = await db.CalendarFeeds
            .AsNoTracking()
            .Where(row => row.UserId == userId)
            .Select(row => new { row.CreatedAt, row.RotatedAt })
            .FirstOrDefaultAsync(cancellationToken);
        return new { ImportantDates = dates, Feed = feed };
    }

    public async Task DeleteAsync(Guid userId, CancellationToken cancellationToken)
    {
        await db.CalendarFeeds.Where(row => row.UserId == userId).ExecuteDeleteAsync(cancellationToken);
        await db.CalendarReminderLogs.Where(row => row.RecipientId == userId).ExecuteDeleteAsync(cancellationToken);
        await db.ImportantDates.Where(item => item.CreatedById == userId)
            .ExecuteUpdateAsync(set => set.SetProperty(item => item.CreatedById, (Guid?)null), cancellationToken);
    }
}
