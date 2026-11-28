using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Skod.Web.Data;
using Skod.Web.Services;

namespace Skod.Web.Pages;

public sealed record FavOption(FavoriteKind Kind, string Id, string Name, int Upcoming, bool On);

public class SettingsModel(TrybeAccessFactory trybeFactory, ScheduleCache schedule, UserStore store, ILogger<SettingsModel> log) : PageModel
{
    TrybeAccess Trybe => field ??= trybeFactory.For(User.UserId());

    public UserRecord Me { get; private set; } = null!;
    public List<FavOption> ClassTypes { get; private set; } = [];
    public List<FavOption> Instructors { get; private set; } = [];
    public string? Error { get; private set; }

    public async Task OnGetAsync()
    {
        Me = await Trybe.GetUserAsync();
        var favorites = await Trybe.GetFavoritesAsync();
        bool IsOn(FavoriteKind k, string id) => favorites.Any(f => f.Kind == k && f.RefId == id);

        List<Session> sessions;
        try
        {
            sessions = await Trybe.GetScheduleAsync(schedule);
        }
        catch (Exception e) when (e is TrybeException or HttpRequestException or TaskCanceledException)
        {
            log.LogWarning(e, "Loading the schedule for favourites failed");
            Error = "Couldn't load the schedule, so only your current favourites are shown.";
            sessions = [];
        }

        ClassTypes = sessions.GroupBy(s => s.SessionType.Id)
            .Select(g => new FavOption(FavoriteKind.ClassType, g.Key, Fmt.ClassName(g.First().SessionType.Name), g.Count(), IsOn(FavoriteKind.ClassType, g.Key)))
            .Concat(MissingFavorites(favorites, FavoriteKind.ClassType, sessions.Select(s => s.SessionType.Id)))
            .OrderBy(o => o.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        Instructors = sessions.Where(s => s.Practitioner != null).GroupBy(s => s.Practitioner!.Id)
            .Select(g => new FavOption(FavoriteKind.Instructor, g.Key, g.First().Practitioner!.Name, g.Count(), IsOn(FavoriteKind.Instructor, g.Key)))
            .Concat(MissingFavorites(favorites, FavoriteKind.Instructor, sessions.Select(s => s.Practitioner?.Id ?? "")))
            .OrderBy(o => o.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>Favourites with nothing on the schedule right now still show, so they can be removed.</summary>
    static IEnumerable<FavOption> MissingFavorites(List<Favorite> favorites, FavoriteKind kind, IEnumerable<string> present)
    {
        var set = present.ToHashSet();
        return favorites.Where(f => f.Kind == kind && !set.Contains(f.RefId)).Select(f => new FavOption(kind, f.RefId, f.Name, 0, true));
    }

    public async Task<IActionResult> OnPostToggleAsync(FavoriteKind kind, string id, string name, int upcoming)
    {
        var on = await store.ToggleFavoriteAsync(User.UserId(), kind, id, name);
        return Partial("_FavToggle", new FavOption(kind, id, name, upcoming, on));
    }

    public async Task<IActionResult> OnPostFavoritesOnlyAsync(bool value)
    {
        await store.SetFavoritesOnlyAsync(User.UserId(), value);
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostForgetPasswordAsync()
    {
        await store.ForgetPasswordAsync(User.UserId());
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostSignOutAsync()
    {
        await Trybe.SignOutAsync();
        await HttpContext.SignOutAsync();
        return Redirect("/login");
    }
}
