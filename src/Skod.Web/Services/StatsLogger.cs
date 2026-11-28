using Microsoft.Data.Sqlite;
using Skod.Web.Data;

namespace Skod.Web.Services;

/// <summary>Logs usage stats from SQLite at startup and then daily ("Stats: ..."), and prunes old events.</summary>
public sealed class StatsLogger(UserStore store, ILogger<StatsLogger> log) : BackgroundService
{
    static readonly TimeSpan Interval = TimeSpan.FromDays(1);
    static readonly TimeSpan KeepEvents = TimeSpan.FromDays(400);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                await store.PruneEventsAsync(DateTimeOffset.UtcNow - KeepEvents);
                var s = await store.GetStatsAsync(DateTimeOffset.UtcNow);
                log.LogInformation(
                    "Stats: {Users} users ({SignedIn} signed in, {KeepSignedIn} keep signed in); active 24h/7d/30d: {Active1}/{Active7}/{Active30}; " +
                    "new in 30d: {New30}; {Favorites} favourites from {FavoriteUsers} users ({FavoritesOnly} favourites-only); last 7 days: {Events}",
                    s.Users, s.SignedIn, s.KeepSignedIn, s.Active1, s.Active7, s.Active30, s.New30,
                    s.Favorites, s.FavoriteUsers, s.FavoritesOnly,
                    s.EventsLast7Days.Count == 0 ? "no events" : string.Join(", ", s.EventsLast7Days.Select(e => $"{e.Key} {e.Value}")));
            }
            catch (SqliteException e)
            {
                log.LogWarning(e, "Couldn't read stats from the database");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
