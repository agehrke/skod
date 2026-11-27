using System.Globalization;
using System.Text.RegularExpressions;

namespace Skod.Web;

/// <summary>Display helpers for the views.</summary>
public static partial class Fmt
{
    static readonly CultureInfo En = CultureInfo.GetCultureInfo("en-GB");

    /// <summary>"Skodsborg Cross (50 min.)" → "Skodsborg Cross"; the duration is shown separately.</summary>
    public static string ClassName(string name) => DurationSuffix().Replace(name, "").Trim();

    public static int Minutes(Session s) => (int)Math.Round((s.EndTime - s.StartTime).TotalMinutes);

    public static string Capacity(Session s) => s.IsFull ? "Full" : $"{s.RemainingCapacity}/{s.Capacity}";

    public static string CapacityClass(Session s) =>
        s.IsFull ? "cap-full" : s.RemainingCapacity <= Math.Max(2, s.Capacity / 7) ? "cap-low" : "cap-ok";

    public static string Weekday(DateOnly d) => d.ToString("ddd", En);
    public static string LongDay(DateOnly d) =>
        d == Clock.Today ? "Today" : d == Clock.Today.AddDays(1) ? "Tomorrow" : d.ToString("dddd d MMMM", En);
    public static string When(DateTimeOffset t) => Clock.Local(t).ToString("ddd d MMM, HH:mm", En);
    public static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    [GeneratedRegex(@"\s*\(\d+\s*min\.?\)\s*", RegexOptions.IgnoreCase)]
    private static partial Regex DurationSuffix();
}
