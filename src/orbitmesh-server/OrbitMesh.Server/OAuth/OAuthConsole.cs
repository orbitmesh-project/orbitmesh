using System.Collections.Concurrent;
using Microsoft.Extensions.Options;
using OrbitMesh.Server.Configuration;

namespace OrbitMesh.Server.OAuth;

/// <summary>The addresses the Console may be sent back to after signing in, beyond those listed in <c>Auth:OAuth:ConsoleRedirectUris</c>:
/// the callback of a Console this very Server serves, learned the first time that Console asks (see
/// <see cref="OAuthRedirectRegistrationMiddleware"/>).</summary>
public sealed class OAuthConsoleRedirects
{
    private readonly ConcurrentDictionary<string, byte> registered = new(StringComparer.Ordinal);

    public IEnumerable<string> Registered => registered.Keys;

    public bool Add(string uri) => registered.TryAdd(uri, 0);
}

/// <summary>
/// A Console served by this Server (a <c>FileServers</c> entry with <c>IsSpa</c>) lives at an address the Server cannot know in
/// advance - the host name and port are whatever the browser used. The first time it sends someone to <c>/connect/authorize</c>, its
/// callback address is recorded for the Console client, provided it is exactly <c>{this host}{file server path}/signin-callback</c>:
/// nothing else is ever added this way, so a page of another origin cannot register itself. A Console hosted elsewhere is listed in
/// <c>Auth:OAuth:ConsoleRedirectUris</c> instead.
/// </summary>
public sealed class OAuthRedirectRegistrationMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, IOptionsMonitor<OrbitMeshOptions> options, OAuthConsoleRedirects redirects, OAuthClientSynchronizer synchronizer)
    {
        var config = options.CurrentValue;
        if (config.Auth.OAuth.Enable
            && context.Request.Path.Equals(OAuthSetup.AuthorizationEndpoint, StringComparison.OrdinalIgnoreCase)
            && context.Request.Query["redirect_uri"].ToString() is { Length: > 0 } redirectUri
            && !config.Auth.OAuth.ConsoleRedirectUris.Contains(redirectUri, StringComparer.Ordinal)
            && IsOwnConsoleCallback(redirectUri, context.Request, config)
            && redirects.Add(redirectUri))
        {
            await synchronizer.SyncAsync(context.RequestAborted);
        }
        await next(context);
    }

    public static bool IsOwnConsoleCallback(string value, HttpRequest request, OrbitMeshOptions config)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https")
            || uri.Fragment.Length > 0 || uri.Query.Length > 0 || uri.UserInfo.Length > 0
            || !string.Equals(uri.Authority, request.Host.Value, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        return config.FileServers.Any(fs =>
            fs.Enable && fs.IsSpa && uri.AbsolutePath.Equals(fs.Path.TrimEnd('/') + "/signin-callback", StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>
/// The Server's own sign-in page: where <c>/connect/authorize</c> sends a browser that is not signed in yet. It offers what
/// <c>rest/auth/config</c> says is enabled - the local account, and single sign-on through the identity provider - then
/// sends the browser back to the authorization request. The Console never sees a password; if the identity provider is down, the
/// local account on this same page is the way in.
/// </summary>
public static class OAuthLoginPage
{
    public const string Path = "/connect/login";

    private const string ContentSecurityPolicy =
        "default-src 'none'; script-src 'self'; style-src 'unsafe-inline'; connect-src 'self'; img-src data:; form-action 'self'; base-uri 'none'; frame-ancestors 'none'";

    public static void MapOrbitMeshLoginPage(this WebApplication app)
    {
        app.MapGet(Path, (HttpContext http) => Page(http, Html, "text/html")).AllowAnonymous();
        app.MapGet(Path + ".js", (HttpContext http) => Page(http, Script, "text/javascript")).AllowAnonymous();
    }

    private static IResult Page(HttpContext http, string body, string contentType)
    {
        http.Response.Headers.ContentSecurityPolicy = ContentSecurityPolicy;
        http.Response.Headers.CacheControl = "no-store";
        return Results.Content(body, contentType + "; charset=utf-8");
    }

    private const string Html = """
        <!doctype html>
        <html lang="en">
        <head>
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <title>Sign in - OrbitMesh</title>
        <link rel="icon" href="data:,">
        <style>
          :root { color-scheme: light dark; --bg: #f4f5f7; --card: #fff; --text: #1d2330; --muted: #667085; --line: #d0d5dd; --accent: #2f6fed; --danger: #b42318; }
          @media (prefers-color-scheme: dark) { :root { --bg: #14171f; --card: #1d222d; --text: #e6e9f0; --muted: #98a2b3; --line: #343b4a; --accent: #6b9bff; --danger: #ff8a80; } }
          * { box-sizing: border-box; }
          body { margin: 0; min-height: 100vh; display: grid; place-items: center; padding: 16px; background: var(--bg); color: var(--text); font: 15px/1.5 system-ui, sans-serif; }
          main { width: 100%; max-width: 360px; background: var(--card); border: 1px solid var(--line); border-radius: 10px; padding: 28px 24px; }
          h1 { margin: 0 0 18px; font-size: 22px; }
          label { display: block; margin: 0 0 12px; font-size: 13px; color: var(--muted); }
          input { display: block; width: 100%; margin-top: 4px; padding: 9px 10px; font: inherit; color: var(--text); background: transparent; border: 1px solid var(--line); border-radius: 6px; }
          input:focus { outline: 2px solid var(--accent); outline-offset: 1px; }
          button, a.button { display: block; width: 100%; padding: 10px; font: inherit; font-weight: 600; text-align: center; text-decoration: none; color: #fff; background: var(--accent); border: 0; border-radius: 6px; cursor: pointer; }
          a.button { color: var(--accent); background: transparent; border: 1px solid var(--accent); }
          button:disabled { opacity: .6; cursor: default; }
          .error { margin: 0 0 14px; color: var(--danger); }
          .muted { margin: 14px 0; color: var(--muted); text-align: center; font-size: 13px; }
          [hidden] { display: none !important; }
        </style>
        </head>
        <body>
        <main>
          <h1>OrbitMesh</h1>
          <p id="error" class="error" role="alert" hidden></p>
          <form id="form" hidden>
            <label>Username <input id="name" autocomplete="username" required></label>
            <label>Password <input id="password" type="password" autocomplete="current-password" required></label>
            <button id="submit" type="submit">Sign in</button>
          </form>
          <p id="or" class="muted" hidden>or</p>
          <a id="sso" class="button" hidden>Sign in with SSO</a>
          <p id="loading" class="muted">Loading...</p>
        </main>
        <script src="/connect/login.js"></script>
        </body>
        </html>
        """;

    private const string Script = """
        (async function () {
          var params = new URLSearchParams(location.search);
          var wanted = params.get("returnUrl") || "/";
          // A local path only: this is where the browser lands next, and an absolute address would make the page an open redirector.
          var returnUrl = wanted.charAt(0) === "/" && wanted.charAt(1) !== "/" && wanted.charAt(1) !== "\\" ? wanted : "/";
          var byId = function (id) { return document.getElementById(id); };
          var errors = {
            oidc_denied: "Your account is signed in with the identity provider but isn't allowed to use OrbitMesh (none of its groups is mapped to a role).",
            oidc_failed: "Single sign-on didn't complete. Try again, or ask an administrator to check the server log."
          };
          var showError = function (text) { byId("error").textContent = text; byId("error").hidden = false; };
          if (params.get("login_error")) { showError(errors[params.get("login_error")] || "Sign-in failed."); }

          var config = { LocalLoginEnabled: true, Oidc: { Enabled: false } };
          try {
            var response = await fetch("/rest/auth/config");
            if (response.ok) { config = await response.json(); }
          } catch (e) { /* keep the local form: submitting will report the real problem */ }
          byId("loading").hidden = true;
          byId("form").hidden = !config.LocalLoginEnabled;
          if (config.Oidc && config.Oidc.Enabled) {
            byId("or").hidden = !config.LocalLoginEnabled;
            byId("sso").hidden = false;
            byId("sso").textContent = "Sign in with " + (config.Oidc.DisplayName || "SSO");
            byId("sso").href = "/rest/auth/oidc/login?returnUrl=" + encodeURIComponent(returnUrl)
              + "&errorUrl=" + encodeURIComponent("/connect/login?returnUrl=" + encodeURIComponent(returnUrl));
          }

          byId("form").addEventListener("submit", async function (event) {
            event.preventDefault();
            byId("error").hidden = true;
            byId("submit").disabled = true;
            try {
              var result = await fetch("/rest/auth/login", {
                method: "POST",
                headers: { "Content-Type": "application/json" },
                body: JSON.stringify({ Name: byId("name").value, Password: byId("password").value })
              });
              if (result.ok) { location.replace(returnUrl); return; }
              var text = await result.text().catch(function () { return ""; });
              showError(text && text.charAt(0) !== "{" ? text : (result.status === 429 ? "Too many failed attempts - try again later." : "Invalid credentials."));
            } catch (e) {
              showError("The server could not be reached.");
            }
            byId("password").value = "";
            byId("submit").disabled = false;
          });
        })();
        """;
}
