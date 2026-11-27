using System.Globalization;

namespace Skod;

public static class Text
{
    /// <summary>Every word of the filter appears in the text (case and accent insensitive).</summary>
    public static bool ContainsAll(string text, string? filter) =>
        string.IsNullOrWhiteSpace(filter) ||
        filter.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(word =>
            CultureInfo.InvariantCulture.CompareInfo.IndexOf(text, word, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0);

    /// <summary>Whether a session matches a free-text filter on class or instructor name.</summary>
    public static bool Matches(Session s, string? filter) =>
        ContainsAll(s.SessionType.Name + " " + s.Practitioner?.Name, filter);
}
