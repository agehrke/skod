#!/usr/bin/env bash
# Runs on the VPS (uploaded and started by deploy.ps1). Usage: install.sh <absolute app dir, e.g. /opt/skod>
set -euo pipefail

APP="${1:?usage: install.sh <app dir>}"
# Guard the sudo rm -rf below and the substitution into skod.service.
if ! [[ "$APP" =~ ^(/[A-Za-z0-9._-]+)+$ ]]; then
  echo "App dir must be an absolute path of letters, digits, . _ - (got '$APP')." >&2
  exit 1
fi
STAGE="$(cd "$(dirname "$0")" && pwd)"
trap 'rm -rf "$STAGE"' EXIT

# The build is framework-dependent: check the runtime before touching anything.
if ! /usr/bin/dotnet --list-runtimes 2>/dev/null | grep -q '^Microsoft.AspNetCore.App 10\.'; then
  echo "The ASP.NET Core 10 runtime isn't available via /usr/bin/dotnet (see 'dotnet --list-runtimes')." >&2
  exit 1
fi

# App files: unpack next to the live version, then swap. They're owned by the deploying user;
# world-readable so the service (a DynamicUser that can't write there anyway) can load them.
sudo rm -rf "$APP.new"
sudo install -d -o "$(id -un)" -g "$(id -gn)" "$APP.new"
tar -xzf "$STAGE/app.tgz" -C "$APP.new" --no-same-owner --no-same-permissions
cp "$STAGE/stats.sql" "$APP.new/stats.sql"
chmod -R u=rwX,go=rX "$APP.new"

# systemd unit, with the app dir filled in.
sed "s|@APP_DIR@|$APP|g" "$STAGE/skod.service" > "$STAGE/skod.service.rendered"
if ! sudo cmp -s "$STAGE/skod.service.rendered" /etc/systemd/system/skod.service; then
  echo "Installing skod.service"
  sudo install -m 644 "$STAGE/skod.service.rendered" /etc/systemd/system/skod.service
  sudo systemctl daemon-reload
  sudo systemctl enable skod
fi

sudo rm -rf "$APP.old"
if [ -d "$APP" ]; then sudo mv "$APP" "$APP.old"; fi
sudo mv "$APP.new" "$APP"
sudo systemctl restart skod

ok=
for _ in $(seq 10); do
  sleep 1
  if curl -fsS -o /dev/null http://127.0.0.1:5180/login; then ok=1; break; fi
done
if [ -z "$ok" ]; then
  echo "skod failed to start; recent log:"
  sudo journalctl -u skod -n 30 --no-pager
  echo "Roll back with: sudo rm -rf $APP && sudo mv $APP.old $APP && sudo systemctl restart skod"
  exit 1
fi
echo "skod is up"

# Caddy site: install, validate, reload; put the old file back if the config doesn't validate.
SITE=/etc/caddy/sites/skodsborg.caddy
if ! sudo cmp -s "$STAGE/skodsborg.caddy" "$SITE"; then
  echo "Installing $SITE"
  if [ -f "$SITE" ]; then sudo cp "$SITE" "$SITE.bak"; fi
  sudo install -D -m 644 "$STAGE/skodsborg.caddy" "$SITE"
  if sudo caddy validate --config /etc/caddy/Caddyfile --adapter caddyfile >/dev/null; then
    sudo systemctl reload caddy
    sudo rm -f "$SITE.bak"
  else
    echo "Caddy config doesn't validate; restoring the previous site file"
    sudo caddy validate --config /etc/caddy/Caddyfile --adapter caddyfile || true
    if [ -f "$SITE.bak" ]; then sudo mv "$SITE.bak" "$SITE"; else sudo rm -f "$SITE"; fi
    exit 1
  fi
fi
