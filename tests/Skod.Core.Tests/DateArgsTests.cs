using Xunit;

namespace Skod.Tests;

public class DateArgsTests
{
    static readonly DateOnly Friday = new(2026, 11, 27);

    [Theory]
    [InlineData("today", "2026-11-27")]
    [InlineData("idag", "2026-11-27")]
    [InlineData("tomorrow", "2026-11-28")]
    [InlineData("fri", "2026-11-27")] // the next occurrence includes today
    [InlineData("tue", "2026-12-01")]
    [InlineData("tirsdag", "2026-12-01")]
    [InlineData("lør", "2026-11-28")]
    [InlineData("SUN", "2026-11-29")]
    [InlineData("2026-12-24", "2026-12-24")]
    [InlineData("1/12", "2026-12-01")]
    [InlineData("1.12", "2026-12-01")]
    [InlineData("5/1", "2027-01-05")] // a date well in the past without a year means next year
    [InlineData("24-12-26", "2026-12-24")]
    public void Parses_days(string input, string expected)
    {
        Assert.True(DateArgs.TryParseDay(input, Friday, out var day));
        Assert.Equal(DateOnly.Parse(expected), day);
    }

    [Theory]
    [InlineData("someday")]
    [InlineData("31/2")]
    [InlineData("7")]
    public void Rejects_non_days(string input) => Assert.False(DateArgs.TryParseDay(input, Friday, out _));

    [Theory]
    [InlineData("7", 7, 0)]
    [InlineData("07", 7, 0)]
    [InlineData("0700", 7, 0)]
    [InlineData("7:30", 7, 30)]
    [InlineData("18.15", 18, 15)]
    [InlineData("730", 7, 30)]
    public void Parses_times(string input, int h, int m)
    {
        Assert.True(DateArgs.TryParseTime(input, out var t));
        Assert.Equal(new TimeOnly(h, m), t);
    }

    [Theory]
    [InlineData("25")]
    [InlineData("7:75")]
    [InlineData("tue")]
    public void Rejects_non_times(string input) => Assert.False(DateArgs.TryParseTime(input, out _));
}
