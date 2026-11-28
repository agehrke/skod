using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Skod.Web.Data;
using Skod.Web.Services;

namespace Skod.Web.Pages;

/// <summary>Read-only view of the user's Skodsborg profile (edit it on the official site), plus sign-out.</summary>
public class ProfileModel(TrybeAccessFactory trybeFactory, UserStore store, ILogger<ProfileModel> log) : PageModel
{
    TrybeAccess Trybe => field ??= trybeFactory.For(User.UserId());

    public Me? Profile { get; private set; }
    public bool KeepsSignedIn { get; private set; }
    public string? Error { get; private set; }

    public async Task OnGetAsync()
    {
        KeepsSignedIn = (await Trybe.GetUserAsync()).KeepsSignedIn;
        try
        {
            Profile = await Trybe.GetProfileAsync();
        }
        catch (Exception e) when (e is TrybeException or HttpRequestException or TaskCanceledException)
        {
            log.LogWarning(e, "Loading the profile failed");
            Error = "Couldn't load your profile from Skodsborg. Try again in a moment.";
        }
    }

    public async Task<IActionResult> OnPostForgetPasswordAsync()
    {
        await store.ForgetPasswordAsync(User.UserId());
        return RedirectToPage();
    }

    /// <summary>
    /// Logs out of Skodsborg, deletes the stored Trybe cookies and password, drops the app's cookie and asks the
    /// browser to clear every cookie for this site. Favourites are kept for the next sign-in.
    /// </summary>
    public async Task<IActionResult> OnPostSignOutAsync()
    {
        await Trybe.SignOutAsync();
        await HttpContext.SignOutAsync();
        Response.Headers["Clear-Site-Data"] = "\"cookies\"";
        return Redirect("/login");
    }
}
