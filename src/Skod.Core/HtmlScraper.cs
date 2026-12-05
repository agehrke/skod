using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using Microsoft.Extensions.Logging;

namespace Skod;

/// <summary>Extracts data from the server-rendered (Laravel/Blade) account pages.</summary>
public static partial class HtmlScraper
{
    static readonly HtmlParser Parser = new();

    public static IDocument Parse(string html) => Parser.ParseDocument(html);

    public static string? InputValue(string html, string name) =>
        Parse(html).QuerySelector($"input[name='{name}']")?.GetAttribute("value");

    /// <summary>Order ids linked from /my-account/orders.</summary>
    public static List<string> OrderIds(string html) =>
        OrderLinkRegex().Matches(html).Select(m => m.Groups[1].Value).Distinct().ToList();

    /// <summary>
    /// The path and query of the list's next page (Laravel's paginator: <c>a[rel=next]</c>, 5 orders a page),
    /// or null on the last page. Links to other hosts are ignored.
    /// </summary>
    public static string? NextPagePath(string html, Uri baseUri)
    {
        var href = Parse(html).QuerySelector("a[rel='next']")?.GetAttribute("href");
        if (string.IsNullOrWhiteSpace(href) || !Uri.TryCreate(baseUri, href, out var next) || next.Host != baseUri.Host)
            return null;
        return next.PathAndQuery;
    }

    /// <summary>
    /// Parses /my-account/orders/{id}. Each item carries a React cancel button whose data-* attributes we read.
    /// Anything missing that we rely on is reported to <paramref name="log"/> as a "Scrape problem" warning.
    /// </summary>
    public static Order ParseOrder(string orderId, string html, ILogger? log = null)
    {
        void Problem(string what) => log?.LogWarning("Scrape problem: order {OrderId}: {Problem}", orderId, what);

        var doc = Parse(html);
        var orderRef = doc.QuerySelector("nav[aria-label='Breadcrumb'] [aria-current='page']")?.TextContent.Trim();
        if (string.IsNullOrEmpty(orderRef))
        {
            Problem("no order reference in the breadcrumb");
            orderRef = Ids.Short(orderId);
        }

        var buttons = doc.QuerySelectorAll("div.react-cancel-order-item-button");
        if (buttons.Length == 0) Problem("no items (div.react-cancel-order-item-button not found)");

        var items = new List<OrderItem>();
        foreach (var cancel in buttons)
        {
            var itemId = cancel.GetAttribute("data-item-id");
            if (string.IsNullOrEmpty(itemId))
            {
                Problem("an item has no data-item-id");
                continue;
            }
            var li = cancel.Closest("li") ?? cancel.ParentElement!;

            string? offeringId = null, name = null;
            DateTimeOffset? time = null;
            int? duration = null;

            // The reschedule button's data-props is a JSON blob with the structured item details.
            if (li.QuerySelector("[data-props]")?.GetAttribute("data-props") is { } propsJson)
            {
                try
                {
                    using var props = JsonDocument.Parse(propsJson);
                    var p = props.RootElement;
                    offeringId = Str(p, "offeringId");
                    name = Str(p, "offeringName");
                    if (Str(p, "currentTime") is { } t && DateTimeOffset.TryParse(t, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
                        time = parsed;
                    if (p.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number) duration = d.GetInt32();
                }
                catch (JsonException)
                {
                    Problem($"item {itemId} has data-props that isn't valid JSON");
                }
            }

            name ??= li.QuerySelector("img")?.GetAttribute("alt");
            time ??= ParseVisibleDateTime(li, out duration);
            var cancelled = cancel.GetAttribute("data-cancelled") == "true";
            if (name is null) Problem($"item {itemId} has no name");
            name ??= "?";
            if (time is null) Problem($"item {itemId} has no readable date/time");
            // Matching bookings to schedule sessions needs the offering id (cancelled items are ignored anyway).
            if (offeringId is null && !cancelled) Problem($"item {itemId} has no offeringId in data-props");
            if (cancel.GetAttribute("data-can") == "true" && string.IsNullOrEmpty(cancel.GetAttribute("data-token")))
                Problem($"item {itemId} can be cancelled but has no data-token");

            items.Add(new OrderItem(
                OrderId: cancel.GetAttribute("data-order-id") ?? orderId,
                OrderRef: orderRef,
                ItemId: itemId,
                OfferingId: offeringId ?? "",
                Name: name,
                Time: time,
                Duration: duration,
                Badge: FindBadge(li, name),
                CanCancel: cancel.GetAttribute("data-can") == "true",
                CancelMessage: NullIfEmpty(cancel.GetAttribute("data-message")),
                Cancelled: cancelled,
                Token: cancel.GetAttribute("data-token") ?? ""));
        }

        return new Order(orderId, orderRef, items);
    }

    /// <summary>The checkout success page embeds <c>window.order = {...}</c>.</summary>
    public static (string? Id, string? Ref, string? Status)? ParseWindowOrder(string html)
    {
        var m = WindowOrderRegex().Match(html);
        if (!m.Success) return null;
        var bytes = Encoding.UTF8.GetBytes(html[(m.Index + m.Length - 1)..]);
        try
        {
            var reader = new Utf8JsonReader(bytes);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) return null;
            reader.Skip();
            using var doc = JsonDocument.Parse(bytes.AsMemory(0, (int)reader.BytesConsumed));
            var root = doc.RootElement;
            return (Str(root, "id"), Str(root, "order_ref"), Str(root, "status"));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>A status pill ("Waitlist", "Cancelled") sits in a span next to the offering name.</summary>
    static string? FindBadge(IElement li, string name)
    {
        foreach (var span in li.QuerySelectorAll("span"))
        {
            var parent = span.ParentElement;
            if (parent == null) continue;
            var ownText = string.Concat(parent.ChildNodes.OfType<IText>().Select(t => t.Text)).Trim();
            if (ownText == name.Trim()) return NullIfEmpty(span.TextContent.Trim());
        }
        return null;
    }

    static readonly string[] DateFormats = ["d MMMM yyyy", "MMMM d, yyyy"];

    static DateTimeOffset? ParseVisibleDateTime(IElement li, out int? duration)
    {
        duration = null;
        DateOnly? date = null;
        TimeOnly? time = null;
        foreach (var span in li.QuerySelectorAll("span").Select(s => s.TextContent.Trim()))
        {
            if (DateOnly.TryParseExact(span, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) date = d;
            var tm = VisibleTimeRegex().Match(span);
            if (tm.Success)
            {
                time = TimeOnly.ParseExact(tm.Groups[1].Value, "HH:mm", CultureInfo.InvariantCulture);
                duration = int.Parse(tm.Groups[2].Value);
            }
        }
        if (date is null || time is null) return null;
        var dt = date.Value.ToDateTime(time.Value);
        return new DateTimeOffset(dt, Clock.Tz.GetUtcOffset(dt));
    }

    static string? Str(JsonElement e, string prop) =>
        e.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;

    [GeneratedRegex(@"/my-account/orders/([0-9a-f]{24})\b")]
    private static partial Regex OrderLinkRegex();

    [GeneratedRegex(@"window\.order\s*=\s*\{")]
    private static partial Regex WindowOrderRegex();

    [GeneratedRegex(@"^(\d{2}:\d{2}),\s*(\d+)\s*min")]
    private static partial Regex VisibleTimeRegex();
}
