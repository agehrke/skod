using Microsoft.Extensions.Logging;
using Xunit;

namespace Skod.Tests;

/// <summary>"Scrape problem" warnings must fire when the markup changes, and stay quiet on the real pages.</summary>
public class ScrapeProblemTests
{
    static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    public static TheoryData<string> OrderFixtures => new(
        Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Fixtures"), "order_*.html").Select(Path.GetFileName)!);

    [Theory]
    [MemberData(nameof(OrderFixtures))]
    public void Real_order_pages_log_no_problems(string file)
    {
        var log = new ListLogger();
        var id = file["order_".Length..^".html".Length];

        var order = HtmlScraper.ParseOrder(id, Fixture(file), log);

        Assert.NotEmpty(order.Items);
        Assert.Empty(log.Warnings);
    }

    [Fact]
    public void Page_without_item_markup_is_reported()
    {
        var log = new ListLogger();

        var order = HtmlScraper.ParseOrder("6afe14320b1d44068d0c5bdc", "<html><body><h1>Redesigned!</h1></body></html>", log);

        Assert.Empty(order.Items);
        Assert.Contains(log.Warnings, w => w.Contains("Scrape problem") && w.Contains("no items"));
    }

    [Fact]
    public void Item_missing_props_and_visible_time_is_reported()
    {
        var log = new ListLogger();
        const string html = """
            <ul><li>
              <img alt="Cross">
              <div class="react-cancel-order-item-button" data-item-id="abc" data-can="true" data-token="t"></div>
            </li></ul>
            """;

        HtmlScraper.ParseOrder("6afe14320b1d44068d0c5bdc", html, log);

        Assert.Contains(log.Warnings, w => w.Contains("no readable date/time"));
        Assert.Contains(log.Warnings, w => w.Contains("no offeringId"));
    }

    sealed class ListLogger : ILogger
    {
        public List<string> Warnings { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Warning) Warnings.Add(formatter(state, exception));
        }
    }
}
