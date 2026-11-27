using System.Net;
using System.Text.Json;

namespace Skod;

public sealed record Credentials(string Email, string Password);

/// <summary>
/// The cookie jar of one Trybe login. Serializable so it can be cached (a file for the CLI, the database for the web app).
/// Thread-safe: <see cref="CookieContainer"/> handles concurrent access.
/// </summary>
public sealed class TrybeSession
{
    internal CookieContainer Cookies { get; } = new();

    public bool IsEmpty => Cookies.Count == 0;

    public void Clear()
    {
        foreach (Cookie c in Cookies.GetAllCookies()) c.Expired = true;
    }

    sealed record StoredCookie(string Name, string Value, string Domain, string Path, DateTime Expires, bool Secure, bool HttpOnly);

    public string Serialize() => JsonSerializer.Serialize(
        Cookies.GetAllCookies()
            .Where(c => !c.Expired)
            .OrderBy(c => c.Name, StringComparer.Ordinal)
            .Select(c => new StoredCookie(c.Name, c.Value, c.Domain, c.Path, c.Expires.ToUniversalTime(), c.Secure, c.HttpOnly)));

    /// <summary>Restores a session; anything unreadable yields an empty session (which just means logging in again).</summary>
    public static TrybeSession Deserialize(string? json)
    {
        var session = new TrybeSession();
        if (string.IsNullOrWhiteSpace(json)) return session;
        try
        {
            foreach (var c in JsonSerializer.Deserialize<List<StoredCookie>>(json) ?? [])
            {
                var expires = DateTime.SpecifyKind(c.Expires, DateTimeKind.Utc);
                if (c.Expires != DateTime.MinValue && expires < DateTime.UtcNow) continue;
                session.Cookies.Add(new Cookie(c.Name, c.Value, c.Path, c.Domain)
                {
                    Expires = c.Expires == DateTime.MinValue ? DateTime.MinValue : expires.ToLocalTime(),
                    Secure = c.Secure,
                    HttpOnly = c.HttpOnly,
                });
            }
        }
        catch (Exception e) when (e is JsonException or CookieException or ArgumentException)
        {
            return new TrybeSession();
        }
        return session;
    }
}
