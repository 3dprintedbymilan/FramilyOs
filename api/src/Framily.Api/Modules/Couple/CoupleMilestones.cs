using Framily.Api.Modules.Calendar;

namespace Framily.Api.Modules.Couple;

public sealed record MilestoneView(string Key, string Label, DateOnly Date, int? DaysFromStart, bool Reached, int? DaysUntil);

public sealed record NextAnniversaryView(DateOnly Date, int Years, int DaysUntil);

public static class CoupleMilestones
{
    public const string DayKeyPrefix = "days-";
    public const string YearKeyPrefix = "years-";
    public const int MaxYears = 100;
    public const int UpcomingShown = 3;

    public static string DayLabel(int days) => $"{days} days";

    public static string YearLabel(int years) => years == 1 ? "1 year" : $"{years} years";

    public static IReadOnlyList<MilestoneView> All(DateOnly start, DateOnly today)
    {
        var byDate = new Dictionary<DateOnly, MilestoneView>();
        foreach (var days in CoupleRules.MilestoneDayMarks)
        {
            var date = start.AddDays(days);
            byDate[date] = Build(start, today, DayKeyPrefix + days, DayLabel(days), date);
        }

        for (var years = 1; years <= MaxYears; years++)
        {
            var date = CalendarDates.Occurrence(start, start.Year + years);
            byDate[date] = Build(start, today, YearKeyPrefix + years, YearLabel(years), date);
        }

        return byDate.Values.OrderBy(milestone => milestone.Date).ToList();
    }

    public static IReadOnlyList<MilestoneView> Shown(DateOnly start, DateOnly today)
    {
        var all = All(start, today);
        return all.Where(milestone => milestone.Reached)
            .Concat(all.Where(milestone => !milestone.Reached).Take(UpcomingShown))
            .ToList();
    }

    public static NextAnniversaryView? NextAnniversary(DateOnly start, DateOnly today)
    {
        for (var years = 1; years <= MaxYears; years++)
        {
            var date = CalendarDates.Occurrence(start, start.Year + years);
            if (date >= today)
            {
                return new NextAnniversaryView(date, years, date.DayNumber - today.DayNumber);
            }
        }

        return null;
    }

    public static int? DaysTogether(DateOnly? start, DateOnly today) =>
        start is { } value ? Math.Max(0, today.DayNumber - value.DayNumber) : null;

    private static MilestoneView Build(DateOnly start, DateOnly today, string key, string label, DateOnly date) =>
        new(key, label, date, date.DayNumber - start.DayNumber, date <= today, date >= today ? date.DayNumber - today.DayNumber : null);
}
