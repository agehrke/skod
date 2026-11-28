using System.Security.Claims;
using Microsoft.Extensions.Caching.Memory;
using Skod.Web.Data;

namespace Skod.Web.Services;

/// <summary>The user must sign in to the app again. <see cref="Reason"/> is a short code shown on the login page.</summary>
public sealed class NeedsLoginException(string reason) : Exception(reason)
{
    public string Reason { get; } = reason;
}

public static class UserClaims
{
    /// <summary>The signed-in app user's id (the Trybe customer id), set as the NameIdentifier claim at login.</summary>
    public static string UserId(this ClaimsPrincipal user) =>
        user.FindFirstValue(ClaimTypes.NameIdentifier) ?? throw new NeedsLoginException("signin");
}

/// <summary>Creates a <see cref="TrybeAccess"/> for one user. Page models create one per request.</summary>
public sealed class TrybeAccessFactory(UserStore store, CredentialProtector protector,
    IMemoryCache cache, UserLocks locks, TrybeHttp http, ILogger<TrybeAccess> log)
{
    public TrybeAccess For(string userId) => new(userId, store, protector, cache, locks, http, log);
}

/// <summary>
/// Per-request gateway to Trybe for the signed-in user: loads their Trybe session, re-logs in silently when it has
/// expired (if they opted in to storing their password), persists the rotated cookies, and caches read results.
/// </summary>
public sealed class TrybeAccess
{
    public const int DaysAhead = 14;
    static readonly TimeSpan OrdersTtl = TimeSpan.FromMinutes(2);
    static readonly TimeSpan ProfileTtl = TimeSpan.FromMinutes(10);

    readonly UserStore _store;
    readonly CredentialProtector _protector;
    readonly IMemoryCache _cache;
    readonly UserLocks _locks;
    readonly ILogger<TrybeAccess> _log;
    readonly TrybeHttp _http;

    readonly Lazy<Task<UserRecord>> _user;
    readonly Lazy<Task<TrybeClient>> _client;
    readonly SemaphoreSlim _reloginLock = new(1, 1);
    readonly SemaphoreSlim _persistLock = new(1, 1);
    TrybeSession? _session;
    string? _persistedJson;
    int _generation;

    public TrybeAccess(string userId, UserStore store, CredentialProtector protector,
        IMemoryCache cache, UserLocks locks, TrybeHttp http, ILogger<TrybeAccess> log)
    {
        UserId = userId;
        _store = store;
        _protector = protector;
        _cache = cache;
        _locks = locks;
        _log = log;
        _http = http;
        _user = new Lazy<Task<UserRecord>>(LoadUserAsync);
        _client = new Lazy<Task<TrybeClient>>(CreateClientAsync);
    }

    public string UserId { get; }

    public Task<UserRecord> GetUserAsync() => _user.Value;

    // ------------------------------------------------------------------ reads (cached)

    public static (DateOnly From, DateOnly To) Window => (Clock.Today, Clock.Today.AddDays(DaysAhead - 1));

    /// <summary>The schedule for <see cref="Window"/>, shared by all users through <paramref name="schedule"/>.</summary>
    public Task<List<Session>> GetScheduleAsync(ScheduleCache schedule)
    {
        var (from, to) = Window;
        return schedule.GetAsync(from, to, () => RunAsync(c => c.GetScheduleAsync(from, to)));
    }

    public async Task<List<Order>> GetOrdersAsync(bool previous = false)
    {
        var key = OrdersKey(previous);
        if (_cache.TryGetValue(key, out List<Order>? cached) && cached != null) return cached;
        var orders = await RunAsync(c => c.GetOrdersAsync(previous));
        _cache.Set(key, orders, OrdersTtl);
        return orders;
    }

    /// <summary>All non-cancelled booked items, keyed by (offering id, start time) to match against schedule sessions.</summary>
    public async Task<ILookup<(string, DateTimeOffset), OrderItem>> GetMyBookingsAsync() =>
        (await GetOrdersAsync())
            .SelectMany(o => o.Items)
            .Where(i => !i.IsCancelled && i.Time.HasValue)
            .OrderBy(i => i.IsWaitlist) // a confirmed booking wins over a waitlist entry
            .ToLookup(i => (i.OfferingId, i.Time!.Value));

    public Task<List<Favorite>> GetFavoritesAsync() => _store.GetFavoritesAsync(UserId);

    /// <summary>The user's Trybe profile. Kept in memory only (never in SQLite), and dropped at sign-out.</summary>
    public async Task<Me> GetProfileAsync()
    {
        var key = ProfileKey;
        if (_cache.TryGetValue(key, out Me? cached) && cached != null) return cached;
        var me = await RunAsync(c => c.GetMeAsync());
        _cache.Set(key, me, ProfileTtl);
        return me;
    }

    // ------------------------------------------------------------------ writes

