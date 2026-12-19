# Changelog - OrbitMesh Console

Format: [Keep a Changelog](https://keepachangelog.com/). Versions match the `VERSION` file at
the root of this project, bumped by `cicd/release-static-site.ps1`.

## [Unreleased]

## [1.6.0] - 2026-12-19

### Changed

- **Keyboard and screen readers.** The **Fleet** and **Administration** menus are now buttons that open with Enter, Space or
  the Down arrow (Up/Down move between the links, Escape closes them), instead of popups that only opened on mouse hover - so
  Edges, Packages, Credentials and the rest can be reached without a mouse or on a touch screen. Dialogs now take focus when they
  open, keep Tab inside, close with Escape and give focus back to the button that opened them. Icon buttons have a spoken name, the
  emoji icons are now SVG, notifications are announced by screen readers, and there is a "Skip to main content" link.
- Every control now shows the same solid focus ring, including the buttons of the component-updates panel. Animations are skipped
  when the system asks for reduced motion.
- **Readability of the light theme.** The green, amber, red and blue of badges, buttons, links and error text are darker, so their
  text now reaches the 4.5:1 contrast of WCAG AA (it was between 2.8 and 4.5). Buttons, fields and drop-downs have a more visible
  outline, in both themes, and placeholders are no longer a washed-out gray.
- **Row actions are easier to pick.** On the Edges and Packages pages, each row shows the action you most likely want as a button
  (**Manage**, and **Start** or **Stop** depending on the package's state) and puts the rest behind a **⋯** menu: Restart, Check for
  update and Remove edge; Reload and Remove package. The menu works with the arrow keys, Escape closes it. The main call to action of a
  form or page (Add, Approve, Deploy a package, Save) is now the one highlighted button.
- **Confirmations say what they will do.** The dialog is titled after the action ("Remove edge", "Rotate token", "Install package") and
  its button carries the verb ("Remove", "Restart", "Install") instead of a bare "Confirm". Only destructive actions are red: restarting
  an edge or installing a package no longer looks like a deletion. Purging the telemetry of one package now asks first, and **Copy value**
  says whether it worked.
- **Forms tell you what is missing next to the field.** Adding an edge, approving a pending edge and the Deploy a package dialog show a
  visible label for each field and, when something is missing or invalid, a message under that field (it stays until fixed, unlike a
  notification), with focus on the first one. Filters and the other unlabeled fields have a name for screen readers.
- **Not by color alone.** Each line of the Console log and of the Home page's recent errors starts with its level (DEBUG, INFO,
  WARN, ERROR, FATAL), and the "Packages needing attention" and "Updates available" cards carry a warning icon when they need a look.
- **The OrbitMesh logo** replaces the plain-text name in the header and above the sign-in form: white on the dark theme, navy on the
  light one. It ships inside the Console (no download from elsewhere), so it also shows on a LAN with no internet access.
- **The theme follows your system.** Until you pick one with the sun/moon button, the Console is light or dark like your operating
  system and switches with it (a night-time dark mode, for instance). Once you pick one, that choice is kept as before. It used to
  start dark whatever the system said.
- **Fields look the same on every page, and text follows one set of sizes.** Text fields, drop-downs and text areas share the same
  border, padding and height (the package settings and the rule editors were slightly tighter than the rest), and the small, regular
  and large text sizes are the same everywhere. Numbers in tables and cards line up in columns, and the page text has a little more
  line spacing.

### Fixed

- **The access key of an approved edge is shown in a dialog again.** The dialog that shows the key once, with "I've saved this value",
  was not being created on the Edges page, so the key appeared as plain text in the page, without its Close button.

## [1.5.2]

Needs Server 1.6.2 or later for the new list.

### Added

- **OAuth clients and paired screens** on the Credentials page, under "Authorize a device": each client of `Auth:OAuth:Clients` (how it
  signs in, its scopes, enabled or not) and, under a client that uses the device flow, each screen paired to it, with when it was paired,
  last renewed and until when it can renew itself. **End pairing** (with a confirmation) makes the screen ask to be paired again.

## [1.5.1]

### Changed

- Authorizing a device shows the Server's own reason when it refuses the code (an unknown or expired code, or a client that may not
  use the device flow) instead of always saying the code is not valid.

## [1.5.0]

Needs Server 1.6.0 or later (the authorization server and roles); an older Server only works with the previous Console.

### Added

