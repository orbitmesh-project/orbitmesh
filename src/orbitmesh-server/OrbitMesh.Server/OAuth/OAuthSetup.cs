using Microsoft.AspNetCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Abstractions;
using OpenIddict.Server;
using OpenIddict.Server.AspNetCore;
using OrbitMesh.Server.Configuration;
using OrbitMesh.Server.Services;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace OrbitMesh.Server.OAuth;

/// <summary>The embedded authorization server (OpenIddict). Its only persistent state is <c>data/openiddict.db</c> - the
/// refresh tokens and the pending device codes - which is neither backed up nor required: lose it and every client asks
/// for new tokens. The clients themselves (Edges with their public keys, the OAuth clients) come from the configuration.</summary>
public static class OAuthSetup
{
    /// <summary>The public client every package's tokens are issued to: a package holds no key of its Edge's, so it cannot
    /// authenticate as the Edge to renew; rotation of its refresh token protects it instead.</summary>
    public const string PackageClientId = "orbitmesh-package";

    /// <summary>The Console: a single-page application, a public client that signs people in with the authorization-code flow and
    /// PKCE. The access token it receives is bound to the person's session on this Server (see <see cref="OAuthSubjectKind.Person"/>).</summary>
    public const string ConsoleClientId = "orbitmesh-console";

    public const string AuthorizationEndpoint = "/connect/authorize";
    public const string TokenEndpoint = "/connect/token";
    public const string DeviceEndpoint = "/connect/device";
    public const string VerificationEndpoint = "/connect/verify";

    public static void AddOrbitMeshOAuth(this WebApplicationBuilder builder, OAuthOptions oauth)
    {
        var keys = OAuthKeyMaterial.Load(builder.Environment.ContentRootPath);
        builder.Services.AddSingleton(keys);
        builder.Services.AddSingleton<OAuthTokenValidator>();
        builder.Services.AddSingleton<OAuthConsoleRedirects>();
        builder.Services.AddSingleton<OAuthConnectionLifetime>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<OAuthConnectionLifetime>());

        var databasePath = Path.Combine(keys.DataDirectory, "openiddict.db");
        builder.Services.AddDbContext<OAuthDbContext>(o =>
        {
            o.UseSqlite($"Data Source={databasePath}");
            o.UseOpenIddict();
        });

        builder.Services.AddOpenIddict()
            .AddCore(core => core.UseEntityFrameworkCore().UseDbContext<OAuthDbContext>())
            .AddServer(server =>
            {
                if (!string.IsNullOrWhiteSpace(oauth.Issuer))
                {
                    server.SetIssuer(new Uri(oauth.Issuer));
                }
                server.SetAuthorizationEndpointUris(AuthorizationEndpoint)
                    .SetTokenEndpointUris(TokenEndpoint)
                    .SetDeviceAuthorizationEndpointUris(DeviceEndpoint)
                    .SetEndUserVerificationEndpointUris(VerificationEndpoint);
                server.AllowAuthorizationCodeFlow().AllowClientCredentialsFlow().AllowRefreshTokenFlow().AllowTokenExchangeFlow().AllowDeviceAuthorizationFlow();
                // A browser application cannot keep a secret: the code is bound to the page that asked for it instead.
                server.RequireProofKeyForCodeExchange();

                // What a client may do comes from the configuration (its role and scopes), not from the scope it asks for.
                server.DisableScopeValidation().IgnoreScopePermissions();
                server.RegisterScopes(Scopes.OfflineAccess);

                server.AddSigningKey(keys.SigningKey).AddEncryptionKey(keys.EncryptionKey);
                // A plain signed JWT, so that its holder can be checked by anything that knows JWT (and by the tests).
                server.DisableAccessTokenEncryption();
                server.SetAccessTokenLifetime(TimeSpan.FromMinutes(Math.Max(1, oauth.AccessTokenMinutes)));
                server.SetRefreshTokenLifetime(TimeSpan.FromHours(Math.Max(1, oauth.RefreshTokenHours)));
                // Reusing a refresh token that was already redeemed revokes its whole chain - once the short leeway that covers a
                // renewal whose answer got lost (see RefreshTokenReuseLeewaySeconds) has passed.
                server.SetRefreshTokenReuseLeeway(TimeSpan.FromSeconds(Math.Max(0, oauth.RefreshTokenReuseLeewaySeconds)));

                server.AddEventHandler<OpenIddictServerEvents.ApplyTokenResponseContext>(b => b.UseSingletonHandler<RecordFailedClientAuthentication>());
                server.AddEventHandler<OpenIddictServerEvents.ApplyDeviceAuthorizationResponseContext>(b => b.UseSingletonHandler<RecordFailedClientAuthentication>());

                // The Server also runs over plain HTTP on a LAN; TLS is the deployment's decision (a proxy or Kestrel certificate).
                server.UseAspNetCore()
                    .EnableAuthorizationEndpointPassthrough()
                    .EnableTokenEndpointPassthrough()
                    .EnableEndUserVerificationEndpointPassthrough()
                    .DisableTransportSecurityRequirement();
            });

