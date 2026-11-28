using Microsoft.Data.Sqlite;

namespace Skod.Web.Data;

public sealed class UserRecord
{
    public required string Id { get; init; }           // Trybe customer id
    public required string Email { get; init; }
    public required string FirstName { get; init; }
    public required string LastName { get; init; }
    public required string FullName { get; init; }
    public string? ProtectedSession { get; init; }      // Data Protection-encrypted TrybeSession JSON
    public string? ProtectedPassword { get; init; }     // only when "keep me signed in" was ticked
    public bool FavoritesOnly { get; init; }

    public bool KeepsSignedIn => ProtectedPassword != null;
    public Me ToMe() => new(Id, FirstName, LastName, FullName, Email);
}

public enum FavoriteKind { ClassType, Instructor }

public sealed record Favorite(FavoriteKind Kind, string RefId, string Name);

/// <summary>Kinds stored in the events table (for stats only).</summary>
public static class Events
{
    public const string Login = "login", Relogin = "relogin", Book = "book", Waitlist = "waitlist", BookFailed = "book-failed",
        Cancel = "cancel", CancelFailed = "cancel-failed", SignOut = "sign-out";
}

public sealed record UsageStats(
    long Users, long SignedIn, long KeepSignedIn, long Active1, long Active7, long Active30, long New30,
    long Favorites, long FavoriteUsers, long FavoritesOnly, Dictionary<string, long> EventsLast7Days);

/// <summary>Tiny SQLite store for users, their Trybe sessions and favourites.</summary>
public sealed class UserStore(string connectionString)
{
    const int SchemaVersion = 2;

    public void Initialize()
    {
        using var db = Open();
        Exec(db, "PRAGMA journal_mode=WAL;");
        var version = Convert.ToInt32(Scalar(db, "PRAGMA user_version;"));
        if (version < 1)
        {
            Exec(db, """
                CREATE TABLE IF NOT EXISTS users (
                    id                 TEXT PRIMARY KEY,
                    email              TEXT NOT NULL,
                    first_name         TEXT NOT NULL,
                    last_name          TEXT NOT NULL,
                    full_name          TEXT NOT NULL,
                    protected_session  TEXT,
                    protected_password TEXT,
                    favorites_only     INTEGER NOT NULL DEFAULT 0,
                    created_at         TEXT NOT NULL,
                    last_login_at      TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS favorites (
                    user_id TEXT NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                    kind    INTEGER NOT NULL,
                    ref_id  TEXT NOT NULL,
                    name    TEXT NOT NULL,
                    PRIMARY KEY (user_id, kind, ref_id)
                );
                """);
        }
        if (version < 2)
        {
            // last_seen_at: updated whenever the user's Trybe session is used (roughly: every page that hits Trybe).
            // events: one row per sign-in, booking, cancellation... kept ~400 days, for stats only.
            Exec(db, """
                ALTER TABLE users ADD COLUMN last_seen_at TEXT;
                CREATE TABLE IF NOT EXISTS events (
                    at      TEXT NOT NULL,
                    user_id TEXT,
                    kind    TEXT NOT NULL
                );
                CREATE INDEX IF NOT EXISTS events_at ON events(at);
                """);
        }
        Exec(db, $"PRAGMA user_version = {SchemaVersion};");
    }

    public async Task<UserRecord?> GetAsync(string id)
    {
        await using var db = Open();
        await using var cmd = Command(db, "SELECT id, email, first_name, last_name, full_name, protected_session, protected_password, favorites_only FROM users WHERE id = $id", ("$id", id));
        await using var r = await cmd.ExecuteReaderAsync();
        if (!await r.ReadAsync()) return null;
        return new UserRecord
        {
            Id = r.GetString(0),
            Email = r.GetString(1),
            FirstName = r.GetString(2),
            LastName = r.GetString(3),
            FullName = r.GetString(4),
            ProtectedSession = r.IsDBNull(5) ? null : r.GetString(5),
            ProtectedPassword = r.IsDBNull(6) ? null : r.GetString(6),
            FavoritesOnly = r.GetInt64(7) != 0,
        };
    }

    /// <summary>Creates or refreshes the user after a successful Trybe login. Favourites and settings are kept.</summary>
    public async Task UpsertOnLoginAsync(UserRecord u)
    {
        await using var db = Open();
        var now = Now();
        await using var cmd = Command(db, """
            INSERT INTO users (id, email, first_name, last_name, full_name, protected_session, protected_password, created_at, last_login_at, last_seen_at)
            VALUES ($id, $email, $first, $last, $full, $session, $password, $now, $now, $now)
            ON CONFLICT(id) DO UPDATE SET
                email = excluded.email, first_name = excluded.first_name, last_name = excluded.last_name,
                full_name = excluded.full_name, protected_session = excluded.protected_session,
                protected_password = excluded.protected_password, last_login_at = excluded.last_login_at,
                last_seen_at = excluded.last_seen_at
            """,
            ("$id", u.Id), ("$email", u.Email), ("$first", u.FirstName), ("$last", u.LastName), ("$full", u.FullName),
            ("$session", u.ProtectedSession), ("$password", u.ProtectedPassword), ("$now", now));
        await cmd.ExecuteNonQueryAsync();
    }

    public Task UpdateSessionAsync(string id, string? protectedSession) =>
        ExecAsync("UPDATE users SET protected_session = $v, last_seen_at = $now WHERE id = $id",
            ("$id", id), ("$v", protectedSession), ("$now", Now()));