- **A role picker** when creating or editing a credential (Viewer, Operator, Administrator, or Custom for a plain list of scopes),
  with the scope grid underneath: untick a scope to take it off the role, tick one to add it. The list shows the role and what was
  changed on top of it. Single-sign-on mappings pick a role the same way, instead of "Administrator / Read-only". Needs the
  Server that introduces roles.

### Changed

- **Signing in goes through the Server's own sign-in page** (standard authorization-code flow with PKCE, `oidc-client-ts` vendored
  under `Libs/`). The Console no longer shows a password form or holds a session cookie: it keeps a short access token and a
  rotating refresh token **in the page's memory only**, sends the token as `Authorization: Bearer` on REST and SignalR, renews it in
  the background and hands the new one to the open hub connections. A reload repeats the trip, which the Server answers at once
  while its own sign-in is valid. The very first administrator is still created from the Console's login page.
- A Console hosted apart from the Server: put `config.json` next to `index.html` (`{ "serverUri": "https://orbitmesh.example.com" }`)
  and list its address in the Server's `AllowedOrigins` and `Auth:OAuth:ConsoleRedirectUris`.
- Signing out also ends the access token on the Server.

### Added

- **Authorize a device** on the Credentials page: type the code a kiosk shows to approve it (device authorization flow).
- The pending Edges list marks an Edge that enrolled with a public key, and approving it no longer shows an access key to copy
  (there is none).

## [1.4.0]

Needs a Server with API tokens (see the Server changelog); the rest of the Console is unchanged.

### Added

- **API tokens** on the Credentials page: a third kind, *API token*, next to Machine and Human. Name, optional
  expiry in days and scopes (never the Edge/package connection ones); the Server generates the token and the
  Console shows it once, with a copy button and the usual "I've saved this value" check. In the list a token
  shows its public id (`omk_<id>_…`) and when it expires or expired; **Manage** edits its scopes and expiry and has
  a **Rotate** button (with confirmation) that shows the new token once.

## [1.3.2]

Update the Server first: only Server 1.3.2 lets an Administrator account map a group to "all scopes".

### Fixed

- Being **refused** an action no longer signs you out. The Server answers 403 both to someone with no session
  and to a signed-in person who isn't allowed to do something (a scope they lack, a configuration change that
  would hand out scopes they don't hold themselves), and the Console took every 403 for an expired session. It
  now asks the Server whether the session still exists, signs out only if it doesn't, and shows the refusal's
  reason on the page.

### Changed

- Single sign-on role mappings no longer offer `edge:connect` / `package:connect` (Machine-credential scopes),
  and "Administrator" now reads "all scopes" - what an Administrator account really holds.

## [1.3.1]

Works with Server 1.3.0, but update the Server first: only 1.3.1 also refuses, on its side, to turn local
sign-in off while single sign-on isn't complete.

### Added

- **Administration → Single sign-on** page to set the provider up without editing `appsettings.json`:
  authority, client ID and secret (masked), button label, claims, role mappings (administrator, read-only
  or a custom list of scopes per provider group), session durations and local sign-in. It shows the redirect
  URI to register at the provider, and refuses to turn local sign-in off while single sign-on isn't complete.
  Needs `configuration:read` / `configuration:write`.

### Changed

- The "Sign in with <provider>" button now sits under the password form (separated by "or", as a secondary
  button) instead of above it, and reads "Sign in with SSO" when the provider has no name configured.

## [1.3.0]

### Changed

- **Sign-in goes through the Server's session** (Server 1.3.0): the password is sent to `POST rest/auth/login`
  and the Server answers with an `HttpOnly` session cookie. The Console no longer derives a key from the
  password, no longer keeps a username/key cookie, and no longer sends an AccessKey with its REST calls or its
  SignalR connections (they ride on the cookie). A page reload asks the Server whether the session is still
  valid (`GET rest/auth/me`), and so does a once-a-minute check that also keeps an open Console from idling out.
- Setting a Human account's password (new account, reset) sends it as typed; the Server hashes it. Resetting
  your own password no longer logs you out - your other sessions are the ones that end.

### Added

- **Single sign-on**: when the Server has an OpenID Connect provider configured (e.g. Authelia), the sign-in
  page offers "Sign in with <provider>" next to the password
  form, and says why when the provider refused the user or the exchange failed. The password form is hidden
  if the Server turns local sign-in off.

### Fixed

