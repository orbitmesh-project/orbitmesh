# Changelog - OrbitMesh.Common

Format: [Keep a Changelog](https://keepachangelog.com/). Versions match `<Version>` in
`OrbitMesh.Common.csproj`, which is what gets published to
[nuget.org](https://www.nuget.org/packages/OrbitMesh.Common).

## [1.3.0]

### Added

- **Access tokens for packages.** An Edge that proves itself with a key pair starts a package with its token and refresh token
  in the `ORBITMESH_PACKAGE_TOKENS` environment variable (never on the command line) and an empty AccessKey argument.
  `PackageHost` renews the token itself (`PackageTokenClient`, the public client `orbitmesh-package`) and calls the
  hub's `Reauthenticate` at about half of its life, so the connection is never cut for it. Packages started with an AccessKey
  work as before.
- `AccessToken`, `AccessTokenSession`, `PackageTokenBundle`, `PackageTokenClient`, `OrbitMeshClientIds`, and the
  `HubConnectionTokenExtensions` (`KeepTokenFreshAsync`, `ReconnectWhenClosed`).
- `EnrollRequest.PublicKey` (optional, last parameter).

### Changed

- **`PackageHost` reconnects for as long as it runs.** SignalR's automatic reconnect only covers a connection that was cut;
  when the Server *closes* it (an access token that ended, an Edge removed from the configuration) the handler used to try
  once and then stay disconnected for good. It now retries forever, with a pause that grows to a minute, and subscribes again
  each time. A package whose refresh token is refused for good stops, so that its Edge starts it again with a new one.

## [1.2.7]

### Changed

- `PackageHost` reports a refused connection clearly. A Server (1.5.0 and later) refuses a caller it does not accept
  when the connection is negotiated - HTTP 403, or 429 while the address is locked out - instead of accepting it and
  closing it; the first connection now fails with "The OrbitMesh server refused the connection (HTTP 403). Check the
  edge name, the package name and the access key this package was started with." rather than a bare status error.

## [1.2.6]

### Security

- `ReleaseVerifier` (shared by the Server's and the Edge's self-update and the static-site updater) no
  longer treats an empty `UpdateOptions.PublicKeys` as "trust the connection": such an install now
  refuses to apply a release unless the new `UpdateOptions.AllowUnsignedReleases` is set. With keys
  configured it also requires the signed manifest's `version` to equal the announced version and to be
  newer than the running one, so a replayed older (validly signed) release is rejected. The method is
  now `Verify(stagedDir, updateOptions, expectedVersion, currentVersion)` (was
  `VerifyIfRequired(stagedDir, publicKeys)`).
- `ReleaseZipDownloader.DownloadToTempFileAsync` takes the update server URL and only sends the bearer
  token when the `zip_url` it was given is on that same scheme, host and port.

### Added

- `UpdateOptions.AllowUnsignedReleases` (default `false`).

## [1.2.5]

### Added

- `OrbitMeshHeaderNames.EnrollSecret` - header carrying the per-Edge poll secret on `rest/enroll`
  calls (the Server stores only its hash).
- `EnrollStatusResponse.EdgeName` - the name an admin approved a pending Edge under, which the Edge
  adopts together with its new AccessKey (the credential is bound to that name, not to the one the
  Edge declared).

### Changed

- `Microsoft.AspNetCore.SignalR.Client` and `Microsoft.Extensions.Http` bumped to 10.0.13.

## [1.2.4]

### Added

- `EnrollRequest`/`EnrollStatusResponse`/`EnrollmentStatus` - shared DTOs for the Edge's new REST
  enrollment flow (`rest/enroll` on OrbitMesh.Server, used by OrbitMesh.Edge when it can't connect
  over SignalR with a valid AccessKey yet). See OrbitMesh.Server's and OrbitMesh.Edge's own
  changelogs for the full story.

### Removed

- `EdgeClientMethodNames.EdgeApproved` - the SignalR push it named is gone now that an Edge picks up
  its approved AccessKey by polling `rest/enroll` instead (see above); nothing sends it anymore.

## [1.2.3]

### Fixed

- `RegisterMessageHandlers`'s dispatch error path built its `WriteError` message by concatenating a
  handler's own exception message directly into what became the composite format string - a handler
  exception containing literal `{`/`}` (e.g. an ffmpeg error like `"...not one of 40{0,1,3,4}..."`,
  hit by a real package) crashed `string.Format` itself with a secondary `FormatException`, replacing
  the actual error in the log with a confusing, unrelated stack trace. Now passes the message key and
  exception message as `{0}`/`{1}` arguments instead of folding them into the format string.

## [1.2.2] - 2026-08-21

### Fixed

- `PackageHost` never sent the `IsReconnection` header, so `OrbitMeshHub.OnConnectedAsync` treated
  every reconnect - including an ordinary transient network blip, not just a Server restart - as a
  brand new connection and purged the package's telemetry items. Subscribers would see values
  vanish for up to a full polling interval after any hiccup, with nothing actually wrong. Now set
  to `false` for the very first connect and flipped to `true` right after it succeeds, so every
  later negotiate (SignalR's own automatic reconnect, or the manual retry in `Closed`) correctly
  reports itself as a reconnection.

## [1.2.1] - 2026-08-19


### Changed

- `Microsoft.AspNetCore.SignalR.Client`/`Microsoft.Extensions.Http` bumped to 10.0.11.

## [1.2.0] - 2026-08-18

### Added

- `MessageHandlerAttribute.Shared` (and a `shared` parameter on `RegisterMessageHandler`/`SendMessage`)
  - by default, message keys are namespaced under the sending package's name (`{PackageName}/{key}`)
    to prevent cross-package handler collisions; `shared: true` opts a key out for genuinely
    cross-package conventions (e.g. the saga response key, correlated by SagaId, not package identity).
- `IndefiniteRetryPolicy` (`OrbitMeshHubConnectionExtensions`) - replaces the finite `[0,3,3,5,10]`s
  reconnect backoff (which gave up permanently after ~21s) with one that keeps retrying every 10s
  after the initial backoff, so a package survives a Server restart/reboot instead of dying for good.

### Fixed

- `PackageOutputPath` pointed one level too shallow (`local-nuget` inside the wrong repo folder
  entirely) - fixed to the actual shared feed both `nuget.config` files reference.
