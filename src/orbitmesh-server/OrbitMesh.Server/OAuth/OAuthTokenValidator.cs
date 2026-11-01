using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using OrbitMesh.Server.Configuration;
using OrbitMesh.Server.Services;

namespace OrbitMesh.Server.OAuth;

public enum OAuthSubjectKind
{
    /// <summary>An Edge, proven by the key pair recorded for it.</summary>
    Edge,

    /// <summary>A package of an Edge, holding the token its Edge obtained for it.</summary>
    Package,

    /// <summary>A script, a dashboard or a kiosk listed in <c>Auth:OAuth:Clients</c>.</summary>
    Client,

    /// <summary>A person signed in to the Console. The token is bound to the person's session on this Server: it ends with it
    /// (sign-out, password change), and what it may do is what that session may do right now.</summary>
    Person
}

/// <summary>Who an access token says its holder is. Everything about what that identity may do is read from the live
/// configuration, never from the token.</summary>
public sealed record OAuthIdentity(OAuthSubjectKind Kind, string Subject, string? EdgeName, string? PackageName, DateTimeOffset ExpiresUtc, string? SessionId = null)
{
    /// <summary>The (EdgeName, PackageName) pair the identity answers to on the Edge and package doors.</summary>
    public (string EdgeName, string PackageName)? DoorNames => Kind switch
    {
        OAuthSubjectKind.Edge => (EdgeName!, OrbitMeshDefaultNames.EdgePackageName),
        OAuthSubjectKind.Package => (EdgeName!, PackageName!),
        _ => null
    };
}

public static class OAuthClaims
{
    public const string Kind = "orbitmesh_kind";
    public const string Edge = "orbitmesh_edge";
    public const string Package = "orbitmesh_package";
    public const string Session = "orbitmesh_session";
    public const string Audience = "orbitmesh";
    public const string AccessTokenType = "at+jwt";
}

/// <summary>
/// Checks an access token the authorization server issued: signature, audience, lifetime (no clock tolerance - the default
/// of five minutes would stretch a ten-minute token to fifteen) and then, against the live configuration, that the Edge, the
/// package or the client it was issued to is <i>still</i> configured. Removing an Edge or a client from the configuration
/// therefore ends its tokens at once instead of when they expire.
/// </summary>
public sealed class OAuthTokenValidator
{
    private const int MaxCachedTokens = 2048;

    private readonly IOptionsMonitor<OrbitMeshOptions> options;
    private readonly SessionStore sessions;
    private readonly TokenValidationParameters parameters;
    private readonly JsonWebTokenHandler handler = new();

    // The cryptographic verdict is kept for the life of the token (a token is checked on every REST call and hub method);
    // the configuration check is redone every time. Only successes are kept, so a flood of garbage cannot fill it.
    private readonly ConcurrentDictionary<string, OAuthIdentity> verified = new();

    public OAuthTokenValidator(OAuthKeyMaterial keys, IOptionsMonitor<OrbitMeshOptions> options, SessionStore sessions)
    {
        this.options = options;
        this.sessions = sessions;
        parameters = new TokenValidationParameters
        {
            ValidateIssuer = false, // the signing key is this Server's own: nobody else can have produced a valid signature
            ValidateAudience = true,
            ValidAudience = OAuthClaims.Audience,
            ValidTypes = [OAuthClaims.AccessTokenType],
            ValidateLifetime = true,
            RequireExpirationTime = true,
            ClockSkew = TimeSpan.Zero,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = keys.SigningKey,
            ValidAlgorithms = [SecurityAlgorithms.RsaSha256]
        };
    }

    public bool IsEnabled => options.CurrentValue.Auth.OAuth.Enable;

    /// <summary>True for a value shaped like a JWT (three dot-separated parts, a JSON header). Says nothing about validity.</summary>
    public static bool LooksLikeJwt(string? value) =>
        value is { Length: > 60 } && value.StartsWith("eyJ", StringComparison.Ordinal) && value.Count(c => c == '.') == 2;

