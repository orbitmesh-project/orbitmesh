using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;
using OrbitMesh.Server.Configuration;
using OrbitMesh.Server.Security;
using OrbitMesh.Server.Services;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace OrbitMesh.Server.OAuth;

/// <summary>
/// The two endpoints OpenIddict hands over to the application: <c>/connect/token</c>, where the decision of <i>who</i> gets a
/// token (and which one) is made from the live configuration, and <c>/connect/verify</c>, where an administrator approves the
/// code a screen shows (device flow). Everything else - checking a client's assertion, rotating refresh tokens, the device
/// codes - is OpenIddict's.
/// </summary>
public static class OAuthEndpoints
{
    private const string Scheme = OpenIddictServerAspNetCoreDefaults.AuthenticationScheme;

    public static void MapOrbitMeshOAuth(this WebApplication app)
    {
        // Public by nature: this is where a caller obtains a credential. A locked-out address gets nothing, and a failed client
        // authentication counts toward the lock-out (RecordFailedClientAuthentication).
        app.MapPost(OAuthSetup.TokenEndpoint, Token).AllowAnonymous();

        // Where the Console sends a browser to sign in. Anonymous by nature: it works out for itself whether a person is signed in
        // (the login cookie) and, if not, sends the browser to the sign-in page.
        app.MapMethods(OAuthSetup.AuthorizationEndpoint, ["GET", "POST"], Authorize).AllowAnonymous();
        // (/connect/device, where a screen asks for a code, is answered entirely by OpenIddict.)

        // Approving a code is an administrator's act: it lets a screen act with the scopes of its client.
        app.MapMethods(OAuthSetup.VerificationEndpoint, ["GET", "POST"], Verify)
            .RequireAuthorization(OrbitMeshPolicies.ManagementDoor, OrbitMeshPolicies.ForScopes([OrbitMeshScope.CredentialsManage]));
    }

    private static async Task<IResult> Token(HttpContext http, IOptionsMonitor<OrbitMeshOptions> options, OAuthTokenValidator validator, LoginAttemptLimiter limiter)
    {
        if (limiter.IsLockedOut(http.Connection.RemoteIpAddress))
        {
            return Results.StatusCode(StatusCodes.Status429TooManyRequests);
        }
        var request = http.GetOpenIddictServerRequest()!;
        var config = options.CurrentValue;
        if (!config.Auth.OAuth.Enable)
        {
            return Results.NotFound();
        }

        if (request.IsClientCredentialsGrantType())
        {
            // OpenIddict has already checked the client's assertion against the public key it was given for this client id.
            var clientId = request.ClientId!;
            var edge = config.Edges.FirstOrDefault(e => !string.IsNullOrEmpty(e.PublicKey) && e.Name.Equals(clientId, StringComparison.Ordinal));
            if (edge != null)
            {
                return SignIn(Principal(edge.Name, "edge", edge.Name, null));
            }
            if (config.Auth.OAuth.Clients.Any(c => c.Enable && c.ClientId.Equals(clientId, StringComparison.Ordinal)))
            {
                return SignIn(Principal(clientId, "client", null, null));
            }
            return Reject(Errors.InvalidClient, "This client is not configured.");
        }

        if (request.IsTokenExchangeGrantType())
        {
            // An Edge asks for a token for one of its packages, presenting its own access token as the subject.
            var subject = (await http.AuthenticateAsync(Scheme)).Principal;
            if (subject == null || subject.GetClaim(OAuthClaims.Kind) != "edge" || request.ClientId != subject.GetClaim(OAuthClaims.Edge))
            {
                return Reject(Errors.InvalidGrant, "The subject token is not an Edge's access token.");
            }
            var edgeName = subject.GetClaim(OAuthClaims.Edge)!;
            var edge = config.Edges.FirstOrDefault(e => !string.IsNullOrEmpty(e.PublicKey) && e.Name.Equals(edgeName, StringComparison.OrdinalIgnoreCase));
            var wanted = (string?)request["package"];
            var package = edge?.Packages.FirstOrDefault(p => p.Enable && p.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase));
            if (edge == null || package == null)
            {
                return Reject(Errors.InvalidGrant, "That Edge has no such package.");
            }
            var principal = Principal($"{edge.Name}/{package.Name}", "package", edge.Name, package.Name);
            principal.SetPresenters(OAuthSetup.PackageClientId);
            principal.SetScopes(Scopes.OfflineAccess);
            return SignIn(principal);
        }

        if (request.IsRefreshTokenGrantType() || request.IsDeviceCodeGrantType() || request.IsAuthorizationCodeGrantType())
        {
            var result = await http.AuthenticateAsync(Scheme);
            if (result.Principal is not { } principal)
            {
                return Reject(Errors.InvalidGrant, "The token is not valid.");
            }
            if (request.IsRefreshTokenGrantType() || request.IsAuthorizationCodeGrantType())
            {
                // Removing an Edge, a package or a client from the configuration ends its refresh tokens too - and a person's
                // refresh token ends with their session.
                if (!validator.StillConfigured(OAuthTokenValidator.IdentityOf(principal)))
                {
                    return Reject(Errors.InvalidGrant, "This identity is no longer configured.");
                }
            }
            principal.SetDestinations(_ => [Destinations.AccessToken]);
            return Results.SignIn(principal, authenticationScheme: Scheme);
        }

