using System.Globalization;
using System.Text;

namespace Framily.Api.Modules.Calendar.Sync;

public sealed record IcsEvent(
    string Uid,
    string Title,
    string? Location,
    bool AllDay,
    DateTimeOffset Start,
    DateTimeOffset End,
    DateOnly StartDay,
    DateOnly EndDayExclusive,
    TimeZoneInfo Zone,
    string? Rule,
    IReadOnlyList<string> ExcludedKeys,
    string? RecurrenceKey,
    bool Cancelled,
    DateTimeOffset? Modified);

public sealed record IcsOccurrence(
    string Uid,
    string InstanceId,
    string Title,
    string? Location,
    bool AllDay,
    DateTimeOffset Start,
    DateTimeOffset End,
    DateOnly StartDay,
    DateOnly EndDayExclusive,
    DateTimeOffset? Modified);

public static class IcsParser
{
    public const int MaxEvents = 20000;
    public const int MaxPerSeries = 1000;
    private const int MaxIterations = 30000;

    private sealed record Line(string Name, Dictionary<string, string> Parameters, string Value);

    public static IReadOnlyList<string> Unfold(string text)
    {
        var lines = new List<string>();
        var builder = new StringBuilder();
        var started = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length > 0 && (line[0] == ' ' || line[0] == '\t') && started)
            {
                builder.Append(line, 1, line.Length - 1);
                continue;
            }

            if (started)
            {
                lines.Add(builder.ToString());
            }

