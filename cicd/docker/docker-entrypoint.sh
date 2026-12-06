#!/bin/sh
# Prepares the volume on first start, then runs the Server.
set -eu

STATE=/srv/orbitmesh
mkdir -p "$STATE/data" "$STATE/keys" "$STATE/packages" "$STATE/Logs" "$STATE/sites"

# A fresh volume gets a starter configuration (no account: the Console offers to create the administrator on first access).
# An existing one - for instance brought from another machine - is never touched.
if [ ! -f "$STATE/appsettings.json" ]; then
    cp /app/appsettings.container.json "$STATE/appsettings.json"
    echo "Created $STATE/appsettings.json from the starter configuration."
fi

exec "$@"