        builder.Services.AddSingleton<OAuthClientSynchronizer>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<OAuthClientSynchronizer>());
        builder.Services.AddHostedService<OAuthMaintenanceService>();
    }
}

public sealed class OAuthDbContext(DbContextOptions<OAuthDbContext> options) : DbContext(options);

/// <summary>An unknown client or a bad assertion counts toward the same per-address lock-out as a wrong AccessKey.</summary>
internal sealed class RecordFailedClientAuthentication(LoginAttemptLimiter limiter, ILogger<RecordFailedClientAuthentication> logger) :
    IOpenIddictServerHandler<OpenIddictServerEvents.ApplyTokenResponseContext>,
    IOpenIddictServerHandler<OpenIddictServerEvents.ApplyDeviceAuthorizationResponseContext>
{
    public ValueTask HandleAsync(OpenIddictServerEvents.ApplyTokenResponseContext context) => Record(context.Error, context.Transaction);

    public ValueTask HandleAsync(OpenIddictServerEvents.ApplyDeviceAuthorizationResponseContext context) => Record(context.Error, context.Transaction);

    private ValueTask Record(string? error, OpenIddictServerTransaction transaction)
    {
        if (error == Errors.InvalidClient)
        {
            var ip = transaction.GetHttpRequest()?.HttpContext.Connection.RemoteIpAddress;
            if (limiter.RecordFailure(ip))
            {
                logger.LogWarning("Locking out {RemoteIp} for repeated failed client authentications.", ip);
            }
        }
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// Keeps the authorization server's list of clients equal to the configuration: an Edge with a public key, each enabled OAuth
/// client, and the package client. Runs at start and whenever the configuration changes (an Edge approved, a client removed);
/// a client removed from the configuration is deleted here together with its stored tokens.
/// </summary>
public sealed class OAuthClientSynchronizer(IServiceProvider services, IOptionsMonitor<OrbitMeshOptions> options, OAuthConsoleRedirects consoleRedirects, ILogger<OAuthClientSynchronizer> logger) : IHostedService
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private IDisposable? subscription;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        using (var scope = services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<OAuthDbContext>().Database.EnsureCreatedAsync(cancellationToken);
        }
        await SyncAsync(cancellationToken);
        subscription = options.OnChange(changed => { _ = SyncAsync(CancellationToken.None); });
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        subscription?.Dispose();
        return Task.CompletedTask;
    }

    public async Task SyncAsync(CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            using var scope = services.CreateScope();
            var manager = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
            var desired = Describe(options.CurrentValue);

            var existing = new Dictionary<string, object>(StringComparer.Ordinal);
            await foreach (var application in manager.ListAsync(null, null, cancellationToken))
            {
                existing[(await manager.GetClientIdAsync(application, cancellationToken))!] = application;
            }
            foreach (var (clientId, application) in existing.Where(e => !desired.ContainsKey(e.Key)))
            {
                await manager.DeleteAsync(application, cancellationToken);
                logger.LogInformation("Authorization server: client '{ClientId}' removed (its tokens end with it).", clientId.ForLog());
            }
            foreach (var (clientId, descriptor) in desired)
            {
                if (existing.TryGetValue(clientId, out var current))
                {
                    await manager.UpdateAsync(current, descriptor, cancellationToken);
                }
                else
                {
                    await manager.CreateAsync(descriptor, cancellationToken);
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Could not bring the authorization server's clients in line with the configuration.");
        }
        finally
        {
            gate.Release();
        }
    }

    private Dictionary<string, OpenIddictApplicationDescriptor> Describe(OrbitMeshOptions config)
    {
        var result = new Dictionary<string, OpenIddictApplicationDescriptor>(StringComparer.Ordinal);

        result[OAuthSetup.PackageClientId] = new OpenIddictApplicationDescriptor
        {
            ClientId = OAuthSetup.PackageClientId, DisplayName = "OrbitMesh packages", ClientType = ClientTypes.Public,
            Permissions = { Permissions.Endpoints.Token, Permissions.GrantTypes.RefreshToken }
        };

        var console = new OpenIddictApplicationDescriptor
        {
            ClientId = OAuthSetup.ConsoleClientId, DisplayName = "OrbitMesh Console", ClientType = ClientTypes.Public, ConsentType = ConsentTypes.Implicit,
            Permissions =
            {
                Permissions.Endpoints.Authorization, Permissions.Endpoints.Token,
                Permissions.GrantTypes.AuthorizationCode, Permissions.GrantTypes.RefreshToken, Permissions.ResponseTypes.Code
            },
            Requirements = { Requirements.Features.ProofKeyForCodeExchange }
        };
        foreach (var uri in config.Auth.OAuth.ConsoleRedirectUris.Concat(consoleRedirects.Registered).Distinct(StringComparer.Ordinal))
        {
            if (Uri.TryCreate(uri, UriKind.Absolute, out var redirect))
            {
                console.RedirectUris.Add(redirect);
            }
        }
        result[OAuthSetup.ConsoleClientId] = console;

        foreach (var edge in config.Edges.Where(e => !string.IsNullOrEmpty(e.PublicKey)))
        {
            if (!TryKeySet(edge.PublicKey!, out var keySet))
            {
                logger.LogWarning("Edge '{Edge}' has a PublicKey that is not a usable RSA public JSON Web Key - it cannot authenticate with it.", edge.Name.ForLog());
                continue;
            }
            if (!result.TryAdd(edge.Name, ConfidentialClient(edge.Name, keySet,
                    // The refresh-token grant permission is what lets the exchange ask for offline_access, i.e. hand the package a
                    // refresh token; the Edge itself never receives one.
                    Permissions.GrantTypes.ClientCredentials, Permissions.GrantTypes.TokenExchange, Permissions.GrantTypes.RefreshToken)))
            {
                logger.LogWarning("Edge '{Edge}' is listed more than once or clashes with a reserved client id - only the first is used.", edge.Name.ForLog());
            }
        }

        foreach (var client in config.Auth.OAuth.Clients.Where(c => c.Enable))
        {
            var hasKey = !string.IsNullOrEmpty(client.PublicKey);
            JsonWebKeySet? keySet = null;
            if (hasKey && !TryKeySet(client.PublicKey!, out keySet))
            {
                logger.LogWarning("OAuth client '{Client}' has a PublicKey that is not a usable RSA public JSON Web Key - ignored.", client.ClientId.ForLog());
                continue;
            }
            if (!hasKey && !client.AllowDeviceFlow)
            {
                continue;
            }

            var descriptor = hasKey
                ? ConfidentialClient(client.ClientId, keySet!, Permissions.GrantTypes.ClientCredentials)
                : new OpenIddictApplicationDescriptor
                {
                    ClientId = client.ClientId, DisplayName = client.Description ?? client.ClientId, ClientType = ClientTypes.Public,
                    Permissions = { Permissions.Endpoints.Token }
                };
            if (client.AllowDeviceFlow)
            {
                descriptor.Permissions.Add(Permissions.Endpoints.DeviceAuthorization);
                descriptor.Permissions.Add(Permissions.GrantTypes.DeviceCode);
                descriptor.Permissions.Add(Permissions.GrantTypes.RefreshToken);
            }
            if (!result.TryAdd(client.ClientId, descriptor))
            {
                logger.LogWarning("OAuth client '{Client}' clashes with an Edge name or a reserved id - ignored.", client.ClientId.ForLog());
            }
        }
        return result;
    }

    private static OpenIddictApplicationDescriptor ConfidentialClient(string clientId, JsonWebKeySet keys, params string[] grantPermissions)
    {
        var descriptor = new OpenIddictApplicationDescriptor
        {
            ClientId = clientId, DisplayName = clientId, ClientType = ClientTypes.Confidential, JsonWebKeySet = keys,
            Permissions = { Permissions.Endpoints.Token }
        };
        foreach (var permission in grantPermissions)
        {
            descriptor.Permissions.Add(permission);
        }
        return descriptor;
    }

    /// <summary>A usable key is an RSA public key: a JWK with no private parameter in it.</summary>
    public static bool TryKeySet(string jwkJson, out JsonWebKeySet keySet)
    {
        keySet = new JsonWebKeySet();
        try
        {
            var key = new JsonWebKey(jwkJson);
            if (key.Kty != JsonWebAlgorithmsKeyTypes.RSA || string.IsNullOrEmpty(key.N) || string.IsNullOrEmpty(key.E) || !string.IsNullOrEmpty(key.D))
            {
                return false;
            }
            keySet.Keys.Add(key);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or System.Text.Json.JsonException)
        {
            return false;
        }
    }
}

/// <summary>Expired tokens and device codes are deleted once an hour so the small database does not grow without bound.</summary>
public sealed class OAuthMaintenanceService(IServiceProvider services, ILogger<OAuthMaintenanceService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromHours(1), stoppingToken);
                using var scope = services.CreateScope();
                var tokens = scope.ServiceProvider.GetRequiredService<IOpenIddictTokenManager>();
                await tokens.PruneAsync(DateTimeOffset.UtcNow - TimeSpan.FromDays(1), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Pruning the authorization server's expired tokens failed.");
            }
        }
    }
}