            builder.Clear().Append(line);
            started = true;
        }

        if (started)
        {
            lines.Add(builder.ToString());
        }

        return lines;
    }

    private static Line? ParseLine(string text)
    {
        var quoted = false;
        var colon = -1;
        for (var index = 0; index < text.Length; index++)
        {
            if (text[index] == '"')
            {
                quoted = !quoted;
            }
            else if (text[index] == ':' && !quoted)
            {
                colon = index;
                break;
            }
        }

        if (colon <= 0)
        {
            return null;
        }

        var head = text[..colon];
        var value = text[(colon + 1)..];
        var parts = SplitOutside(head, ';');
        var parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in parts.Skip(1))
        {
            var equals = part.IndexOf('=');
            if (equals > 0)
            {
                parameters[part[..equals]] = part[(equals + 1)..].Trim('"');
            }
        }

        return new Line(parts[0].ToUpperInvariant(), parameters, value);
    }

    private static List<string> SplitOutside(string text, char separator)
    {
        var parts = new List<string>();
        var quoted = false;
        var start = 0;
        for (var index = 0; index < text.Length; index++)
        {
            if (text[index] == '"')
            {
                quoted = !quoted;
            }
            else if (text[index] == separator && !quoted)
            {
                parts.Add(text[start..index]);
                start = index + 1;
            }
        }

        parts.Add(text[start..]);
        return parts;
    }

    public static string Unescape(string value)
    {
        if (!value.Contains('\\'))
        {
            return value;
        }

        var builder = new StringBuilder(value.Length);
        for (var index = 0; index < value.Length; index++)
        {
            if (value[index] == '\\' && index + 1 < value.Length)
            {
                index++;
                builder.Append(value[index] is 'n' or 'N' ? '\n' : value[index]);
            }
            else
            {
                builder.Append(value[index]);
            }
        }

        return builder.ToString();
    }

    private static TimeZoneInfo ResolveZone(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return TimeZoneInfo.Utc;
        }

        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(id.Trim().Trim('/'));
        }
        catch (Exception exception) when (exception is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return TimeZoneInfo.Utc;
        }
    }

    private sealed record Moment(bool AllDay, DateTime Local, TimeZoneInfo Zone, DateTimeOffset Instant, DateOnly Day);

    private static DateTimeOffset ToInstant(DateTime local, TimeZoneInfo zone)
    {
        if (zone.Equals(TimeZoneInfo.Utc))
        {
            return new DateTimeOffset(DateTime.SpecifyKind(local, DateTimeKind.Utc));
        }

        var unspecified = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(unspecified))
        {
            unspecified = unspecified.AddHours(1);
        }

        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(unspecified, zone), TimeSpan.Zero);
    }

    private static Moment? ParseMoment(Line line)
    {
        var value = line.Value.Trim();
        var isDate = line.Parameters.TryGetValue("VALUE", out var kind) && kind.Equals("DATE", StringComparison.OrdinalIgnoreCase) || value.Length == 8;
        if (isDate)
        {
            if (!DateOnly.TryParseExact(value[..Math.Min(8, value.Length)], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
            {
                return null;
            }

            var midnight = new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            return new Moment(true, day.ToDateTime(TimeOnly.MinValue), TimeZoneInfo.Utc, midnight, day);
        }

        var utc = value.EndsWith('Z');
        var digits = utc ? value[..^1] : value;
        if (!DateTime.TryParseExact(digits, "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
        {
            return null;
        }

        var zone = utc ? TimeZoneInfo.Utc : line.Parameters.TryGetValue("TZID", out var id) ? ResolveZone(id) : TimeZoneInfo.Utc;
        var instant = ToInstant(local, zone);
        return new Moment(false, local, zone, instant, DateOnly.FromDateTime(local));
    }

    private static TimeSpan? ParseDuration(string value)
    {
        var text = value.Trim();
        var negative = text.StartsWith('-');
        text = text.TrimStart('+', '-');
        if (!text.StartsWith('P'))
        {
            return null;
        }

        var total = TimeSpan.Zero;
        var number = 0;
        var any = false;
        var inTime = false;
        foreach (var character in text[1..])
        {
            if (character == 'T')
            {
                inTime = true;
            }
            else if (char.IsAsciiDigit(character))
            {
                number = checked(number * 10 + (character - '0'));
            }
            else
            {
                any = true;
                total += character switch
                {
                    'W' => TimeSpan.FromDays(7 * number),
                    'D' => TimeSpan.FromDays(number),
                    'H' when inTime => TimeSpan.FromHours(number),
                    'M' when inTime => TimeSpan.FromMinutes(number),
                    'S' when inTime => TimeSpan.FromSeconds(number),
                    _ => TimeSpan.Zero,
                };
                number = 0;
            }
        }

        return any ? (negative ? -total : total) : null;
    }

    private static string Key(Moment moment) =>
        moment.AllDay ? moment.Day.ToString("yyyyMMdd", CultureInfo.InvariantCulture) : moment.Instant.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);

    public static IReadOnlyList<IcsEvent> Parse(string text)
    {
        var result = new List<IcsEvent>();
        List<Line>? current = null;
        var alarmDepth = 0;
        foreach (var raw in Unfold(text))
        {
            var line = ParseLine(raw);
            if (line is null)
            {
                continue;
            }

            if (line.Name == "BEGIN")
            {
                if (line.Value.Equals("VEVENT", StringComparison.OrdinalIgnoreCase))
                {
                    current = [];
                    alarmDepth = 0;
                }
                else if (current is not null)
                {
                    alarmDepth++;
                }

                continue;
            }

            if (line.Name == "END")
            {
                if (current is null)
                {
                    continue;
                }

                if (line.Value.Equals("VEVENT", StringComparison.OrdinalIgnoreCase) && alarmDepth == 0)
                {
                    if (Build(current) is { } built)
                    {
                        result.Add(built);
                    }

                    current = null;
                    if (result.Count >= MaxEvents)
                    {
                        break;
                    }
                }
                else if (alarmDepth > 0)
                {
                    alarmDepth--;
                }

                continue;
            }

            if (current is not null && alarmDepth == 0)
            {
                current.Add(line);
            }
        }

        return result;
    }

    private static IcsEvent? Build(List<Line> lines)
    {
        var uid = lines.FirstOrDefault(line => line.Name == "UID")?.Value.Trim();
        var startLine = lines.FirstOrDefault(line => line.Name == "DTSTART");
        if (string.IsNullOrEmpty(uid) || startLine is null || ParseMoment(startLine) is not { } start)
        {
            return null;
        }

        Moment? end = lines.FirstOrDefault(line => line.Name == "DTEND") is { } endLine ? ParseMoment(endLine) : null;
        if (end is null && lines.FirstOrDefault(line => line.Name == "DURATION") is { } durationLine && ParseDuration(durationLine.Value) is { } duration)
        {
            var instant = start.Instant + duration;
            end = new Moment(start.AllDay, start.Local + duration, start.Zone, instant, DateOnly.FromDateTime(start.Local + duration));
        }

        DateTimeOffset finish;
        DateOnly endDay;
        if (start.AllDay)
        {
            endDay = end is { AllDay: true } ? end.Day : start.Day.AddDays(1);
            if (endDay <= start.Day)
            {
                endDay = start.Day.AddDays(1);
            }

            finish = new DateTimeOffset(endDay.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        }
        else
        {
            finish = end is { AllDay: false } && end.Instant >= start.Instant ? end.Instant : start.Instant;
            endDay = DateOnly.FromDateTime(finish.UtcDateTime);
        }

        var excluded = new List<string>();
        foreach (var line in lines.Where(item => item.Name == "EXDATE"))
        {
            foreach (var part in line.Value.Split(','))
            {
                if (ParseMoment(new Line("EXDATE", line.Parameters, part)) is { } moment)
                {
                    excluded.Add(Key(moment));
                }
            }
        }

        var recurrence = lines.FirstOrDefault(line => line.Name == "RECURRENCE-ID") is { } recurrenceLine && ParseMoment(recurrenceLine) is { } recurrenceMoment
            ? Key(recurrenceMoment)
            : null;
        var cancelled = lines.FirstOrDefault(line => line.Name == "STATUS")?.Value.Trim().Equals("CANCELLED", StringComparison.OrdinalIgnoreCase) == true;
        var modifiedLine = lines.FirstOrDefault(line => line.Name == "LAST-MODIFIED");
        var title = Unescape(lines.FirstOrDefault(line => line.Name == "SUMMARY")?.Value ?? "").Trim();
        var location = Unescape(lines.FirstOrDefault(line => line.Name == "LOCATION")?.Value ?? "").Trim();
        return new IcsEvent(
            uid,
            title,
            location.Length == 0 ? null : location,
            start.AllDay,
            start.Instant,
            finish,
            start.Day,
            endDay,
            start.Zone,
            lines.FirstOrDefault(line => line.Name == "RRULE")?.Value.Trim(),
            excluded,
            recurrence,
            cancelled,
            modifiedLine is null ? null : ParseMoment(modifiedLine)?.Instant);
    }

    private sealed record Rule(string Frequency, int Interval, int? Count, DateTimeOffset? Until, List<(int Ordinal, DayOfWeek Day)> Weekdays, List<int> MonthDays, List<int> Months);

    private static readonly Dictionary<string, DayOfWeek> Days = new()
    {
        ["MO"] = DayOfWeek.Monday, ["TU"] = DayOfWeek.Tuesday, ["WE"] = DayOfWeek.Wednesday, ["TH"] = DayOfWeek.Thursday,
        ["FR"] = DayOfWeek.Friday, ["SA"] = DayOfWeek.Saturday, ["SU"] = DayOfWeek.Sunday,
    };

    private static Rule? ParseRule(string text)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in text.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = part.IndexOf('=');
            if (equals > 0)
            {
                values[part[..equals]] = part[(equals + 1)..];
            }
        }

        if (!values.TryGetValue("FREQ", out var frequency))
        {
            return null;
        }

        frequency = frequency.ToUpperInvariant();
        if (frequency is not ("DAILY" or "WEEKLY" or "MONTHLY" or "YEARLY"))
        {
            return null;
        }

        var interval = values.TryGetValue("INTERVAL", out var intervalText) && int.TryParse(intervalText, out var parsedInterval) && parsedInterval > 0 ? parsedInterval : 1;
        int? count = values.TryGetValue("COUNT", out var countText) && int.TryParse(countText, out var parsedCount) && parsedCount > 0 ? parsedCount : null;
        DateTimeOffset? until = null;
        if (values.TryGetValue("UNTIL", out var untilText) && ParseMoment(new Line("UNTIL", new Dictionary<string, string>(), untilText)) is { } untilMoment)
        {
            until = untilMoment.Instant;
        }

        var weekdays = new List<(int, DayOfWeek)>();
        foreach (var token in (values.GetValueOrDefault("BYDAY") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var code = token.Length >= 2 ? token[^2..].ToUpperInvariant() : "";
            var ordinalText = token[..^Math.Min(2, token.Length)];
            if (Days.TryGetValue(code, out var day) && (ordinalText.Length == 0 || int.TryParse(ordinalText, out _)))
            {
                weekdays.Add((ordinalText.Length == 0 ? 0 : int.Parse(ordinalText, CultureInfo.InvariantCulture), day));
            }
        }

        var monthDays = (values.GetValueOrDefault("BYMONTHDAY") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(item => int.TryParse(item, out var number) ? number : 0).Where(number => number != 0).ToList();
        var months = (values.GetValueOrDefault("BYMONTH") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(item => int.TryParse(item, out var number) ? number : 0).Where(number => number is >= 1 and <= 12).ToList();
        return new Rule(frequency, interval, count, until, weekdays, monthDays, months);
    }

    private static IEnumerable<DateOnly> MonthDates(int year, int month, Rule rule, DateOnly seed)
    {
        var length = DateTime.DaysInMonth(year, month);
        var found = new SortedSet<DateOnly>();
        if (rule.MonthDays.Count > 0)
        {
            foreach (var number in rule.MonthDays)
            {
                var day = number > 0 ? number : length + number + 1;
                if (day >= 1 && day <= length)
                {
                    found.Add(new DateOnly(year, month, day));
                }
            }
        }
        else if (rule.Weekdays.Count > 0)
        {
            foreach (var (ordinal, weekday) in rule.Weekdays)
            {
                var matches = Enumerable.Range(1, length).Select(day => new DateOnly(year, month, day)).Where(date => date.DayOfWeek == weekday).ToList();
                if (ordinal == 0)
                {
                    foreach (var date in matches)
                    {
                        found.Add(date);
                    }
                }
                else
                {
                    var index = ordinal > 0 ? ordinal - 1 : matches.Count + ordinal;
                    if (index >= 0 && index < matches.Count)
                    {
                        found.Add(matches[index]);
                    }
                }
            }
        }
        else if (seed.Day <= length)
        {
            found.Add(new DateOnly(year, month, seed.Day));
        }

        return found;
    }

    private static IEnumerable<DateOnly> Candidates(Rule rule, DateOnly seed, DateOnly limit)
    {
        var iterations = 0;
        switch (rule.Frequency)
        {
            case "DAILY":
                for (var day = seed; day <= limit && iterations++ < MaxIterations; day = day.AddDays(rule.Interval))
                {
                    if (rule.Weekdays.Count == 0 || rule.Weekdays.Any(item => item.Day == day.DayOfWeek))
                    {
                        yield return day;
                    }
                }

                break;
            case "WEEKLY":
                var weekStart = seed.AddDays(-(((int)seed.DayOfWeek + 6) % 7));
                var weekdays = rule.Weekdays.Count > 0 ? rule.Weekdays.Select(item => item.Day).Distinct().ToList() : [seed.DayOfWeek];
                for (var week = weekStart; week <= limit && iterations++ < MaxIterations; week = week.AddDays(7 * rule.Interval))
                {
                    foreach (var day in weekdays.Select(item => week.AddDays(((int)item + 6) % 7)).OrderBy(item => item))
                    {
                        if (day >= seed)
                        {
                            yield return day;
                        }
                    }
                }

                break;
            case "MONTHLY":
                for (var index = 0; iterations++ < MaxIterations; index += rule.Interval)
                {
                    var first = new DateOnly(seed.Year, seed.Month, 1).AddMonths(index);
                    if (first > limit)
                    {
                        yield break;
                    }

                    foreach (var day in MonthDates(first.Year, first.Month, rule, seed))
                    {
                        if (day >= seed)
                        {
                            yield return day;
                        }
                    }
                }

                break;
            default:
                for (var year = seed.Year; year <= limit.Year && iterations++ < MaxIterations; year += rule.Interval)
                {
                    var months = rule.Months.Count > 0 ? rule.Months.Order().ToList() : [seed.Month];
                    foreach (var month in months)
                    {
                        foreach (var day in MonthDates(year, month, rule, seed))
                        {
                            if (day >= seed)
                            {
                                yield return day;
                            }
                        }
                    }
                }

                break;
        }
    }

    public static IReadOnlyList<IcsOccurrence> Expand(IEnumerable<IcsEvent> events, DateTimeOffset from, DateTimeOffset to)
    {
        var all = events.ToList();
        var overridden = all.Where(item => item.RecurrenceKey is not null).Select(item => (item.Uid, item.RecurrenceKey)).ToHashSet();
        var result = new List<IcsOccurrence>();
        foreach (var item in all)
        {
            if (item.Cancelled)
            {
                continue;
            }

            if (item.RecurrenceKey is not null)
            {
                AddIfVisible(result, item, item.Start, item.End, item.StartDay, item.EndDayExclusive, $"{item.Uid}#{item.RecurrenceKey}", from, to);
                continue;
            }

            var rule = item.Rule is null ? null : ParseRule(item.Rule);
            if (rule is null)
            {
                AddIfVisible(result, item, item.Start, item.End, item.StartDay, item.EndDayExclusive, item.Uid, from, to);
                continue;
            }

            ExpandSeries(result, item, rule, overridden, from, to);
        }

        return result;
    }

    private static void ExpandSeries(List<IcsOccurrence> result, IcsEvent item, Rule rule, HashSet<(string, string?)> overridden, DateTimeOffset from, DateTimeOffset to)
    {
        var seed = item.AllDay ? item.StartDay : DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(item.Start, item.Zone).DateTime);
        var timeOfDay = item.AllDay ? TimeOnly.MinValue : TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(item.Start, item.Zone).DateTime);
        var span = item.End - item.Start;
        var days = item.EndDayExclusive.DayNumber - item.StartDay.DayNumber;
        var limit = DateOnly.FromDateTime(to.UtcDateTime).AddDays(2);
        var produced = 0;
        var added = 0;
        foreach (var day in Candidates(rule, seed, limit))
        {
            DateTimeOffset start;
            if (item.AllDay)
            {
                start = new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            }
            else
            {
                start = ToInstant(day.ToDateTime(timeOfDay), item.Zone);
            }

            if (rule.Until is { } until && start > until)
            {
                break;
            }

            produced++;
            if (rule.Count is { } count && produced > count)
            {
                break;
            }

            if (start >= to)
            {
                break;
            }

            var key = item.AllDay ? day.ToString("yyyyMMdd", CultureInfo.InvariantCulture) : start.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
            if (item.ExcludedKeys.Contains(key) || overridden.Contains((item.Uid, key)))
            {
                continue;
            }

            if (added >= MaxPerSeries)
            {
                break;
            }

            var finish = item.AllDay ? start.AddDays(days) : start + span;
            if (AddIfVisible(result, item, start, finish, day, day.AddDays(days), $"{item.Uid}#{key}", from, to))
            {
                added++;
            }
        }
    }

    private static bool AddIfVisible(
        List<IcsOccurrence> result, IcsEvent item, DateTimeOffset start, DateTimeOffset end, DateOnly startDay, DateOnly endDay,
        string instanceId, DateTimeOffset from, DateTimeOffset to)
    {
        var overlaps = start < to && (end > from || (end == start && start >= from));
        if (!overlaps)
        {
            return false;
        }

        result.Add(new IcsOccurrence(item.Uid, instanceId, item.Title, item.Location, item.AllDay, start, end, startDay, endDay, item.Modified));
        return true;
    }
}
