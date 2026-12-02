using System.Text;
using Framily.Api.Modules.Calendar;

namespace Framily.Api.Tests;

public sealed class CalendarUnitTests
{
    [Fact]
    public void A_leap_day_occurs_on_28_February_in_non_leap_years_and_on_29_February_in_leap_years()
    {
        var original = new DateOnly(2000, 2, 29);
        Assert.Equal(new DateOnly(2027, 2, 28), CalendarDates.Occurrence(original, 2027));
        Assert.Equal(new DateOnly(2028, 2, 29), CalendarDates.Occurrence(original, 2028));
        Assert.Equal(new DateOnly(2100, 2, 28), CalendarDates.Occurrence(original, 2100));
        Assert.Equal(new DateOnly(2027, 3, 1), CalendarDates.Occurrence(new DateOnly(1990, 3, 1), 2027));
    }

    [Fact]
    public void Occurrences_never_start_before_the_original_year_and_one_off_dates_occur_once()
    {
        var yearly = new DateOnly(2030, 6, 1);
        Assert.Empty(CalendarDates.OccurrencesBetween(yearly, true, new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31)));
        Assert.Equal([new DateOnly(2031, 6, 1)], CalendarDates.OccurrencesBetween(yearly, true, new DateOnly(2031, 5, 1), new DateOnly(2031, 7, 1)));

        var once = new DateOnly(2026, 6, 1);
        Assert.Equal([once], CalendarDates.OccurrencesBetween(once, false, new DateOnly(2026, 5, 1), new DateOnly(2026, 7, 1)));
        Assert.Empty(CalendarDates.OccurrencesBetween(once, false, new DateOnly(2027, 5, 1), new DateOnly(2027, 7, 1)));
    }

    [Fact]
    public void A_range_across_new_year_finds_the_occurrence_in_either_year()
    {
        var birthday = new DateOnly(1990, 1, 2);
        Assert.Equal([new DateOnly(2027, 1, 2)], CalendarDates.OccurrencesBetween(birthday, true, new DateOnly(2026, 12, 20), new DateOnly(2027, 1, 20)));
        var late = new DateOnly(1990, 12, 30);
        Assert.Equal([new DateOnly(2026, 12, 30)], CalendarDates.OccurrencesBetween(late, true, new DateOnly(2026, 12, 20), new DateOnly(2027, 1, 20)));
    }

    [Fact]
    public void The_next_occurrence_is_today_or_later_and_a_past_one_off_has_none()
    {
        var today = new DateOnly(2026, 12, 1);
        Assert.Equal(today, CalendarDates.NextOccurrence(new DateOnly(1990, 12, 1), true, today));
        Assert.Equal(new DateOnly(2027, 11, 30), CalendarDates.NextOccurrence(new DateOnly(1990, 11, 30), true, today));
        Assert.Equal(new DateOnly(2028, 2, 29), CalendarDates.NextOccurrence(new DateOnly(2000, 2, 29), true, new DateOnly(2027, 3, 1)));
        Assert.Equal(new DateOnly(2040, 1, 1), CalendarDates.NextOccurrence(new DateOnly(2040, 1, 1), true, today));
        Assert.Null(CalendarDates.NextOccurrence(new DateOnly(2020, 1, 1), false, today));
        Assert.Equal(new DateOnly(2027, 1, 1), CalendarDates.NextOccurrence(new DateOnly(2027, 1, 1), false, today));
    }

    [Fact]
    public void Text_values_are_escaped_as_RFC_5545_requires()
    {
        Assert.Equal("a\\, b\\; c\\\\ d", IcsWriter.Escape("a, b; c\\ d"));
        Assert.Equal("one\\ntwo\\nthree\\nfour", IcsWriter.Escape("one\r\ntwo\nthree\rfour"));
        Assert.Equal("a b", IcsWriter.Escape("a\tb"));
        Assert.Equal("ab", IcsWriter.Escape("a\u0000\u0007b"));
        Assert.Equal("", IcsWriter.Escape(null));
    }

    [Fact]
    public void Long_lines_fold_at_75_octets_without_splitting_a_multibyte_character()
    {
        var line = "SUMMARY:" + string.Concat(Enumerable.Repeat("café \U0001F389 ", 30));
        var folded = IcsWriter.Fold(line);
        var parts = folded.Split("\r\n");
        Assert.True(parts.Length > 1);
        Assert.All(parts, part => Assert.True(Encoding.UTF8.GetByteCount(part) <= 75, part));
        Assert.All(parts.Skip(1), part => Assert.StartsWith(" ", part));
        Assert.Equal(line, folded.Replace("\r\n ", ""));
        Assert.DoesNotContain('�', folded);
    }

    [Fact]
    public void A_short_line_is_not_folded_and_a_line_of_exactly_75_octets_stays_whole()
    {
        Assert.Equal("SUMMARY:short", IcsWriter.Fold("SUMMARY:short"));
        var exact = "S:" + new string('a', 73);
        Assert.Equal(exact, IcsWriter.Fold(exact));
        Assert.Equal(exact + "\r\n b", IcsWriter.Fold(exact + "b"));
    }
}