    // ------------------------------------------------------------------ events and stats

    public Task AddEventAsync(string? userId, string kind) =>
        ExecAsync("INSERT INTO events (at, user_id, kind) VALUES ($at, $u, $k)", ("$at", Now()), ("$u", userId), ("$k", kind));

    public Task PruneEventsAsync(DateTimeOffset olderThan) =>
        ExecAsync("DELETE FROM events WHERE at < $t", ("$t", Iso(olderThan)));

    public async Task<UsageStats> GetStatsAsync(DateTimeOffset now)
    {
        await using var db = Open();
        string Ago(int days) => Iso(now.AddDays(-days));

        await using var users = Command(db, """
            SELECT COUNT(*),
                   COUNT(protected_session),
                   COUNT(protected_password),
                   SUM(COALESCE(last_seen_at, last_login_at) >= $d1),
                   SUM(COALESCE(last_seen_at, last_login_at) >= $d7),
                   SUM(COALESCE(last_seen_at, last_login_at) >= $d30),
                   SUM(created_at >= $d30),
                   SUM(favorites_only),
                   (SELECT COUNT(*) FROM favorites),
                   (SELECT COUNT(DISTINCT user_id) FROM favorites)
            FROM users
            """, ("$d1", Ago(1)), ("$d7", Ago(7)), ("$d30", Ago(30)));
        await using var r = await users.ExecuteReaderAsync();
        await r.ReadAsync();
        long L(int i) => r.IsDBNull(i) ? 0 : r.GetInt64(i);
        var (total, signedIn, keep, a1, a7, a30, new30, favOnly, favs, favUsers) =
            (L(0), L(1), L(2), L(3), L(4), L(5), L(6), L(7), L(8), L(9));

        var events = new Dictionary<string, long>();
        await using var ev = Command(db, "SELECT kind, COUNT(*) FROM events WHERE at >= $d7 GROUP BY kind ORDER BY kind", ("$d7", Ago(7)));
        await using var er = await ev.ExecuteReaderAsync();
        while (await er.ReadAsync()) events[er.GetString(0)] = er.GetInt64(1);

        return new UsageStats(total, signedIn, keep, a1, a7, a30, new30, favs, favUsers, favOnly, events);
    }

    /// <summary>Timestamps are stored as ISO-8601 UTC text, which sorts and compares chronologically.</summary>
    static string Iso(DateTimeOffset t) => t.ToUniversalTime().ToString("O");
    static string Now() => Iso(DateTimeOffset.UtcNow);

    public Task ForgetPasswordAsync(string id) =>
        ExecAsync("UPDATE users SET protected_password = NULL WHERE id = $id", ("$id", id));

    public Task SignOutAsync(string id) =>
        ExecAsync("UPDATE users SET protected_session = NULL, protected_password = NULL WHERE id = $id", ("$id", id));

    public Task SetFavoritesOnlyAsync(string id, bool value) =>
        ExecAsync("UPDATE users SET favorites_only = $v WHERE id = $id", ("$id", id), ("$v", value ? 1 : 0));

    public async Task<List<Favorite>> GetFavoritesAsync(string userId)
    {
        await using var db = Open();
        await using var cmd = Command(db, "SELECT kind, ref_id, name FROM favorites WHERE user_id = $id ORDER BY name", ("$id", userId));
        await using var r = await cmd.ExecuteReaderAsync();
        var list = new List<Favorite>();
        while (await r.ReadAsync())
            list.Add(new Favorite((FavoriteKind)r.GetInt32(0), r.GetString(1), r.GetString(2)));
        return list;
    }

    /// <summary>Adds or removes a favourite; returns whether it is now a favourite.</summary>
    public async Task<bool> ToggleFavoriteAsync(string userId, FavoriteKind kind, string refId, string name)
    {
        await using var db = Open();
        await using var del = Command(db, "DELETE FROM favorites WHERE user_id = $u AND kind = $k AND ref_id = $r",
            ("$u", userId), ("$k", (int)kind), ("$r", refId));
        if (await del.ExecuteNonQueryAsync() > 0) return false;
        await using var ins = Command(db, "INSERT INTO favorites (user_id, kind, ref_id, name) VALUES ($u, $k, $r, $n)",
            ("$u", userId), ("$k", (int)kind), ("$r", refId), ("$n", name));
        await ins.ExecuteNonQueryAsync();
        return true;
    }

    // ------------------------------------------------------------------ plumbing

    SqliteConnection Open()
    {
        var db = new SqliteConnection(connectionString);
        db.Open();
        Exec(db, "PRAGMA foreign_keys = ON;");
        return db;
    }

    static SqliteCommand Command(SqliteConnection db, string sql, params (string Name, object? Value)[] args)
    {
        var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd;
    }

    async Task ExecAsync(string sql, params (string, object?)[] args)
    {
        await using var db = Open();
        await using var cmd = Command(db, sql, args);
        await cmd.ExecuteNonQueryAsync();
    }

    static void Exec(SqliteConnection db, string sql)
    {
        using var cmd = Command(db, sql);
        cmd.ExecuteNonQuery();
    }

    static object? Scalar(SqliteConnection db, string sql)
    {
        using var cmd = Command(db, sql);
        return cmd.ExecuteScalar();
    }
}
