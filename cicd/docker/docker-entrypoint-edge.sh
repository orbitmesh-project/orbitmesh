#!/bin/sh
# Prepares the volume on first start, then runs the Edge.
set -eu

STATE=/srv/orbitmesh-edge
mkdir -p "$STATE/Packages" "$STATE/Logs"

# A fresh volume gets a starter configuration. An existing one is never touched.
if [ ! -f "$STATE/appsettings.json" ]; then
    cp /app/appsettings.container.json "$STATE/appsettings.json"
    echo "Created $STATE/appsettings.json from the starter configuration."
fi

exec "$@"
