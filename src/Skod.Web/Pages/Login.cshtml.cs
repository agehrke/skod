using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Skod.Web.Data;
using Skod.Web.Services;

namespace Skod.Web.Pages;

public class LoginModel(TrybeHttp http, UserStore store, CredentialProtector protector, LoginThrottle throttle,
    EmailTagger emails, ILogger<LoginModel> log)
    : PageModel
{
    [BindProperty, Required, EmailAddress, StringLength(254)] public string Email { get; set; } = "";
    [BindProperty, Required, StringLength(256)] public string Password { get; set; } = "";
    [BindProperty] public bool KeepSignedIn { get; set; }
    [BindProperty(SupportsGet = true)] public string? ReturnUrl { get; set; }
    [BindProperty(SupportsGet = true)] public string? Reason { get; set; }

    public string? Error { get; private set; }

    public string? Notice => Reason switch
    {
        "expired" => "Your Skodsborg session expired. Please sign in again.",
        "password" => "Couldn't sign you in automatically. Did your Skodsborg password change?",
        "signin" => "Please sign in again.",
        _ => null,
    };

    public IActionResult OnGet() =>
        User.Identity?.IsAuthenticated == true && Reason is null ? LocalRedirect(SafeReturnUrl) : Page();

    public async Task<IActionResult> OnPostAsync()
    {
        Email = Email.Trim();
        if (!ModelState.IsValid)
        {
            Error = "Enter your email and password.";
            return Page();
        }

        var ip = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        var emailTag = emails.Tag(Email);
        if (!throttle.TryAcquire(ip, Email))
        {
            log.LogWarning("Sign-in throttled for {Email} from {Ip}", emailTag, ip);
            Error = "Too many sign-in attempts. Wait a few minutes and try again.";
            return Page();
        }

        var session = new TrybeSession();
        var client = http.CreateClient(session);
        Me me;
        try
        {
            me = await client.LoginAsync(new Credentials(Email, Password));
        }
        catch (TrybeAuthException)
        {
            log.LogInformation("Sign-in rejected by Trybe (wrong email or password) for {Email}", emailTag);
            Error = "Wrong email or password. Use the same login as on skodsborg.try.be.";
            return Page();
        }
        catch (Exception e) when (e is TrybeException or HttpRequestException or TaskCanceledException)
        {
            log.LogWarning(e, "Sign-in failed for {Email}: Trybe unreachable or answered unexpectedly", emailTag);
            Error = "Couldn't reach Skodsborg's booking site. Try again in a moment.";
            return Page();
        }

        await store.UpsertOnLoginAsync(new UserRecord
        {
            Id = me.Id,
            Email = me.Email,
            FirstName = me.FirstName,
            LastName = me.LastName,
            FullName = me.FullName,
            ProtectedSession = protector.ProtectSession(session.Serialize()),
            ProtectedPassword = KeepSignedIn ? protector.ProtectPassword(Password) : null,
        });

        var identity = new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, me.Id),
                new Claim(ClaimTypes.Name, me.FullName),
                new Claim(ClaimTypes.Email, me.Email),
            ],
            CookieAuthenticationDefaults.AuthenticationScheme);
        await HttpContext.SignInAsync(new ClaimsPrincipal(identity), new AuthenticationProperties
        {
            IsPersistent = KeepSignedIn,
            AllowRefresh = true,
        });

        await store.AddEventAsync(me.Id, Events.Login);
        log.LogInformation("Signed in {UserId} ({Email}), keep signed in: {Keep}", me.Id, emailTag, KeepSignedIn);
        return LocalRedirect(SafeReturnUrl);
    }

    string SafeReturnUrl => Url.IsLocalUrl(ReturnUrl) ? ReturnUrl! : "/";
}
