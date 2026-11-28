using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Skod.Web.Data;
using Skod.Web.Services;

namespace Skod.Web.Pages;

public class IndexModel(TrybeAccessFactory trybeFactory, ScheduleCache schedule, ILogger<IndexModel> log) : PageModel
{
    TrybeAccess Trybe => field ??= trybeFactory.For(User.UserId());

    [BindProperty(SupportsGet = true)] public DateOnly? Day { get; set; }
    [BindProperty(SupportsGet = true)] public string? Q { get; set; }
    const int MaxQuery = 100;
    [BindProperty(SupportsGet = true)] public bool? Fav { get; set; }
    [BindProperty(SupportsGet = true)] public bool Free { get; set; }

    public List<DateOnly> Days { get; private set; } = [];
    public DateOnly Selected { get; private set; }
    public HashSet<DateOnly> BookedDays { get; private set; } = [];
    public List<SessionRowModel> Rows { get; private set; } = [];
    public bool FavOn { get; private set; }
    public bool HasFavorites { get; private set; }
    public int HiddenByFilters { get; private set; }
    public string? Error { get; private set; }

    public async Task OnGetAsync()
    {
        if (Q?.Length > MaxQuery) Q = Q[..MaxQuery];
        var (from, to) = TrybeAccess.Window;
        Days = Enumerable.Range(0, TrybeAccess.DaysAhead).Select(from.AddDays).ToList();
        Selected = Day is { } d && d >= from && d <= to ? d : from;

        var user = await Trybe.GetUserAsync();
        var favorites = await Trybe.GetFavoritesAsync();
        HasFavorites = favorites.Count > 0;
        FavOn = (Fav ?? user.FavoritesOnly) && HasFavorites;

        try
        {
            var scheduleTask = Trybe.GetScheduleAsync(schedule);
            var mineTask = Trybe.GetMyBookingsAsync();
            var (sessions, mine) = (await scheduleTask, await mineTask);

            BookedDays = mine.SelectMany(g => g).Where(i => i.Time.HasValue).Select(i => Clock.LocalDate(i.Time!.Value)).ToHashSet();

            var now = Clock.Now;
            var day = sessions.Where(s => Clock.LocalDate(s.StartTime) == Selected && s.EndTime > now).ToList();
            var rows = day.Select(s => Row(s, mine, favorites)).ToList();
            Rows = rows.Where(r => (!FavOn || r.Favorite || r.Mine != null)
                                   && (!Free || !r.Session.IsFull || r.Mine != null)
                                   && Text.Matches(r.Session, Q)).ToList();
            HiddenByFilters = rows.Count - Rows.Count;
        }
        catch (Exception e) when (e is TrybeException or HttpRequestException or TaskCanceledException)
        {
            log.LogWarning(e, "Loading the schedule failed");
            Error = "Couldn't load the schedule from Skodsborg. Pull to refresh or try again in a moment.";
        }
    }

    public async Task<IActionResult> OnGetRowAsync(string id) => await RowResult(id, r => r);

    public async Task<IActionResult> OnGetConfirmAsync(string id) => await RowResult(id, r =>
    {
        var warnings = new List<string>();
        if (r.Session.IsFull) warnings.Add("The class is full, so you'll join the waitlist.");
        return r with { State = RowState.Confirm, Warnings = warnings };
    });

    public async Task<IActionResult> OnPostBookAsync(string id)
    {
        var row = await FindRow(id);
        if (row is null) return Gone();
        if (row.Mine != null)
            return Partial("_SessionRow", row with { State = RowState.Error, Message = $"You already have this class ({row.Mine.StatusText})." });
        if (!row.CanBook)
            return Partial("_SessionRow", row with { State = RowState.Error, Message = "This class can't be booked any more." });

        try
        {
            var result = await Trybe.BookAsync(row.Session, schedule);
            log.LogInformation("Booked {Session} ({Ref}, waitlisted: {Waitlisted})", row.Session.Id, result.OrderRef, result.Waitlisted);
            var fresh = await FindRow(id) ?? row;
            return Partial("_SessionRow", fresh with
            {
                State = RowState.Done,
                Message = result.Waitlisted ? "You're on the waitlist." : "Booked! A confirmation email is on its way.",
            });
        }
        catch (Exception e) when (e is TrybeException or HttpRequestException or TaskCanceledException)
        {
            log.LogWarning(e, "Booking {Session} failed", id);
            return Partial("_SessionRow", row with { State = RowState.Error, Message = e is TrybeException ? e.Message : "Skodsborg didn't answer. Check your bookings before trying again." });
        }
    }

    async Task<IActionResult> RowResult(string id, Func<SessionRowModel, SessionRowModel> shape) =>
        await FindRow(id) is { } row ? Partial("_SessionRow", shape(row)) : Gone();

    async Task<SessionRowModel?> FindRow(string id)
    {
        var session = (await Trybe.GetScheduleAsync(schedule)).FirstOrDefault(s => s.Id == id);
        if (session is null) return null;
        return Row(session, await Trybe.GetMyBookingsAsync(), await Trybe.GetFavoritesAsync());
    }

    static SessionRowModel Row(Session s, ILookup<(string, DateTimeOffset), OrderItem> mine, List<Favorite> favorites) =>
        new(s, mine[(s.SessionType.Id, s.StartTime)].FirstOrDefault(), IsFavorite(s, favorites));

    static bool IsFavorite(Session s, List<Favorite> favorites) => favorites.Any(f =>
        f.Kind == FavoriteKind.ClassType && f.RefId == s.SessionType.Id ||
        f.Kind == FavoriteKind.Instructor && f.RefId == s.Practitioner?.Id);

    ContentResult Gone() => Content("""<li class="row"><p class="msg msg-error">This class is no longer on the schedule. Reload the page.</p></li>""", "text/html");

    /// <summary>Builds a schedule URL keeping the current filters, with some of them overridden.</summary>
    public string Link(DateOnly? day = null, bool? fav = null, bool? free = null)
    {
        var query = new List<string>();
        var d = day ?? Selected;
        if (d != Clock.Today) query.Add("day=" + Fmt.Iso(d));
        var favValue = fav ?? Fav;
        if (favValue.HasValue) query.Add("fav=" + (favValue.Value ? "true" : "false"));
        if (free ?? Free) query.Add("free=true");
        if (!string.IsNullOrWhiteSpace(Q)) query.Add("q=" + Uri.EscapeDataString(Q));
        return "/" + (query.Count > 0 ? "?" + string.Join("&", query) : "");
    }
}
