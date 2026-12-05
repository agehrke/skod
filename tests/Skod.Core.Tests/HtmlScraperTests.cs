using Xunit;

namespace Skod.Tests;

/// <summary>Fixtures are real pages captured 2026-11-27 with personal data and tokens replaced.</summary>
public class HtmlScraperTests
{
    static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    [Fact]
    public void OrderIds_are_extracted_from_the_orders_list()
    {
        var ids = HtmlScraper.OrderIds(Fixture("orders.html"));
        Assert.Contains("6afe14320b1d44068d0c5bdc", ids);
        Assert.Contains("6b09cd9d4376643a7103db84", ids);
        Assert.Equal(ids.Count, ids.Distinct().Count());
    }

    static readonly Uri Base = new("https://skodsborg.try.be/");

    [Fact]
    public void NextPagePath_follows_rel_next_and_keeps_the_query()
    {
        // Shape of Laravel's paginator as captured 2026-12-05.
        var html = """
            <nav role="navigation" aria-label="Pagination Navigation">
              <a href="https://skodsborg.try.be/my-account/orders?previous=true&amp;page=2" aria-label="Go to page 2">2</a>
              <a href="https://skodsborg.try.be/my-account/orders?previous=true&amp;page=2" rel="next" aria-label="Next">&rsaquo;</a>
            </nav>
            """;
        Assert.Equal("/my-account/orders?previous=true&page=2", HtmlScraper.NextPagePath(html, Base));
    }

    [Fact]
    public void NextPagePath_is_null_on_the_last_page_or_for_other_hosts()
    {
        var last = """<nav aria-label="Pagination Navigation"><a href="https://skodsborg.try.be/my-account/orders?page=1" rel="prev">&lsaquo;</a></nav>""";
        Assert.Null(HtmlScraper.NextPagePath(last, Base));
        Assert.Null(HtmlScraper.NextPagePath(Fixture("orders.html"), Base));
        Assert.Null(HtmlScraper.NextPagePath("""<a rel="next" href="https://evil.example/x">next</a>""", Base));
    }

    [Fact]
    public void Order_with_two_items_parses_ref_times_and_cancel_state()
    {
        var order = HtmlScraper.ParseOrder("6afe14320b1d44068d0c5bdc", Fixture("order_6afe14320b1d44068d0c5bdc.html"));

        Assert.Equal("ACA6BC", order.Ref);
        Assert.Equal(2, order.Items.Count);

        var past = order.Items[0];
        Assert.Equal("Skodsborg Cross (50 min.)", past.Name);
        Assert.Equal("6a841e1a232217ce5d0b355c", past.OfferingId);
        Assert.Equal(new DateTimeOffset(2026, 11, 26, 7, 0, 0, TimeSpan.FromHours(1)), past.Time);
        Assert.Equal(50, past.Duration);
        Assert.False(past.CanCancel);
        Assert.NotNull(past.CancelMessage);

        var upcoming = order.Items[1];
        Assert.Equal("0be617", upcoming.ShortId);
        Assert.True(upcoming.CanCancel);
        Assert.False(upcoming.IsCancelled);
        Assert.Equal("booked", upcoming.StatusText);
        Assert.Equal("TESTTOKEN", upcoming.Token);
    }

    [Fact]
    public void Cancelled_item_is_recognised()
    {
        var order = HtmlScraper.ParseOrder("6aff2cf39297b4ad770f660f", Fixture("order_6aff2cf39297b4ad770f660f.html"));
        var cancelled = Assert.Single(order.Items, i => i.ShortId == "0f7e0a");
        Assert.True(cancelled.IsCancelled);
        Assert.False(cancelled.CanCancel);
        Assert.Equal("cancelled", cancelled.StatusText);
    }

    [Fact]
    public void Waitlist_badge_is_recognised()
    {
        var order = HtmlScraper.ParseOrder("6b09cd9d4376643a7103db84", Fixture("order_6b09cd9d4376643a7103db84.html"));
        var item = Assert.Single(order.Items);
        Assert.True(item.IsWaitlist);
        Assert.Equal("waitlist", item.StatusText);
        Assert.True(item.CanCancel);
        Assert.Equal(new DateTimeOffset(2026, 12, 8, 7, 0, 0, TimeSpan.FromHours(1)), item.Time);
    }

    [Fact]
    public void Checkout_success_exposes_window_order()
    {
        var order = HtmlScraper.ParseWindowOrder(Fixture("checkout_success.html"));
        Assert.NotNull(order);
        Assert.Equal("6b09c7237f1f796bfd0089d9", order.Value.Id);
        Assert.Equal("ACE047", order.Value.Ref);
        Assert.Equal("submitted", order.Value.Status);
    }

    [Fact]
    public void InputValue_reads_hidden_fields()
    {
        const string html = """<form><input type="hidden" name="_token" value="abc"><input name="brand_id" value="b1"/></form>""";
        Assert.Equal("abc", HtmlScraper.InputValue(html, "_token"));
        Assert.Equal("b1", HtmlScraper.InputValue(html, "brand_id"));
        Assert.Null(HtmlScraper.InputValue(html, "missing"));
    }
}