- Telemetry items: the "Last update" column showed only a time of day, so an item last updated yesterday
  evening looked like it had just updated. It now adds the date when the update isn't from today, and the
  full date/time is in the cell's tooltip.

## [1.2.17]

### Security

- The session cookies are now `SameSite=Strict`, and `Secure` when the Console is served over HTTPS.

### Changed

- Secrets the Server masks (`********`: credential keys, tokens, API keys, secret variables, Password
  settings) round-trip through the raw configuration editor and the package settings editor: leaving the
  placeholder in place keeps the stored value.

## [1.2.16]

### Security

- Every value interpolated into a Management API path (`management-api.js`) is now URL-encoded. A
  pending Edge's InstanceId is self-declared by an unauthenticated caller; an id like
  `../../credentials/admin` was normalized by the browser into `DELETE /rest/management/credentials/admin`
  when an admin clicked Dismiss, sent with the admin's own AccessKey.

### Changed

- The pending-edges table shows each Edge's machine name and platform, and warns that every column is
  self-declared.

## [1.2.15]

### Changed

- The pending-edges "Access Key" reveal dialog no longer says the key was pushed to the edge
  automatically - the server's approval flow no longer pushes it over a live connection at all, the
  edge now picks it up on its own next status poll (see OrbitMesh.Server's changelog).

## [1.2.14]

### Fixed

- Every `data-table` (Package Repository, Credentials, Edges, Packages, Scheduled Tasks, Variables,
  Telemetry) shrank its one flexible column to near-zero on a narrow viewport instead of the table
  just staying readable - `width:100%` always shrinks a `table-layout:fixed` table to fit its
  container, squeezing whichever column has no explicit width until its text wraps a character or
  two per line (Package Repository, the widest table at ~1170px of fixed columns, hit this first).
  Each table is now wrapped in a horizontally-scrollable container, and `min-width:max-content` lets
  the table reach its natural width (the sum of its explicit column widths) before that scrolling
  kicks in - confirmed both ways: still `width:100%` when the viewport is wide enough, genuinely
  scrollable instead of squeezed when it isn't.

## [1.2.13]

### Changed

- The top nav bar now stays visible while scrolling a long page (`position: sticky`) instead of
  scrolling away with the content.

## [1.2.12]

### Added

- Browser tab favicon - the Console had none, falling back to the browser's generic blank-page icon.
  New `favicon.ico` (multi-size: 16-256px), a simple orbit-ring-and-nodes mark on a dark rounded
  square, matching the app's own dark theme.

## [1.2.11]

### Fixed

- The Messages page showed the package name instead of the handler's own name (e.g. "OnvifDoods"
  instead of "DetectNow") for any non-shared handler. `store.js` built its internal dictionary key by
  re-prefixing the package name onto `MessageKey`, which the Server already sends fully qualified
  (`"PackageName/key"`) - producing a double-qualified key ("PackageName/PackageName/key") that broke
  `key.split('/')[1]`'s assumption of exactly one slash. Now derives the displayed name from
  `MessageHandler.MessageKey` directly (`.split('/').pop()`), which is correct regardless of
  qualification. Invoking a handler was never affected - that path already used `MessageKey` directly.

## [1.2.10]

### Added

- New "Scheduled Tasks" page (Administration) - fires a message on a cron schedule as a chosen
  credential. Edge/Package/Message handler are picked from dropdowns backed by real connected
  packages and their actually-declared `[MessageHandler]`s (reusing `store.messageHandlers`, the
  same data the Messages page already shows) instead of free-typed names, and per-parameter inputs
  are generated from the handler's own declared parameters - both meant to rule out a typo'd
  key/parameter going unnoticed in an unattended, timer-triggered send. New "Schedules" scope
  category (`schedules:read`/`schedules:manage`) in the Credentials page's scope matrix. See
  OrbitMesh.Server 1.2.15's CHANGELOG.

## [1.2.9]

### Security

- CodeMirror (vendored, `Libs/codemirror/modes/`): fixed two regexes whose alternatives could
  re-partition the same input multiple ways, causing exponential backtracking (ReDoS) on
  pathological input - the async-arrow whitespace/comment skip and the TypeScript generic-call
  lookahead in `javascript.js`. Verified matching behavior is unchanged on normal input.
- CodeMirror (vendored): the XML/HTML comment tokenizer in `xml.js` only recognized `-->` as the
  end of a comment, not the `--!>` "bogus comment" form real browsers also terminate on - a
  highlighter/filter relying on the old regex could still think it was inside a comment for
  content the browser already treats as live markup.

