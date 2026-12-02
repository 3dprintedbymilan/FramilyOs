using Framily.Api.Modules.Calendar.Sync;

namespace Framily.Api.Tests;

public sealed class IcsParserTests
{
    private static readonly DateTimeOffset From = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset To = new(2026, 12, 31, 0, 0, 0, TimeSpan.Zero);

    private static string Wrap(params string[] events) =>
        "BEGIN:VCALENDAR\r\nVERSION:2.0\r\n" + string.Join("", events.Select(item => "BEGIN:VEVENT\r\n" + item + "\r\nEND:VEVENT\r\n")) + "END:VCALENDAR\r\n";

    private static IReadOnlyList<IcsOccurrence> Run(params string[] events) =>
        IcsParser.Expand(IcsParser.Parse(Wrap(events)), From, To);

    [Fact]
    public void A_utc_event_is_read_with_unescaped_text_and_folded_lines()
    {
        var items = Run("UID:a@x\r\nDTSTART:20260310T090000Z\r\nDTEND:20260310T100000Z\r\nSUMMARY:Lunch\\, with\r\n  Sam\r\nLOCATION:Cafe\\nBack");

        var item = Assert.Single(items);
        Assert.Equal("Lunch, with Sam", item.Title);
        Assert.Equal("Cafe\nBack", item.Location);
        Assert.Equal(new DateTimeOffset(2026, 3, 10, 9, 0, 0, TimeSpan.Zero), item.Start);
        Assert.Equal(new DateTimeOffset(2026, 3, 10, 10, 0, 0, TimeSpan.Zero), item.End);
        Assert.False(item.AllDay);
        Assert.Equal("a@x", item.InstanceId);
    }

    [Fact]
    public void A_tzid_event_is_converted_to_utc_including_daylight_saving()
    {
        var items = Run(
            "UID:w@x\r\nDTSTART;TZID=Europe/Brussels:20260115T100000\r\nDTEND;TZID=Europe/Brussels:20260115T110000\r\nSUMMARY:Winter",
            "UID:s@x\r\nDTSTART;TZID=Europe/Brussels:20260715T100000\r\nDURATION:PT30M\r\nSUMMARY:Summer");

        Assert.Equal(new DateTimeOffset(2026, 1, 15, 9, 0, 0, TimeSpan.Zero), items.Single(item => item.Title == "Winter").Start);
        var summer = items.Single(item => item.Title == "Summer");
        Assert.Equal(new DateTimeOffset(2026, 7, 15, 8, 0, 0, TimeSpan.Zero), summer.Start);
        Assert.Equal(summer.Start.AddMinutes(30), summer.End);
    }

    [Fact]
    public void An_all_day_event_keeps_its_dates_and_defaults_to_one_day()
    {
        var items = Run(
            "UID:d@x\r\nDTSTART;VALUE=DATE:20260504\r\nSUMMARY:Holiday",
            "UID:m@x\r\nDTSTART;VALUE=DATE:20260601\r\nDTEND;VALUE=DATE:20260604\r\nSUMMARY:Trip");

        var holiday = items.Single(item => item.Title == "Holiday");
        Assert.True(holiday.AllDay);
        Assert.Equal(new DateOnly(2026, 5, 4), holiday.StartDay);
        Assert.Equal(new DateOnly(2026, 5, 5), holiday.EndDayExclusive);
        Assert.Equal(new DateOnly(2026, 6, 4), items.Single(item => item.Title == "Trip").EndDayExclusive);
    }

    [Fact]
    public void Weekly_rules_expand_by_day_with_interval_count_and_exdate()
    {
        var items = Run(
            "UID:r@x\r\nDTSTART:20260105T080000Z\r\nDTEND:20260105T090000Z\r\nRRULE:FREQ=WEEKLY;INTERVAL=2;BYDAY=MO,WE;COUNT=6\r\nEXDATE:20260107T080000Z\r\nSUMMARY:Gym");

        var starts = items.Select(item => item.Start.UtcDateTime.Date).ToList();
        Assert.Equal(
            [new DateTime(2026, 1, 5), new DateTime(2026, 1, 19), new DateTime(2026, 1, 21), new DateTime(2026, 2, 2), new DateTime(2026, 2, 4)],
            starts);
        Assert.All(items, item => Assert.StartsWith("r@x#", item.InstanceId));
        Assert.Equal(items.Count, items.Select(item => item.InstanceId).Distinct().Count());
    }

    [Fact]
    public void Daily_until_monthly_ordinal_and_yearly_rules_are_expanded_inside_the_window_only()
    {
        var daily = Run("UID:d@x\r\nDTSTART:20251230T120000Z\r\nRRULE:FREQ=DAILY;UNTIL=20260103T120000Z\r\nSUMMARY:Daily");
        Assert.Equal(3, daily.Count);

        var monthly = Run("UID:m@x\r\nDTSTART:20260101T180000Z\r\nRRULE:FREQ=MONTHLY;BYDAY=-1FR;COUNT=3\r\nSUMMARY:Last Friday");
        Assert.Equal([new DateOnly(2026, 1, 30), new DateOnly(2026, 2, 27), new DateOnly(2026, 3, 27)], monthly.Select(item => DateOnly.FromDateTime(item.Start.UtcDateTime)).ToList());

        var yearly = Run("UID:y@x\r\nDTSTART;VALUE=DATE:20200229\r\nRRULE:FREQ=YEARLY;BYMONTH=2;BYMONTHDAY=-1\r\nSUMMARY:Leap");
        var leap = Assert.Single(yearly);
        Assert.Equal(new DateOnly(2026, 2, 28), leap.StartDay);
    }

    [Fact]
    public void Cancelled_events_and_cancelled_or_moved_instances_are_handled()
    {
        var items = Run(
            "UID:c@x\r\nDTSTART:20260301T100000Z\r\nSTATUS:CANCELLED\r\nSUMMARY:Gone",
            "UID:s@x\r\nDTSTART:20260302T100000Z\r\nRRULE:FREQ=DAILY;COUNT=3\r\nSUMMARY:Series",
            "UID:s@x\r\nRECURRENCE-ID:20260303T100000Z\r\nDTSTART:20260303T140000Z\r\nSUMMARY:Moved");

        Assert.DoesNotContain(items, item => item.Title == "Gone");
        Assert.Equal(2, items.Count(item => item.Title == "Series"));
        var moved = Assert.Single(items, item => item.Title == "Moved");
        Assert.Equal(new DateTimeOffset(2026, 3, 3, 14, 0, 0, TimeSpan.Zero), moved.Start);
    }

    [Fact]
    public void Alarms_and_broken_events_are_ignored_and_the_series_size_is_capped()
    {
        var items = Run(
            "UID:a@x\r\nDTSTART:20260301T100000Z\r\nSUMMARY:Alarmed\r\nBEGIN:VALARM\r\nSUMMARY:Ignore me\r\nTRIGGER:-PT5M\r\nEND:VALARM",
            "UID:b@x\r\nSUMMARY:No start",
            "UID:c@x\r\nDTSTART:garbage\r\nSUMMARY:Bad start",
            "UID:big@x\r\nDTSTART:20260101T000000Z\r\nRRULE:FREQ=DAILY\r\nSUMMARY:Endless");

        Assert.Equal("Alarmed", items.Single(item => item.Uid == "a@x").Title);
        Assert.DoesNotContain(items, item => item.Uid is "b@x" or "c@x");
        Assert.True(items.Count(item => item.Uid == "big@x") <= IcsParser.MaxPerSeries);
    }
}