        return Reject(Errors.UnsupportedGrantType, "Unsupported grant type.");
    }

    private static IResult Authorize(HttpContext http, IOptionsMonitor<OrbitMeshOptions> options, SessionStore sessions)
    {
        var request = http.GetOpenIddictServerRequest()!;
        if (!options.CurrentValue.Auth.OAuth.Enable)
        {
            return Results.NotFound();
        }

        // Only the Console may sign people in this way (OpenIddict has already checked its redirect address and PKCE).
        var session = http.Request.Cookies.TryGetValue(CallerKeys.LoginCookieName, out var cookie) ? sessions.TryGetByToken(cookie) : null;
        if (session == null)
        {
            if (request.HasPromptValue(PromptValues.None))
            {
                return Reject(Errors.LoginRequired, "The user is not signed in.");
            }
            // Not signed in (or the session ended): the sign-in page, which sends the browser straight back here.
            var back = http.Request.Path + http.Request.QueryString;
            return Results.Redirect($"{OAuthLoginPage.Path}?returnUrl={Uri.EscapeDataString(back)}");
        }

        var principal = Principal(session.Name, "person", null, null);
        principal.SetClaim(OAuthClaims.Session, session.Id);
        principal.SetScopes(request.GetScopes());
        principal.SetDestinations(_ => [Destinations.AccessToken]);
        return SignIn(principal);
    }

    private static async Task<IResult> Verify(HttpContext http, IOptionsMonitor<OrbitMeshOptions> options, ILoggerFactory loggerFactory)
    {
        var logger = loggerFactory.CreateLogger("OrbitMesh.Server.OAuth.DeviceFlow");
        var request = http.GetOpenIddictServerRequest()!;
        if (string.IsNullOrEmpty(request.UserCode))
        {
            return Results.BadRequest("A user_code is required.");
        }
        var result = await http.AuthenticateAsync(Scheme);
        // An unknown, expired or used code does not fail the authentication: it succeeds with a principal that holds nothing.
        if (!result.Succeeded || result.Principal == null || !result.Principal.Claims.Any())
        {
            // (The code itself is not logged: it is a secret for as long as it is valid.)
            logger.LogWarning("A device code was refused: the code is unknown, has expired or was already used ({Failure}).", result.Failure?.Message ?? "no reason given");
            return Results.BadRequest("That code is not valid, or it has expired.");
        }

        // The code names the client that asked for it; the screen then acts as that client, with that client's scopes.
        // (The presenter is how OpenIddict names the client that asked for the code; the client_id claim says the same.)
        var clientId = result.Principal.GetPresenters().FirstOrDefault() ?? result.Principal.GetClaim(Claims.ClientId) ?? string.Empty;
        var client = options.CurrentValue.Auth.OAuth.Clients.FirstOrDefault(c => c.Enable && c.AllowDeviceFlow && c.ClientId.Equals(clientId, StringComparison.Ordinal));
        if (client == null)
        {
            logger.LogWarning(
                "A device code was refused: it names the client '{ClientId}', which is not an enabled client with AllowDeviceFlow (configured: {Configured}; the code holds the claims {ClaimTypes}).",
                clientId, string.Join(", ", options.CurrentValue.Auth.OAuth.Clients.Select(c => $"'{c.ClientId}' enable={c.Enable} allowDeviceFlow={c.AllowDeviceFlow}")),
                string.Join(", ", result.Principal.Claims.Select(c => c.Type)));
            return Results.BadRequest("That code does not belong to a client that may use the device flow.");
        }
        var principal = Principal(client.ClientId, "client", null, null);
        principal.SetScopes(result.Principal.GetScopes());
        // A screen nobody sits in front of: its pairing outlasts a long absence (it is ended in the Console, not by idling).
        principal.SetRefreshTokenLifetime(TimeSpan.FromDays(Math.Max(1, options.CurrentValue.Auth.OAuth.DeviceRefreshTokenDays)));
        return Results.SignIn(principal, authenticationScheme: Scheme);
    }

    private static ClaimsPrincipal Principal(string subject, string kind, string? edge, string? package)
    {
        var identity = new ClaimsIdentity(TokenValidationParameters.DefaultAuthenticationType, Claims.Name, Claims.Role);
        identity.SetClaim(Claims.Subject, subject);
        identity.SetClaim(OAuthClaims.Kind, kind);
        if (edge != null)
        {
            identity.SetClaim(OAuthClaims.Edge, edge);
        }
        if (package != null)
        {
            identity.SetClaim(OAuthClaims.Package, package);
        }
        var principal = new ClaimsPrincipal(identity);
        principal.SetResources(OAuthClaims.Audience);
        principal.SetDestinations(_ => [Destinations.AccessToken]);
        return principal;
    }

    private static IResult SignIn(ClaimsPrincipal principal) => Results.SignIn(principal, authenticationScheme: Scheme);

    private static IResult Reject(string error, string description) =>
        Results.Forbid(
            authenticationSchemes: [Scheme],
            properties: new AuthenticationProperties(new Dictionary<string, string?>
            {
                [OpenIddictServerAspNetCoreConstants.Properties.Error] = error,
                [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] = description
            }));
}
