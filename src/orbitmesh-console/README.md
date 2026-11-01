# OrbitMesh Console

The admin web UI: edges, packages, credentials, telemetry, logs, variables.

Vanilla Vue 3 (via CDN, no build step) + hand-written SignalR wrappers (`Scripts/signalr-client.js`).
Served by the Server itself as a static site (`FileServers` in `appsettings.json`), not a separate
process.

## Running it

Nothing to build - point the Server's `fileServers` entry at this folder and it's served. See
[Quick install](https://orbitmesh.org/guide/installation/).

## Signing in

The Console never asks for a password: it sends the browser to the Server's own sign-in page (the local account, and single
sign-on if configured) and comes back with a short access token - the standard authorization-code flow with PKCE
(`Scripts/oidc.js`, using `oidc-client-ts`, vendored in `Libs/`). The token lives in the page's memory only, so a reload makes the
same trip again, which the Server answers at once while its own sign-in is valid.

Served by the Server (the usual case), there is nothing to configure. To host the Console elsewhere, put a `config.json` next to
`index.html` and list the Console's address on the Server:

```json
{ "serverUri": "https://orbitmesh.example.com" }
```

```json
"OrbitMesh": {
  "allowedOrigins": [ "https://console.example.com" ],
  "auth": { "oauth": { "consoleRedirectUris": [ "https://console.example.com/signin-callback" ] } }
}
```

(The callback is `<where the Console is served>/signin-callback`; a Console served by the Server itself is recognized without an entry.)

## Releasing

Version tracked in `VERSION`, bumped and packaged by `cicd/release-static-site.ps1`. See
[cicd/README.md](../../cicd/README.md).
