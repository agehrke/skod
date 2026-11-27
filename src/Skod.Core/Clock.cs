using System.Globalization;
using System.Text.RegularExpressions;

namespace Skod;

/// <summary>All dates/times are interpreted in the gym's timezone.</summary>
public static class Clock
{
    public static readonly TimeZoneInfo Tz = TimeZoneInfo.FindSystemTimeZoneById("Europe/Copenhagen");

    public static DateTimeOffset Now => TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, Tz);
    public static DateOnly Today => DateOnly.FromDateTime(Now.DateTime);

    public static DateTimeOffset Local(DateTimeOffset t) => TimeZoneInfo.ConvertTime(t, Tz);
    public static DateOnly LocalDate(DateTimeOffset t) => DateOnly.FromDateTime(Local(t).DateTime);
    public static TimeOnly LocalTime(DateTimeOffset t) => TimeOnly.FromDateTime(Local(t).DateTime);

    public static DateTimeOffset StartOfDay(DateOnly d)
    {
        var dt = d.ToDateTime(TimeOnly.MinValue);
        return new DateTimeOffset(dt, Tz.GetUtcOffset(dt));
    }

    public static string Day(DateOnly d) => d.ToString("ddd d MMM", CultureInfo.InvariantCulture);
    public static string DayTime(DateTimeOffset t) => Local(t).ToString("ddd d MMM HH:mm", CultureInfo.InvariantCulture);
    public static string Time(DateTimeOffset t) => Local(t).ToString("HH:mm", CultureInfo.InvariantCulture);
}

/// <summary>Parses human day/time arguments: "today", "tue", "tirsdag", "2026-12-01", "1/12", "7", "07:00".</summary>
public static partial class DateArgs
{
    static readonly (string[] Names, DayOfWeek Day)[] Weekdays =
    [
        (["mon", "monday", "man", "mandag"], DayOfWeek.Monday),
        (["tue", "tues", "tuesday", "tir", "tirsdag"], DayOfWeek.Tuesday),
        (["wed", "wednesday", "ons", "onsdag"], DayOfWeek.Wednesday),
        (["thu", "thur", "thurs", "thursday", "tor", "torsdag"], DayOfWeek.Thursday),
        (["fri", "friday", "fre", "fredag"], DayOfWeek.Friday),
        (["sat", "saturday", "lør", "lor", "lørdag", "lordag"], DayOfWeek.Saturday),
        (["sun", "sunday", "søn", "son", "søndag", "sondag"], DayOfWeek.Sunday),
    ];

    /// <summary>Weekday names resolve to the next occurrence, today included.</summary>
    public static bool TryParseDay(string input, DateOnly today, out DateOnly day)
    {
        var s = input.Trim().ToLowerInvariant();
        switch (s)
        {
            case "today" or "idag":
                day = today;
                return true;
            case "tomorrow" or "imorgen" or "tmr":
                day = today.AddDays(1);
                return true;
        }

        foreach (var (names, dow) in Weekdays)
        {
            if (names.Contains(s))
            {
                day = today.AddDays(((int)dow - (int)today.DayOfWeek + 7) % 7);
                return true;
            }
        }

        if (DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day))
            return true;

        // Danish style day/month[/year]: 1/12, 1.12, 01-12-2026
        var m = DayMonthRegex().Match(s);
        if (m.Success)
        {
            var d = int.Parse(m.Groups[1].Value);
            var mo = int.Parse(m.Groups[2].Value);
            var hasYear = m.Groups[3].Success;
            var y = hasYear ? int.Parse(m.Groups[3].Value) : today.Year;
            if (y < 100) y += 2000;
            if (mo is >= 1 and <= 12 && d >= 1 && d <= DateTime.DaysInMonth(y, mo))
            {
                day = new DateOnly(y, mo, d);
                if (!hasYear && day < today.AddDays(-7)) day = day.AddYears(1);
                return true;
            }
        }

        day = default;
        return false;
    }

    public static bool TryParseTime(string input, out TimeOnly time)
    {
        var m = TimeRegex().Match(input.Trim());
        if (m.Success)
        {
            var h = int.Parse(m.Groups[1].Value);
            var min = m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : 0;
            if (h < 24 && min < 60)
            {
                time = new TimeOnly(h, min);
                return true;
            }
        }
        time = default;
        return false;
    }

    [GeneratedRegex(@"^(\d{1,2})[./-](\d{1,2})(?:[./-](\d{2}|\d{4}))?$")]
    private static partial Regex DayMonthRegex();

    [GeneratedRegex(@"^(\d{1,2})(?:[:.]?(\d{2}))?$")]
    private static partial Regex TimeRegex();
}
