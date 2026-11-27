using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Skod;

public class TrybeException(string message) : Exception(message);

/// <summary>The Trybe session is missing or expired; logging in again should fix it.</summary>
public sealed class TrybeAuthException(string message) : TrybeException(message);

/// <summary>
/// Client for the Trybe-powered shop at skodsborg.try.be, acting as one logged-in customer.
/// Cheap to create: share one <see cref="HttpClient"/> from <see cref="CreateHttpClient"/> and pass a
/// per-user <see cref="TrybeSession"/>. See API.md for the reverse-engineered endpoints.
/// </summary>
public sealed class TrybeClient(HttpClient http, TrybeSession session, Action<string>? log = null)
{
    public const string BaseUrl = "https://skodsborg.try.be";
    public const string SiteId = "a1ecf099-7de7-4b0f-80e4-022d3e414f5f";
    static readonly Uri BaseUri = new(BaseUrl);

    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    // The site's own pages fire requests in parallel; keep it modest per user.
    readonly SemaphoreSlim _throttle = new(4);

    /// <summary>
    /// The shared HTTP client. Cookies are handled per <see cref="TrybeSession"/>, not by the handler,
    /// and redirects are not followed (login and checkout outcomes are read from the redirect target).
    /// </summary>
    public static HttpClient CreateHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            UseCookies = false,
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        };
        var client = new HttpClient(handler) { BaseAddress = BaseUri, Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (compatible; skod/1.0)");
        client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en-GB");
        return client;
    }

    // ---------------------------------------------------------------- auth

    /// <summary>Returns the logged-in customer, or null if the session is not (or no longer) logged in.</summary>
    public async Task<Me?> TryGetMeAsync()
    {
        using var res = await SendAsync(HttpMethod.Get, "/my-account/me", json: true);
        if (res.StatusCode != HttpStatusCode.OK) return null;
        try
        {
            return (await res.Content.ReadFromJsonAsync<DataEnvelope<Me>>(Json))?.Data;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Reuses the session if still valid, otherwise logs in.</summary>
    public async Task<Me> EnsureLoggedInAsync(Credentials creds) =>
        await TryGetMeAsync() ?? await LoginAsync(creds);

    /// <summary>Logs in with the website's form, replacing whatever the session held.</summary>
    public async Task<Me> LoginAsync(Credentials creds)
    {
        session.Clear();
        var html = await GetHtmlAsync("/login");
        var token = HtmlScraper.InputValue(html, "_token") ?? throw new TrybeException("Login page has no _token field.");
        var brand = HtmlScraper.InputValue(html, "brand_id") ?? throw new TrybeException("Login page has no brand_id field.");

        using (var res = await SendAsync(HttpMethod.Post, "/login", new FormUrlEncodedContent(new Dictionary<string, string>
               {
                   ["_token"] = token,
                   ["brand_id"] = brand,
                   ["email"] = creds.Email,
                   ["password"] = creds.Password,
               }), referer: "/login"))
        {
            var location = res.Headers.Location?.ToString() ?? "";
            if (!IsRedirect(res.StatusCode))
                throw new TrybeException($"Login failed (HTTP {(int)res.StatusCode}).");
            if (location.Contains("/login", StringComparison.OrdinalIgnoreCase))
                throw new TrybeAuthException("Wrong email or password.");
        }

        return await TryGetMeAsync() ?? throw new TrybeException("Logged in, but the account page is not accessible.");
    }

    /// <summary>Logs out on the website (best effort) and clears the session.</summary>
    public async Task LogoutAsync()
    {
        try
        {
            using var _ = await SendAsync(HttpMethod.Get, "/logout");
        }
        catch (HttpRequestException) { }
        session.Clear();
    }

    // ---------------------------------------------------------------- schedule

    /// <summary>Sessions starting on any local day in [from, to].</summary>
    public async Task<List<Session>> GetScheduleAsync(DateOnly from, DateOnly to)
    {
        // The site requests a week at a time; do the same to stay within whatever limits it has.
        var chunks = new List<Task<ScheduleResponse>>();
        for (var start = from; start <= to; start = start.AddDays(7))
        {
            var end = start.AddDays(6) < to ? start.AddDays(6) : to;
            var dateFrom = Clock.StartOfDay(start).ToString("yyyy-MM-dd'T'HH:mm:sszzz");
            // date_to is padded by a day and the result filtered locally, so its inclusivity doesn't matter.
            var url = $"/api/schedule?site_id={SiteId}&date_from={Uri.EscapeDataString(dateFrom)}&date_to={end.AddDays(1):yyyy-MM-dd}";
            chunks.Add(GetJsonAsync<ScheduleResponse>(url));
        }
        var responses = await Task.WhenAll(chunks);

        // Anonymous requests get 200 with empty lists instead of 401, so tell "nothing scheduled" from "logged out".
        if (responses.All(r => r.Data.Count == 0 && (r.Practitioners?.Count ?? 0) == 0) && await TryGetMeAsync() is null)
            throw new TrybeAuthException("Not logged in to Trybe.");

        return responses
            .SelectMany(r => r.Data)
            .DistinctBy(s => s.Id)
            .Where(s => Clock.LocalDate(s.StartTime) is var d && d >= from && d <= to)
            .OrderBy(s => s.StartTime)
            .ThenBy(s => s.SessionType.Name)
            .ToList();
    }

    // ---------------------------------------------------------------- orders

    public async Task<List<Order>> GetOrdersAsync(bool previous = false)
    {
        var html = await GetHtmlAsync(previous ? "/my-account/orders?previous=true" : "/my-account/orders");
        var orders = await Task.WhenAll(HtmlScraper.OrderIds(html).Select(async id =>
            HtmlScraper.ParseOrder(id, await GetHtmlAsync($"/my-account/orders/{id}"))));
        return orders.ToList();
    }

    public async Task CancelAsync(OrderItem item)
    {
        using var res = await SendAsync(HttpMethod.Post,
            $"/my-account/orders/{item.OrderId}/items/{item.ItemId}/cancel",
            JsonContent.Create(new { token = item.Token }), json: true,
            referer: $"/my-account/orders/{item.OrderId}");
        ThrowIfUnauthenticated(res);
        if ((int)res.StatusCode > 299)
            throw new TrybeException("Cancel failed: " + await ErrorText(res));
    }

    // ---------------------------------------------------------------- booking

    public async Task<Basket> GetBasketAsync() => (await GetJsonAsync<DataEnvelope<Basket>>("/basket")).Data;

    /// <summary>
    /// Books (or waitlists, if full) a session: add to basket, then submit the zero-price checkout.
    /// Mirrors the browser flow: POST /basket/add-item, GET /checkout, POST /checkout/payment.
    /// </summary>
    public async Task<BookingResult> BookAsync(Session target, Me me)
    {
        var basket = await GetBasketAsync();
        if (basket.Items.Count > 0)
            throw new TrybeException(
                $"Your basket already holds {basket.Items.Count} item(s) ({string.Join(", ", basket.Items.Select(i => i.OfferingName))}). " +
                "Complete or empty it on the website, or wait for the reservation to expire (~15 min), then retry.");

        var body = new
        {
            offering_id = target.SessionType.Id,
            offering_type = "session",
            guests = new[]
            {
                new { name = me.FullName, is_lead_booker = true, first_name = me.FirstName, last_name = me.LastName },
            },
            item_configuration = new { session_id = target.Id },
        };

        using (var res = await SendAsync(HttpMethod.Post, "/basket/add-item", JsonContent.Create(body), json: true, referer: "/schedule"))
        {
            ThrowIfUnauthenticated(res);
            if (!res.IsSuccessStatusCode)
                throw new TrybeException("Could not add the class to the basket: " + await ErrorText(res));
            basket = (await res.Content.ReadFromJsonAsync<DataEnvelope<Basket>>(Json))!.Data;
        }

        if (basket.Items.Count != 1)
            throw new TrybeException($"Expected exactly one item in the basket, found {basket.Items.Count}; not checking out.");
        var item = basket.Items[0];
        if (item.Validity is { Valid: false } v)
            throw new TrybeException($"The basket item is not valid: {v.Errors}");

        await GetHtmlAsync("/checkout");

        using (var res = await SendAsync(HttpMethod.Post, "/checkout/payment",
                   new FormUrlEncodedContent([new KeyValuePair<string, string>("special_requests", "")]), referer: "/checkout"))
        {
            var location = res.Headers.Location?.ToString() ?? "";
            if (!IsRedirect(res.StatusCode) || !location.Contains("/checkout/success"))
                throw new TrybeException(
                    $"Checkout did not succeed (HTTP {(int)res.StatusCode}{(location.Length > 0 ? ", redirected to " + location : "")}). " +
                    "Check your bookings before retrying.");
        }

        var order = HtmlScraper.ParseWindowOrder(await GetHtmlAsync("/checkout/success"));
        return new BookingResult(order?.Id, order?.Ref, item.WillBeWaitlisted);
    }

    // ---------------------------------------------------------------- http plumbing

    async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, HttpContent? content = null, bool json = false, string? referer = null)
    {
        await _throttle.WaitAsync();
        try
        {
            using var req = new HttpRequestMessage(method, path) { Content = content };
            req.Headers.Accept.ParseAdd(json ? "application/json" : "text/html,application/xhtml+xml");
            if (method != HttpMethod.Get) req.Headers.TryAddWithoutValidation("Origin", BaseUrl);
            if (referer != null) req.Headers.Referrer = new Uri(BaseUri, referer);

            var uri = new Uri(BaseUri, path);
            var cookieHeader = session.Cookies.GetCookieHeader(uri);
            if (cookieHeader.Length > 0) req.Headers.TryAddWithoutValidation("Cookie", cookieHeader);

            var res = await http.SendAsync(req);

            if (res.Headers.TryGetValues("Set-Cookie", out var setCookies))
            {
                foreach (var header in setCookies)
                {
                    try
                    {
                        session.Cookies.SetCookies(uri, header);
                    }
                    catch (CookieException) { /* ignore malformed third-party cookies */ }
                }
            }

            log?.Invoke($"  {method} {path} -> {(int)res.StatusCode}{(res.Headers.Location is { } l ? " => " + l : "")}");
            return res;
        }
        finally
        {
            _throttle.Release();
        }
    }

    async Task<string> GetHtmlAsync(string path)
    {
        using var res = await SendAsync(HttpMethod.Get, path);
        ThrowIfUnauthenticated(res);
        if (res.StatusCode != HttpStatusCode.OK)
            throw new TrybeException($"GET {path} failed: HTTP {(int)res.StatusCode}.");
        return await res.Content.ReadAsStringAsync();
    }

    async Task<T> GetJsonAsync<T>(string path)
    {
        using var res = await SendAsync(HttpMethod.Get, path, json: true);
        ThrowIfUnauthenticated(res);
        if (!res.IsSuccessStatusCode)
            throw new TrybeException($"GET {path.Split('?')[0]} failed: {await ErrorText(res)}");
        return await res.Content.ReadFromJsonAsync<T>(Json) ?? throw new TrybeException($"GET {path} returned no data.");
    }

    static void ThrowIfUnauthenticated(HttpResponseMessage res)
    {
        if (res.StatusCode is HttpStatusCode.Unauthorized or (HttpStatusCode)419 // Laravel: CSRF token / session expired
            || IsRedirect(res.StatusCode) && res.Headers.Location?.AbsolutePathOrString().Contains("/login") == true
                                          && res.RequestMessage?.RequestUri?.AbsolutePath != "/login")
            throw new TrybeAuthException("The Trybe session has expired.");
    }

    static bool IsRedirect(HttpStatusCode code) => (int)code is >= 300 and < 400;

    /// <summary>Laravel errors look like {"message": "...", "errors": {...}}.</summary>
    static async Task<string> ErrorText(HttpResponseMessage res)
    {
        var body = await res.Content.ReadAsStringAsync();
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            var message = root.TryGetProperty("message", out var m) ? m.ToString() : null;
            var errors = root.TryGetProperty("errors", out var e) ? e.ToString() : null;
            if (message != null || errors != null)
                return $"{message} {errors}".Trim();
        }
        catch (JsonException) { }
        return $"HTTP {(int)res.StatusCode}: {(body.Length > 300 ? body[..300] + "..." : body)}";
    }
}

static class UriExtensions
{
    public static string AbsolutePathOrString(this Uri uri) => uri.IsAbsoluteUri ? uri.AbsolutePath : uri.OriginalString;
}
