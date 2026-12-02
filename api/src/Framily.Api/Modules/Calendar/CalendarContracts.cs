using Framily.Api.Modules.Spaces;

namespace Framily.Api.Modules.Calendar;

public sealed record ImportantDateRequest(
    string? Title,
    string? Date,
    string? Kind,
    bool? RepeatsYearly,
    int? RemindDaysBefore,
    string? Notes);

public sealed record ImportantDateView(
    Guid Id,
    Guid SpaceId,
    string Title,
    DateOnly Date,
    string Kind,
    bool RepeatsYearly,
    int RemindDaysBefore,
    string? Notes,
    MemberAuthor CreatedBy,
    DateTimeOffset CreatedAt,
    bool CanManage,
    DateOnly? NextOccurrence);

public sealed record ImportantDateList(IReadOnlyList<ImportantDateView> Items);

public sealed record CalendarResponse(IReadOnlyList<CalendarItem> Items);

public sealed record CalendarFeedView(string? Url, bool Enabled);

public sealed class ImportantDateViews(MemberAuthors authors, TimeProvider clock)
{
    public async Task<List<ImportantDateView>> ViewsAsync(
        Guid spaceId, IReadOnlyList<ImportantDate> dates, SpaceMembership membership, CancellationToken cancellationToken)
    {
        if (dates.Count == 0)
        {
            return [];
        }

        var author = await authors.ResolveAsync(spaceId, dates.Select(item => item.CreatedById), cancellationToken);
        var today = CalendarDates.Today(clock);
        return dates
            .Select(item => new
            {
                Item = item,
                Next = CalendarDates.NextOccurrence(item.Date, item.RepeatsYearly, today),
            })
            .OrderBy(row => row.Next is null ? 1 : 0)
            .ThenBy(row => row.Next)
            .ThenByDescending(row => row.Next is null ? row.Item.Date : default)
            .ThenBy(row => row.Item.Title, StringComparer.Ordinal)
            .ThenBy(row => row.Item.Id)
            .Select(row => new ImportantDateView(
                row.Item.Id,
                row.Item.SpaceId,
                row.Item.Title,
                row.Item.Date,
                row.Item.Kind.ToString(),
                row.Item.RepeatsYearly,
                row.Item.RemindDaysBefore,
                row.Item.Notes,
                author(row.Item.CreatedById),
                row.Item.CreatedAt,
                CalendarAccess.CanManage(row.Item.CreatedById, membership),
                row.Next))
            .ToList();
    }
}

public static class CalendarAccess
{
    public static bool CanManage(Guid? createdById, SpaceMembership membership) =>
        (createdById is not null && createdById == membership.UserId) || membership.Role >= SpaceRole.Admin;
}
