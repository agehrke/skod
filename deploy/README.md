# Deploying to the VPS behind Caddy

```
internet ──443──> Caddy (TLS, certificates) ──http──> 127.0.0.1:5180 Skod.Web (systemd, DynamicUser)
                                                             └─ /var/lib/skod  (SQLite + keys)
```
The app is published framework-dependent, so the server needs the **ASP.NET Core 10 runtime** (`dotnet --list-runtimes` should show `Microsoft.AspNetCore.App 10.x`), with `dotnet` at `/usr/bin/dotnet` (the path in `skod.service`). These steps were written for Debian/Ubuntu.

| | |
|---|---|
| Server | `SKOD_DEPLOY_HOST` environment variable, e.g. `you@your-vps.example.com` (an SSH user with sudo) |
| App | `SKOD_DEPLOY_PATH` environment variable, e.g. `/opt/skod`; previous version in `<path>.old`. Files are owned by the SSH user and read-only to the service |
| Data | `/var/lib/skod` (a symlink to `/var/lib/private/skod`) |
| Caddy site | `/etc/caddy/sites/skodsborg.caddy` |
| Service | `skod` (`/etc/systemd/system/skod.service`) |

## One-time setup
1. **DNS:** point an A/AAAA record for your domain at the VPS, and put that domain in `skodsborg.caddy` (it has the author's).
2. **Packages:**
   ```
   sudo apt install -y caddy libicu-dev tzdata curl sqlite3
   ```
   - .NET needs ICU for culture and accent-insensitive search. `libicu-dev` installs the right `libicuNN` for your release.
   - `tzdata` provides the Europe/Copenhagen time zone.
3. **Caddy** must load the sites directory: `/etc/caddy/Caddyfile` needs an `import sites/*` line.
4. **Firewall:** allow only 22, 80 and 443 (for example `sudo ufw allow OpenSSH && sudo ufw allow 80,443/tcp && sudo ufw enable`). Port 5180 only listens on loopback anyway.

The first deploy does everything else: it installs and enables the systemd unit. There's no service account to create; the unit uses `DynamicUser=yes`, so systemd runs the app as a temporary unprivileged user it creates on each start. That user can write only to `/var/lib/skod`.

## Each release (from your machine, PowerShell)
```
./build.ps1                          # tests, then publishes to dist/skodsborg
deploy/deploy.ps1 dist/skodsborg     # installs that folder on the VPS
```
- `deploy.ps1` needs `SKOD_DEPLOY_HOST` (SSH target, e.g. `you@your-vps.example.com`) and `SKOD_DEPLOY_PATH` (e.g. `/opt/skod`),
  either as environment variables or as lines in the repo's git-ignored `.env`:
  ```
  SKOD_DEPLOY_HOST=you@your-vps.example.com
  SKOD_DEPLOY_PATH=/opt/skod
  ```
  Environment variables win over `.env`. Only these two keys are read from it.
- `build.ps1` options: `-Output <folder>`, `-SkipTests`. The build targets `linux-x64` (only that platform's native SQLite library is included); for an ARM server, change `--runtime` in `build.ps1` to `linux-arm64`.
- `deploy.ps1` uploads the build together with `install.sh`, `skod.service` and `skodsborg.caddy`, then runs `install.sh` over `ssh -t` so sudo can prompt for your password. `install.sh`:
  - unpacks the build into `SKOD_DEPLOY_PATH`, moving the current version to `<path>.old`;
  - updates the systemd unit if it changed;
  - restarts the service and checks it responds;
  - if the Caddy site file changed, installs it, runs `caddy validate` and reloads Caddy. If validation fails it puts the previous file back.

## Operations
- **Logs:** `journalctl -u skod -f`. What's in them:
  - Failures: unhandled errors (with stack trace), failed or timed-out calls to skodsborg.try.be, and failed
    schedule loads, bookings and cancellations. Successful requests aren't logged.
  - Sign-ins, rejected and throttled sign-ins, silent re-logins, sign-outs, bookings and cancellations. Emails appear only as
    `email:<10 hex>`, a keyed hash (key in `/var/lib/skod/log.key`), so repeated attempts can be correlated without the address.
  - `Scrape problem: ...` warnings when a Trybe page or response doesn't have the shape the app expects, i.e. the site has
    probably changed. Check these first when something looks wrong.
  - A `Stats:` line at startup and every 24 hours.

  Useful filters: `journalctl -u skod -p warning` (warnings and errors only), `journalctl -u skod --since today | grep "Scrape problem"`,
  `journalctl -u skod | grep Stats: | tail -1`.
- **Stats on demand:** `sudo sqlite3 -readonly /var/lib/skod/skod.db < /opt/skod/stats.sql` (use your `SKOD_DEPLOY_PATH`) (users, activity, events per week, popular favourites).
- **Status/restart:** `systemctl status skod`, `sudo systemctl restart skod`
- **Roll back:**
  ```
  sudo rm -rf /opt/skod && sudo mv /opt/skod.old /opt/skod && sudo systemctl restart skod   # with your SKOD_DEPLOY_PATH
  ```
- **Back up** `/var/lib/skod` (`skod.db*` and `keys/`):
  - Losing the keys signs everyone out.
  - Losing the database loses everyone's favourites.
  - To copy the database safely while the app runs: `sudo sqlite3 /var/lib/skod/skod.db ".backup /root/skod-backup.db"`.
- **At-rest encryption:** the Data Protection keys under `/var/lib/skod/keys` are not encrypted at rest (the app logs a warning about this). Only root and the running service can read them (`/var/lib/private` is mode 0700). That's the main thing protecting stored sessions and passwords, so keep the VPS itself locked down.