    /// <summary>Books <paramref name="session"/> and clears <paramref name="schedule"/>, since places left changed.</summary>
    public async Task<BookingResult> BookAsync(Session session, ScheduleCache schedule)
    {
        using var _ = await _locks.AcquireAsync(UserId);
        var me = (await GetUserAsync()).ToMe();
        try
        {
            var result = await RunAsync(c => c.BookAsync(session, me));
            await RecordAsync(result.Waitlisted ? Events.Waitlist : Events.Book);
            return result;
        }
        catch (Exception e) when (e is TrybeException or HttpRequestException or TaskCanceledException)
        {
            await RecordAsync(Events.BookFailed);
            throw;
        }
        finally
        {
            InvalidateAfterChange(schedule);
        }
    }

    /// <summary>Cancels <paramref name="item"/> and clears <paramref name="schedule"/>, since places left changed.</summary>
    public async Task CancelAsync(OrderItem item, ScheduleCache schedule)
    {
        using var _ = await _locks.AcquireAsync(UserId);
        try
        {
            await RunAsync(async c =>
            {
                await c.CancelAsync(item);
                return true;
            });
            await RecordAsync(Events.Cancel);
        }
        catch (Exception e) when (e is TrybeException or HttpRequestException or TaskCanceledException)
        {
            await RecordAsync(Events.CancelFailed);
            throw;
        }
        finally
        {
            InvalidateAfterChange(schedule);
        }
    }

    public async Task SignOutAsync()
    {
        try
        {
            var client = await _client.Value;
            await client.LogoutAsync();
        }
        catch (Exception e) when (e is TrybeException or HttpRequestException or NeedsLoginException)
        {
            // Best effort: the Trybe session is dropped below either way.
        }
        await _store.SignOutAsync(UserId); // drops the stored Trybe cookies and password
        InvalidateOrdersCache();
        _cache.Remove(ProfileKey);
        await RecordAsync(Events.SignOut);
        _log.LogInformation("Signed out {UserId}", UserId);
    }

    /// <summary>Stats only: a failed write must never fail the user's action.</summary>
    async Task RecordAsync(string kind)
    {
        try
        {
            await _store.AddEventAsync(UserId, kind);
        }
        catch (Microsoft.Data.Sqlite.SqliteException e)
        {
            _log.LogWarning(e, "Couldn't record {Event} for {UserId}", kind, UserId);
        }
    }

    void InvalidateAfterChange(ScheduleCache schedule)
    {
        InvalidateOrdersCache();
        var (from, to) = Window;
        schedule.Invalidate(from, to); // remaining capacity changed
    }

    void InvalidateOrdersCache()
    {
        _cache.Remove(OrdersKey(false));
        _cache.Remove(OrdersKey(true));
    }

    string OrdersKey(bool previous) => $"orders:{UserId}:{previous}";
    string ProfileKey => $"profile:{UserId}";

    // ------------------------------------------------------------------ session handling

    async Task<UserRecord> LoadUserAsync() =>
        await _store.GetAsync(UserId) ?? throw new NeedsLoginException("signin");

    async Task<TrybeClient> CreateClientAsync()
    {
        var user = await GetUserAsync();
        _persistedJson = _protector.UnprotectSession(user.ProtectedSession);
        _session = TrybeSession.Deserialize(_persistedJson);
        return _http.CreateClient(_session);
    }

    async Task<T> RunAsync<T>(Func<TrybeClient, Task<T>> op)
    {
        var client = await _client.Value;
        var generation = _generation;
        try
        {
            return await op(client);
        }
        catch (TrybeAuthException)
        {
            await ReloginAsync(client, generation);
            return await op(client);
        }
        finally
        {
            await PersistSessionAsync();
        }
    }

    async Task ReloginAsync(TrybeClient client, int seenGeneration)
    {
        await _reloginLock.WaitAsync();
        try
        {
            if (_generation != seenGeneration) return; // a parallel operation already logged in again

            var user = await GetUserAsync();
            var password = _protector.UnprotectPassword(user.ProtectedPassword);
            if (password is null)
            {
                _log.LogInformation("Trybe session expired for {UserId} and no password is stored; asking them to sign in", user.Id);
                throw new NeedsLoginException("expired");
            }

            _log.LogInformation("Trybe session expired for {UserId}; logging in again", user.Id);
            try
            {
                await client.LoginAsync(new Credentials(user.Email, password));
            }
            catch (TrybeAuthException)
            {
                _log.LogWarning("Silent re-login for {UserId} was rejected (password changed?); stored password removed", user.Id);
                await _store.ForgetPasswordAsync(user.Id);
                throw new NeedsLoginException("password");
            }
            _generation++;
            await RecordAsync(Events.Relogin);
        }
        finally
        {
            _reloginLock.Release();
        }
    }

    /// <summary>Laravel re-issues its cookies on every response; store them when they change.</summary>
    async Task PersistSessionAsync()
    {
        if (_session is null) return;
        await _persistLock.WaitAsync();
        try
        {
            var json = _session.Serialize();
            if (json == _persistedJson) return;
            await _store.UpdateSessionAsync(UserId, _protector.ProtectSession(json));
            _persistedJson = json;
        }
        finally
        {
            _persistLock.Release();
        }
    }
}
