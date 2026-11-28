using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Skod.Web.Data;
using Skod.Web.Services;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;

// Everything persistent (SQLite database + Data Protection keys) lives in one folder. Back it up; losing the keys
// only means everyone signs in again.
var dataDir = Path.GetFullPath(config["Skod:DataDir"] ?? "App_Data", builder.Environment.ContentRootPath);
Directory.CreateDirectory(dataDir);

// Under systemd (journald), log one line per entry with syslog severity prefixes.
if (Environment.GetEnvironmentVariable("INVOCATION_ID") is not null)
{
    builder.Logging.ClearProviders();
    builder.Logging.AddSystemdConsole();
}

builder.Services.AddDataProtection()
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(dataDir, "keys")))
    .SetApplicationName("skod");

builder.Services.AddSingleton(new UserStore($"Data Source={Path.Combine(dataDir, "skod.db")}"));
builder.Services.AddSingleton<CredentialProtector>();
builder.Services.AddSingleton<TrybeHttp>();
builder.Services.AddSingleton<ScheduleCache>();
builder.Services.AddSingleton<UserLocks>();
builder.Services.AddSingleton<LoginThrottle>();
builder.Services.AddSingleton(new EmailTagger(Path.Combine(dataDir, "log.key")));
builder.Services.AddHostedService<StatsLogger>();
builder.Services.AddMemoryCache();
// Every form in the app is a few hundred bytes; refuse anything big before it's parsed (Kestrel's default is 30 MB).
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = 64 * 1024);
builder.Services.AddSingleton<TrybeAccessFactory>();

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(o =>
    {
        o.LoginPath = "/login";
        o.Cookie.Name = "skod.auth";
        o.Cookie.HttpOnly = true;
        o.Cookie.SameSite = SameSiteMode.Lax;
        o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        o.ExpireTimeSpan = TimeSpan.FromDays(90);
        o.SlidingExpiration = true;
        o.Events.OnRedirectToLogin = ctx =>
        {
            if (ctx.Request.Headers.ContainsKey("HX-Request"))
            {
                ctx.Response.Headers["HX-Redirect"] = "/login";
                ctx.Response.StatusCode = StatusCodes.Status200OK;
            }
            else
            {
                ctx.Response.Redirect(ctx.RedirectUri);
            }
            return Task.CompletedTask;
        };
    });
builder.Services.AddAuthorization(o =>
    o.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
builder.Services.AddAntiforgery(o =>
{
    o.HeaderName = "RequestVerificationToken"; // htmx sends it via hx-headers on <body>
    o.Cookie.Name = "skod.af";
    o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
});
builder.Services.AddRazorPages(o =>
{
    o.Conventions.AllowAnonymousToPage("/Login");
    o.Conventions.AllowAnonymousToPage("/Error");
});

// Behind a reverse proxy (TLS terminated elsewhere) set Skod:BehindProxy=true so scheme and client IP are right.
// Forwarded headers are only trusted from loopback (the defaults), i.e. from Caddy on the same machine.
if (config.GetValue<bool>("Skod:BehindProxy"))
{
    builder.Services.Configure<ForwardedHeadersOptions>(o =>
        o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto);
}

var app = builder.Build();

app.Services.GetRequiredService<UserStore>().Initialize();

if (config.GetValue<bool>("Skod:BehindProxy")) app.UseForwardedHeaders();
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    app.UseHsts();
}

app.Use(async (ctx, next) =>
{
    var h = ctx.Response.Headers;
    h["X-Content-Type-Options"] = "nosniff";
    h["Referrer-Policy"] = "same-origin";
    h["Content-Security-Policy"] =
        "default-src 'self'; img-src 'self' data: https://cdn.try.be; style-src 'self'; script-src 'self'; " +
        "connect-src 'self'; frame-ancestors 'none'; base-uri 'self'; form-action 'self'";
    await next();
});

app.UseStaticFiles();
app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();

var authLog = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Skod.Auth");

// The Trybe session expired and can't be renewed silently: drop the app cookie and send the user to the login page.
app.Use(async (ctx, next) =>
{
    try
    {
        await next();
    }
    catch (NeedsLoginException e) when (!ctx.Response.HasStarted)
    {
        authLog.LogInformation("Sending {UserId} to the login page ({Reason})", ctx.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "-", e.Reason);
        await ctx.SignOutAsync();
        var url = $"/login?reason={Uri.EscapeDataString(e.Reason)}";
        if (ctx.Request.Headers.ContainsKey("HX-Request"))
        {
            ctx.Response.Clear();
            ctx.Response.Headers["HX-Redirect"] = url;
        }
        else
        {
            ctx.Response.Redirect(url);
        }
    }
});

app.MapRazorPages();
app.Run();
