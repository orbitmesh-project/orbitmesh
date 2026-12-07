# OrbitMesh in containers

Two images, each with its own compose file:

- `orbitmesh/server` runs the **Server** on any machine that has Docker: a PC, a NAS, a small server. It holds the application and
  the Console; everything the Server writes lives in one folder you keep (`./state`), so replacing the image never changes the
  installation. (`compose.yml`)
- `orbitmesh/edge` runs an **Edge**, and with it the packages it is given, next to the devices or services they talk to. Its state
  (configuration, identity key, packages) lives in `./state-edge`. (`compose.edge.yml`) An Edge does not have to be in a container:
  one that runs as a service (a Raspberry Pi installed with `install.sh`) only needs the new address of the Server.

Both are published to the GitHub Container Registry for `linux/amd64`, `linux/arm64` and `linux/arm/v7`, by
`.github/workflows/publish-orbitmesh-docker.yml`, on the `server-v*` and `edge-v*` tags:

```bash
docker pull ghcr.io/orbitmesh-project/orbitmesh/server:1.6.4
docker pull ghcr.io/orbitmesh-project/orbitmesh/edge:1.2.1
```

There is no `latest` tag: a deployment names the version it runs. To run a published image instead of building it, set
`ORBITMESH_SERVER_IMAGE` / `ORBITMESH_EDGE_IMAGE` in `.env` to that name and use `docker compose pull && docker compose up -d`.

| File | What |
| --- | --- |
| `Dockerfile.server`, `Dockerfile.edge` | Build the images (on `aspnet:10.0`, as a non-root user; the Server image also holds the Console) |
| `Dockerfile.*.dockerignore` | Keep the credentials, keys and data of a working copy out of the images |
| `appsettings.container.json`, `appsettings.edge.container.json` | The starter configuration a fresh `./state` / `./state-edge` gets |
| `docker-entrypoint.sh`, `docker-entrypoint-edge.sh`, `healthcheck.sh` | Prepare the folder on first start; the Server's health check |
| `compose.yml`, `compose.edge.yml`, `.env.example` | Run them |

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
docker build -f cicd/docker/Dockerfile.server -t orbitmesh/server:1.6.4 .                  # from the repository root
docker buildx build --platform linux/amd64,linux/arm64 -f cicd/docker/Dockerfile.server -t orbitmesh/server:1.6.4 .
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

## An Edge in a container

```bash
# in .env: ORBITMESH_SERVER_URL=http://192.168.1.60:8088   ORBITMESH_EDGE_NAME=edge-nas
mkdir state-edge && sudo chown 1654:1654 state-edge
docker compose -f compose.edge.yml up -d --build
docker compose -f compose.edge.yml logs -f
```

On first start the Edge creates its key pair in `./state-edge` (`edge-key.pem`: that is its identity, back it up) and asks the Server
to approve it. Approve it in the Console (Edges); the Edge then exits and the container runtime restarts it, which is why the compose
file says `restart: unless-stopped` - keep a restart policy on it. It reconnects under the approved name, which it keeps in
`./state-edge/appsettings.json`, and downloads and runs its packages from there.

- The packages run as processes inside the Edge's container. One that finds devices by broadcast on the local network (a smart
  plug, a TV) cannot do it from a container's own network: uncomment `network_mode: host` in `compose.edge.yml`.
- A package that needs raw network access (a ping, for example) needs capabilities the compose file drops: add them back
  (`cap_add: [NET_RAW]`) for that Edge only.
- An Edge in a container proves itself with a key pair, so its packages must be built against `OrbitMesh.Common` **1.3.0 or later**
  (older ones do not read the access token the Edge gives them: they connect with no credential and the Server answers 403, in a
  loop). Packages from `orbitmesh-packages` are, from the versions that follow 1.1.x.
- Like the Server, the Edge is updated by replacing its image: the starter configuration turns its self-update off.
