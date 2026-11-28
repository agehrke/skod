using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Caching.Memory;

namespace Skod.Web.Services;

/// <summary>The one HTTP client shared by all users (cookies are per <see cref="TrybeSession"/>).</summary>
public sealed class TrybeHttp(ILoggerFactory loggers) : IDisposable
{
    readonly ILogger _log = loggers.CreateLogger("Skod.Trybe");

    public HttpClient Client { get; } = TrybeClient.CreateHttpClient();

    /// <summary>A client for one user's session; logs requests and scrape problems under "Skod.Trybe".</summary>
    public TrybeClient CreateClient(TrybeSession session) => new(Client, session, _log);

    public void Dispose() => Client.Dispose();
}

/// <summary>
/// Pseudonymous stand-in for an email address in logs: a keyed hash, so the same address always gets the same tag
/// (failed attempts can be correlated) but the address can't be recovered or guessed from the log alone.
/// The key is created once in the data folder.
/// </summary>
public sealed class EmailTagger
{
    readonly byte[] _key;

    public EmailTagger(string keyPath)
    {
        if (File.Exists(keyPath))
        {
            _key = File.ReadAllBytes(keyPath);
        }
        else
        {
            _key = RandomNumberGenerator.GetBytes(32);
            File.WriteAllBytes(keyPath, _key);
        }
    }

    public string Tag(string? email)
    {
        var normalized = (email ?? "").Trim().ToLowerInvariant();
        var hash = HMACSHA256.HashData(_key, System.Text.Encoding.UTF8.GetBytes(normalized));
        return "email:" + Convert.ToHexStringLower(hash.AsSpan(0, 5));
    }
}

/// <summary>Encrypts Trybe sessions and (opt-in) passwords at rest with ASP.NET Data Protection.</summary>
public sealed class CredentialProtector(IDataProtectionProvider provider)
{
    readonly IDataProtector _session = provider.CreateProtector("Skod.TrybeSession.v1");
    readonly IDataProtector _password = provider.CreateProtector("Skod.TrybePassword.v1");

    public string ProtectSession(string json) => _session.Protect(json);
    public string ProtectPassword(string password) => _password.Protect(password);
    public string? UnprotectSession(string? value) => Unprotect(_session, value);
    public string? UnprotectPassword(string? value) => Unprotect(_password, value);

    /// <summary>Lost or rotated keys just mean the user has to sign in again.</summary>
    static string? Unprotect(IDataProtector p, string? value)
    {
        if (string.IsNullOrEmpty(value)) return null;
        try
        {
            return p.Unprotect(value);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }
}

/// <summary>
/// The schedule is the same for everyone (remaining capacity is global), so one fetch serves all users for a minute.
/// Concurrent requests share the in-flight fetch.
/// </summary>
public sealed class ScheduleCache(IMemoryCache cache)
{
    static readonly TimeSpan Ttl = TimeSpan.FromSeconds(60);

    public async Task<List<Session>> GetAsync(DateOnly from, DateOnly to, Func<Task<List<Session>>> fetch)
    {
        var key = Key(from, to);
        var lazy = cache.GetOrCreate(key, e =>
        {
            e.AbsoluteExpirationRelativeToNow = Ttl;
            return new Lazy<Task<List<Session>>>(fetch);
        })!;
        try
        {
            return await lazy.Value;
        }
        catch
        {
            cache.Remove(key); // don't let one user's failure poison everyone's cache
            throw;
        }
    }

    public void Invalidate(DateOnly from, DateOnly to) => cache.Remove(Key(from, to));

    static string Key(DateOnly from, DateOnly to) => $"schedule:{from:yyyyMMdd}:{to:yyyyMMdd}";
}

/// <summary>Serializes basket-mutating operations per user (a double tap must not add two items).</summary>
public sealed class UserLocks
{
    readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new();

    public async Task<IDisposable> AcquireAsync(string userId)
    {
        var sem = _locks.GetOrAdd(userId, _ => new SemaphoreSlim(1, 1));
        if (!await sem.WaitAsync(TimeSpan.FromSeconds(60)))
            throw new TrybeException("Another booking for your account is still in progress.");
        return new Releaser(sem);
    }

    sealed class Releaser(SemaphoreSlim sem) : IDisposable
    {
        int _released;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0) sem.Release();
        }
    }
}

/// <summary>
/// Limits login attempts per client IP and per email, so the app can't be used to brute-force Trybe accounts.
/// </summary>
public sealed class LoginThrottle : IDisposable
{
    readonly PartitionedRateLimiter<string> _byIp = Create(permits: 10, window: TimeSpan.FromMinutes(10));
    readonly PartitionedRateLimiter<string> _byEmail = Create(permits: 5, window: TimeSpan.FromMinutes(15));

    public bool TryAcquire(string ip, string email)
    {
        using var a = _byIp.AttemptAcquire(ip);
        using var b = _byEmail.AttemptAcquire(email.Trim().ToLowerInvariant());
        return a.IsAcquired && b.IsAcquired;
    }

    static PartitionedRateLimiter<string> Create(int permits, TimeSpan window) =>
        PartitionedRateLimiter.Create<string, string>(key => RateLimitPartition.GetFixedWindowLimiter(key, _ =>
            new FixedWindowRateLimiterOptions { PermitLimit = permits, Window = window, QueueLimit = 0 }));

    public void Dispose()
    {
        _byIp.Dispose();
        _byEmail.Dispose();
    }
}