## [1.2.8]

### Fixed

- Expired/invalidated session no longer leaves the console stuck on a "logged in" shell with no
  working data. `store.isLoggedIn` used to only change on an explicit login/logout - it never
  reacted to the AccessKey cookie actually expiring or the server rejecting it (401/403), and the
  router's login guard only re-checks on navigation, so a user sitting on a page with no route
  change never got bounced to `/login`. Now: any 401/403 from the Management API forces a logout +
  redirect, and a periodic check (every 15s, plus on tab focus) catches the cookie expiring outright.

## [1.2.7] - 2026-08-21

### Added

- Credentials page: two new scopes in the matrix - `edge:connect` (Edges category) and
  `package:connect` (Packages category), marked as being for an Edge's/Package's own credential
  rather than an admin account, see OrbitMesh.Server 1.2.12's CHANGELOG. No action needed for
  existing Edge/Package credentials - the Server grants these automatically.

## [1.2.6] - 2026-08-21

### Added

- Credentials page: new "Messages" scope category (`messages:execute`) in the scope matrix - now
  required server-side before a credential can send a message (Messages page, or a Consumer API
  caller), see OrbitMesh.Server 1.2.11's CHANGELOG. Grant it to any credential that needs to keep
  sending messages after updating.

## [1.2.5] - 2026-08-20

### Added

- Credentials page: a "Locked-out IPs" panel lists IPs currently blocked by the brute-force
  protection (`LoginAttemptLimiter`), with an "Unlock" button to clear one early instead of
  restarting the server - polled every 5s, same pattern as the Edges page's Pending edges panel.

## [1.2.4] - 2026-08-19

### Changed

- Nav menu regrouped into dropdowns: Edges/Packages/Variables under a new "Fleet" group,
  Repository/Credentials/Configuration under a new "Administration" group - flattens what had
  grown into 10 top-level links down to Home, Telemetry, Messages, Console log, Fleet,
  Administration. Both group labels are non-navigating hover triggers (pure CSS, no new state),
  so clicking behaves the same for every group; each stays highlighted while any of its
  sub-pages is the active route.

## [1.2.3] - 2026-08-18

### Added

- App-wide footer (connection info, Console/Server version, copyright), replacing the "Connected
  to..." line that used to live only on the Home page. The Console's own version now comes from
  `GET update/sites`'s `CurrentVersion` for the `orbitmesh-console` project - the Server already
  tracks what's actually deployed (`StaticSiteUpdater`'s marker file) - instead of a hand-maintained
  constant with no way to stay in sync with the real `VERSION` file bumped at release time.
- Removing a package now asks whether to also delete its dedicated credential (checked by default) -
  previously the credential was silently left behind, orphaned, after the package it belonged to
  was gone.
- The Packages page's Settings editor (Manage panel and deploy wizard) now validates every
  `JsonObject`/`XmlDocument` setting before saving - same idea as the Configuration page's
  client-side `JSON.parse` check, but per-setting and type-aware, with the same `{Variable}` →
  placeholder substitution the Server uses so a token reference isn't flagged as invalid.
- New "Variables" page: named values (optionally marked secret, encrypted at rest, hidden behind a
  "Reveal" button instead of shown in the list) any package's settings can reference by writing
  `{Name}` in a setting's value - including inside a JSON setting, so it works for a package like
  ForecastIO/OpenWeather that bundles coordinates inside a JSON blob, not just a package with flat
  top-level settings. Change a Variable once and every package referencing it picks it up on its own
  - the token stays as literal text in whatever the Console reads/writes, so editing and saving one
  package's settings can never detach it from the shared value. The Packages page's Settings editor
  shows the available variable names as one-click-to-copy tokens to paste into a value.
- "Pending edges" panel on the Edges page: shows Edge connections waiting for approval (declared
  name, source IP, first/last seen), polled every 5s. Approve creates a matching credential + edge
  entry; the Server also pushes the new key straight to the Edge automatically if it's still
  connected. The reveal-once dialog (same as Credentials) still shows the key either way - wording
  adapts depending on whether the push was attempted (`pushed` in the response) - as a manual-paste
  fallback in case the Edge wasn't still connected to receive it.

## [1.0.0] - 2026-08-13

Baseline - v1. Everything up to this point is considered the starting line, not individually
logged. Every change from here on gets an entry above.
