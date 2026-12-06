# OrbitMesh Server in a container

The image `orbitmesh/server` runs the OrbitMesh Server on any machine that has Docker: a PC, a NAS, a small server. It holds
the application and the Console; everything the Server writes lives in one folder you keep (`./state`), so replacing the image
never changes the installation.

An **Edge** is not in a container here: it stays where the devices are (a Raspberry Pi, for instance) and only needs the new
address of the Server.

| File | What |
| --- | --- |
| `Dockerfile.server` | Builds the image (the Server and the Console, on `aspnet:10.0`, as a non-root user) |
| `Dockerfile.server.dockerignore` | Keeps the credentials, keys and data of a working copy out of the image |
| `appsettings.container.json` | The starter configuration a fresh `./state` gets |
| `docker-entrypoint.sh`, `healthcheck.sh` | Prepares the folder on first start; the container health check |
| `compose.yml`, `.env.example` | Runs it |

## Run it

From this folder, on the machine that will host the Server:

```bash
cp .env.example .env            # set ORBITMESH_PUBLIC_URL (see below) and ORBITMESH_KIOSK_DIR
mkdir state && sudo chown 1654:1654 state     # the container runs as uid 1654, not root
docker compose up -d --build
docker compose logs -f orbitmesh-server
```

`--build` builds from this repository (so the machine needs a clone of it). To build once and run elsewhere:

```bash
docker build -f cicd/docker/Dockerfile.server -t orbitmesh/server:1.6.3 .                  # from the repository root
docker buildx build --platform linux/amd64,linux/arm64 -f cicd/docker/Dockerfile.server -t orbitmesh/server:1.6.3 .
```

A fresh `./state` gets a starter configuration with no account: open `http://<host>:8088/console-next/` and the Console offers to
create the administrator.

### The address (`ORBITMESH_PUBLIC_URL`)

Tokens and device-pairing codes are tied to the address the Server is reached at. Set `ORBITMESH_PUBLIC_URL` to the address the
screens, the Console and the Edges really use, **with a trailing slash** (`http://192.168.1.60:8088/`), and use that same address
everywhere. Without it a code asked for at `http://localhost:8088` is refused when approved at `http://192.168.1.60:8088`.

The Server speaks plain HTTP, as it always did. On a LAN that is fine; if it is reachable from elsewhere, put a reverse proxy with
TLS in front of it and list that proxy in `OrbitMesh:TrustedProxies` (and use the `https://` address as `ORBITMESH_PUBLIC_URL`).

## What is in `./state`

| Path | What | Back it up? |
| --- | --- | --- |
| `appsettings.json` (+ `.bak`) | Edges, credentials, clients, file servers, settings - edited by the Console | **Yes** |
| `keys/` | The key that encrypts the credentials in `appsettings.json` | **Yes - with `appsettings.json`: the one is useless without the other** |
| `data/` | Token signing keys and the token database (pairings) | Optional: losing it only makes everyone ask for new tokens |
| `packages/` | The package archives Edges download | Optional (re-uploadable) |
| `Logs/` | Server and audit logs (also on the container's standard output) | As you wish |

The container's own filesystem is read-only, all capabilities are dropped, and nothing but `./state` is writable.

## Moving an installation from another machine (the Raspberry Pi)

1. **On the new machine** run the steps above once, so that `./state` exists, then `docker compose down`.
2. **Copy from the old Server's folder** (`/opt/orbitmesh/server` on a Raspberry Pi installed with `install.sh`) into `./state`:
   `appsettings.json`, `keys/`, `data/`, `packages/`. Then `sudo chown -R 1654:1654 state`.
   Copy `appsettings.json` **and** `keys/` together, or every access key in it becomes unreadable.
3. **Edit `./state/appsettings.json`** (the paths below are the ones inside the container):
   - `OrbitMesh.fileServers`: set the Console's `physicalPath` to `/app/sites/console` and `updateProjectSlug` to `null`. For the kiosk
     (`path` `/kiosk`) set `physicalPath` to `/app/sites/kiosk`.
   - `OrbitMesh.updateOptions.serverUrl`: empty. The Server is updated by replacing the image, not by updating itself.
   - `OrbitMesh.listenUrls`: `["http://+:8088"]`. Change the published port in `.env` instead.
   - `OrbitMesh.packagesRootDirectory`: leave `packages`.
4. **Put the kiosk page** (the folder with `index.html`, `app.js`, `auth.js`, `config.json`) on the new machine and point
   `ORBITMESH_KIOSK_DIR` at it. In its `config.json` set `serverUrl` to the new address (`ORBITMESH_PUBLIC_URL` without the trailing slash).
5. `docker compose up -d`, then check `docker compose ps` says `healthy` and open the Console at the new address.
6. **Point the clients at the new address:**
   - **Each Edge**: `Edge:OrbitMeshServerUri` in its `appsettings.json`, then restart it. It signs in again with its own key; nothing
     to approve.
   - **The kiosk's browser**: the address in its autostart (`~/.config/autostart/kiosk.desktop`) becomes
     `http://<new-host>:8088/kiosk/index.html`. A new address is a new browser origin, so the screen shows a pairing code once:
     approve it in the Console (Credentials > Authorize a device).
   - **The Console**: everyone signs in again (sessions and tokens were tied to the old address).
7. **Stop the old Server** so that nothing talks to it: `sudo systemctl disable --now orbitmesh-server`. Keep its folder until you
   are sure.

To go back, re-enable the old Server and set the addresses back; `./state` is a copy, the original is untouched.

## Notes

- Three `DataProtection` warnings at startup (ephemeral key repository) are expected: the Server persists the keys it needs itself
  (`keys/`, `data/`).
- "Unable to restore the TelemetryItems snapshot" on the very first start is expected: there is no snapshot yet.
- Update: `git pull`, then `docker compose up -d --build`. Your `./state` is not touched. Update the Server before the Console, as ever.
- The health check only asks whether the Server answers HTTP; it does not need credentials.
