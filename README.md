# skod

Book classes at Kurhotel Skodsborg (skodsborg.try.be) without fighting the website. There's a phone-friendly web app and a command-line tool. [API.md](API.md) describes how the site works under the hood.

> [!WARNING]
> **Unofficial.** This project is not affiliated with, endorsed by or supported by Kurhotel Skodsborg or Trybe.
> It has no API agreement: it signs in to skodsborg.try.be as you and uses the website the way a browser would.
> That means:
> - it can break whenever they change their site;
> - automated access may not be allowed by their terms of service, so check them and use it at your own risk;
> - bookings and cancellations it makes are real, so check your bookings on the official site if anything looks off.
>
> If you host the web app for others, you hold their Skodsborg sessions (and, if they tick "Keep me signed in",
> their passwords), encrypted on your server. Only do that for people who trust you with that.
>
> Provided as is, without warranty; see [LICENSE](LICENSE) (MIT).

<p>
  <a href="screenshots/schedule.png"><img src="screenshots/schedule.png" width="200" alt="Schedule for today with places left and Book and Waitlist buttons"></a>
  <a href="screenshots/schedule-favourites.png"><img src="screenshots/schedule-favourites.png" width="200" alt="Schedule filtered to favourite classes"></a>
  <a href="screenshots/bookings.png"><img src="screenshots/bookings.png" width="200" alt="Upcoming bookings with Cancel and Leave waitlist buttons"></a>
  <a href="screenshots/favourites.png"><img src="screenshots/favourites.png" width="200" alt="Favourites: star class types and instructors"></a>
</p>

# Code 

```
src/Skod.Core          Trybe client, HTML scraping, models (shared)
src/Skod.Web           ASP.NET Core Razor Pages + htmx web app (PWA)
src/Skod               CLI
tests/Skod.Core.Tests  scraper/date parsing tests against sanitized real pages
```
Requires the .NET 10 SDK. Run the tests with `dotnet test`.

## Web app
```
dotnet run --project src/Skod.Web     # https://localhost:7180
```
- Sign in with your Skodsborg email and password. Each person uses their own account.
- **Schedule:** 21 days ahead, with places left, your bookings marked, search, and ★ Favourites and Free spots filters. Booking and joining a waitlist take two taps and ask for confirmation.
- **Bookings:** upcoming and previous bookings, with cancel or leave-waitlist buttons and duplicates flagged.
- **Favourites:** star class types and instructors, and optionally show only favourites by default.
- **Profile:** your name, email and phone from Skodsborg, read-only and never stored by the app (edit them on the official site), plus sign out.
- **Add to the home screen** (Safari → Share → Add to Home Screen) and it opens full-screen like an app.

### How sign-in works
- The server logs in to skodsborg.try.be on the user's behalf and keeps that site's session cookies encrypted (ASP.NET Data Protection) in SQLite. The browser only gets the app's own cookie.
- **Keep me signed in** (optional) also stores the password encrypted, so the server can log in again silently when the Trybe session expires after about 2 hours of inactivity. Without it, the user is asked to sign in again. Users can remove a stored password under Profile. **Sign out** (also under Profile) logs out of the site and deletes the stored session and password; favourites are kept.
- Login attempts are rate-limited per IP and per email. Every POST is protected against CSRF.

### Configuration (`appsettings.json` or environment variables such as `Skod__DataDir`)
| Key | Default | |
|---|---|---|
| `Skod:DataDir` | `App_Data` | SQLite database and Data Protection keys. **Back this up.** If the keys are lost, everyone has to sign in again. |
| `Skod:BehindProxy` | `false` | Set to `true` when TLS ends at a reverse proxy, so the scheme and client IP are correct. |

The app listens on whatever `ASPNETCORE_URLS` says. In production that's `http://127.0.0.1:5180`, behind Caddy. See [deploy/README.md](deploy/README.md) for the VPS setup (systemd + Caddy). Releases are `./build.ps1` followed by `deploy/deploy.ps1 dist/skodsborg`, with the server in `SKOD_DEPLOY_HOST` and `SKOD_DEPLOY_PATH` (environment variables or `.env`).

## CLI
Put your login in `.env` in this folder, or in environment variables:
```
TRYBE_EMAIL=you@example.com
TRYBE_PASSWORD=...
```
Build it with `dotnet build src/Skod`, or publish a single exe for your PATH:
```
dotnet publish src/Skod -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist
```
The published exe won't find this folder's `.env`, so set the environment variables instead.

```
skod list                     # the next 7 days
skod list tue cross           # Tuesday, classes or instructors matching "cross"
skod list --days 14 --free    # only classes with free spots
skod book tue 7 cross         # book (joins the waitlist if the class is full)
skod book 087876              # book by the id shown in 'list'
skod bookings                 # upcoming bookings, with duplicates flagged
skod cancel 0089db            # cancel by the id shown in 'bookings'
skod whoami | logout | help
```
Booking and cancelling ask for confirmation. Pass `-y` to skip it. `-v` logs the HTTP requests.