    /// <summary>The identity of a valid, unexpired access token whose holder is still configured; null otherwise.</summary>
    public OAuthIdentity? Validate(string? token)
    {
        if (!IsEnabled || !LooksLikeJwt(token))
        {
            return null;
        }

        var cacheKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token!)));
        if (!verified.TryGetValue(cacheKey, out var identity))
        {
            identity = Verify(token!);
            if (identity == null)
            {
                return null;
            }
            if (verified.Count >= MaxCachedTokens)
            {
                verified.Clear();
            }
            verified[cacheKey] = identity;
        }

        if (identity.ExpiresUtc <= DateTimeOffset.UtcNow)
        {
            verified.TryRemove(cacheKey, out _);
            return null;
        }
        return StillConfigured(identity) ? identity : null;
    }

    /// <summary>The credential that says what the identity may do: the one named in the configuration for its Edge or package,
    /// or, when none is named, a minimal one for the role. Null when the identity is no longer configured or its credential
    /// is disabled.</summary>
    public CredentialOptions? CredentialFor(OAuthIdentity identity)
    {
        var config = options.CurrentValue;
        switch (identity.Kind)
        {
            case OAuthSubjectKind.Edge:
            {
                var edge = FindEdge(config, identity.EdgeName);
                return edge == null ? null : NamedOrDefault(config, edge.Credential, identity, [OrbitMeshScope.EdgeConnect]);
            }
            case OAuthSubjectKind.Package:
            {
                var edge = FindEdge(config, identity.EdgeName);
                var package = edge?.Packages.FirstOrDefault(p => p.Enable && p.Name.Equals(identity.PackageName, StringComparison.OrdinalIgnoreCase));
                return package == null ? null : NamedOrDefault(config, package.Credential ?? edge!.Credential, identity, [OrbitMeshScope.PackageConnect, OrbitMeshScope.MessagesExecute]);
            }
            default:
            {
                var client = FindClient(config, identity.Subject);
                return client == null ? null : new CredentialOptions
                {
                    Name = client.ClientId, AccessKey = string.Empty, Kind = CredentialKind.Client, Enable = true,
                    Scopes = [.. client.Scopes], Authorizations = client.Authorizations
                };
            }
        }
    }

    private static CredentialOptions? NamedOrDefault(OrbitMeshOptions config, string? credentialName, OAuthIdentity identity, string[] defaultScopes)
    {
        if (string.IsNullOrEmpty(credentialName))
        {
            return new CredentialOptions { Name = identity.Subject, AccessKey = string.Empty, Kind = CredentialKind.Client, Enable = true, Scopes = [.. defaultScopes] };
        }
        return config.Credentials.FirstOrDefault(c => c.Enable && c.Name.Equals(credentialName, StringComparison.OrdinalIgnoreCase));
    }

    private OAuthIdentity? Verify(string token)
    {
        TokenValidationResult result;
        try
        {
            result = handler.ValidateTokenAsync(token, parameters).GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is SecurityTokenException or ArgumentException or FormatException)
        {
            return null;
        }
        if (!result.IsValid || result.SecurityToken is not JsonWebToken jwt)
        {
            return null;
        }

        string? Claim(string type) => jwt.TryGetClaim(type, out var claim) ? claim.Value : null;

        var subject = Claim("sub");
        var kind = Claim(OAuthClaims.Kind);
        if (string.IsNullOrEmpty(subject) || string.IsNullOrEmpty(kind))
        {
            return null;
        }
        var expires = new DateTimeOffset(jwt.ValidTo, TimeSpan.Zero);
        return kind switch
        {
            "edge" when Claim(OAuthClaims.Edge) is { Length: > 0 } edge => new OAuthIdentity(OAuthSubjectKind.Edge, subject, edge, null, expires),
            "package" when Claim(OAuthClaims.Edge) is { Length: > 0 } edge && Claim(OAuthClaims.Package) is { Length: > 0 } package =>
                new OAuthIdentity(OAuthSubjectKind.Package, subject, edge, package, expires),
            "client" => new OAuthIdentity(OAuthSubjectKind.Client, subject, null, null, expires),
            "person" when Claim(OAuthClaims.Session) is { Length: > 0 } sid => new OAuthIdentity(OAuthSubjectKind.Person, subject, null, null, expires, sid),
            _ => null
        };
    }

    /// <summary>The identity a token-bearing principal stands for (what the authorization server read out of a refresh token
    /// or an authorization code), for checking that it is still configured before a new token is issued.</summary>
    public static OAuthIdentity IdentityOf(System.Security.Claims.ClaimsPrincipal principal)
    {
        string? Claim(string type) => principal.FindFirst(type)?.Value;
        var kind = Claim(OAuthClaims.Kind) switch
        {
            "edge" => OAuthSubjectKind.Edge,
            "package" => OAuthSubjectKind.Package,
            "person" => OAuthSubjectKind.Person,
            _ => OAuthSubjectKind.Client
        };
        return new OAuthIdentity(kind, Claim("sub") ?? string.Empty, Claim(OAuthClaims.Edge), Claim(OAuthClaims.Package), DateTimeOffset.MaxValue, Claim(OAuthClaims.Session));
    }

    /// <summary>Whether the Edge, package or client the identity stands for is still in the configuration.</summary>
    public bool StillConfigured(OAuthIdentity identity)
    {
        var config = options.CurrentValue;
        return identity.Kind switch
        {
            OAuthSubjectKind.Edge => FindEdge(config, identity.EdgeName) != null,
            OAuthSubjectKind.Package => FindEdge(config, identity.EdgeName)?.Packages.Any(p => p.Enable && p.Name.Equals(identity.PackageName, StringComparison.OrdinalIgnoreCase)) == true,
            // A person's token lives exactly as long as the person's session: signing out, a password change or an idle
            // timeout ends it at once (and closes the hub connections that came in with it).
            OAuthSubjectKind.Person => sessions.TryGetById(identity.SessionId, touch: false) != null,
            _ => FindClient(config, identity.Subject) != null
        };
    }

    // An Edge only counts as an OAuth client once its public key is recorded: until then it uses its AccessKey.
    private static EdgeOptions? FindEdge(OrbitMeshOptions config, string? name) =>
        string.IsNullOrEmpty(name) ? null
            : config.Edges.FirstOrDefault(e => !string.IsNullOrEmpty(e.PublicKey) && e.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    private static OAuthClientOptions? FindClient(OrbitMeshOptions config, string clientId) =>
        config.Auth.OAuth.Clients.FirstOrDefault(c => c.Enable && c.ClientId.Equals(clientId, StringComparison.Ordinal));
}
