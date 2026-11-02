using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using OrbitMesh.Server.Configuration;
using OrbitMesh.Server.Security;
using OrbitMesh.Server.Services;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace OrbitMesh.Server.Controllers;

/// <summary>A screen paired through the device flow: one approval of a code, which the screen then renews by itself.</summary>
public sealed record PairedDevice(string Id, DateTimeOffset? PairedUtc, DateTimeOffset? LastSeenUtc, DateTimeOffset? ExpiresUtc);

/// <summary>
/// The OAuth clients of <c>Auth:OAuth:Clients</c> (scripts, dashboards, kiosks) and the screens paired to them. The clients
/// themselves are read from the configuration, where they are edited; what only the authorization server knows - which
/// screens were approved, and until when each can renew itself - is read from its store.
/// </summary>
[ApiController]
[Authorize(Policy = OrbitMeshPolicies.ManagementDoor)]
[Route("rest/management/oauth")]
public sealed class OAuthClientsController(
    IOptionsMonitor<OrbitMeshOptions> options,
    IOpenIddictApplicationManager applications,
    IOpenIddictAuthorizationManager authorizations,
    IOpenIddictTokenManager tokens) : ControllerBase
{
    [HttpGet("clients")]
    [RequiresScope(OrbitMeshScope.CredentialsRead)]
    public async Task<ActionResult<List<object>>> GetClients(CancellationToken cancellationToken)
    {
        var clients = new List<object>();
        foreach (var client in options.CurrentValue.Auth.OAuth.Clients)
        {
            clients.Add(new
            {
                client.ClientId,
                client.Description,
                client.Enable,
                client.AllowDeviceFlow,
                HasKey = !string.IsNullOrWhiteSpace(client.PublicKey),
                client.Scopes,
                Devices = client.AllowDeviceFlow ? await PairedDevices(client.ClientId, cancellationToken) : []
            });
        }
        return clients;
    }

    /// <summary>Ends the pairing of a screen: its refresh token stops working, so it asks to be paired again once its current
    /// access token (a few minutes) runs out.</summary>
    [HttpDelete("devices/{id}")]
    [RequiresScope(OrbitMeshScope.CredentialsManage)]
    public async Task<IActionResult> RevokeDevice(string id, CancellationToken cancellationToken)
    {
        var authorization = await authorizations.FindByIdAsync(id, cancellationToken);
        var applicationId = authorization == null ? null : await authorizations.GetApplicationIdAsync(authorization, cancellationToken);
        var application = applicationId == null ? null : await applications.FindByIdAsync(applicationId, cancellationToken);
        var clientId = application == null ? null : await applications.GetClientIdAsync(application, cancellationToken);
        var client = options.CurrentValue.Auth.OAuth.Clients.FirstOrDefault(c => c.AllowDeviceFlow && c.ClientId.Equals(clientId, StringComparison.Ordinal));

        // Only the screens of a client that uses the device flow: the sessions of people and the tokens of Edges are not ended from here.
        if (authorization == null || client == null)
        {
            return NotFound();
        }

        await authorizations.TryRevokeAsync(authorization, cancellationToken);
        await tokens.RevokeByAuthorizationIdAsync(id, cancellationToken);
        return Ok();
    }

    private async Task<List<PairedDevice>> PairedDevices(string clientId, CancellationToken cancellationToken)
    {
        var devices = new List<PairedDevice>();
        var application = await applications.FindByClientIdAsync(clientId, cancellationToken);
        var applicationId = application == null ? null : await applications.GetIdAsync(application, cancellationToken);
        if (applicationId == null)
        {
            return devices;
        }

        await foreach (var authorization in authorizations.FindByApplicationIdAsync(applicationId, cancellationToken))
        {
            if (await authorizations.GetStatusAsync(authorization, cancellationToken) != Statuses.Valid)
            {
                continue;
            }

            var id = (await authorizations.GetIdAsync(authorization, cancellationToken))!;
            DateTimeOffset? lastSeen = null;
            DateTimeOffset? expires = null;
            await foreach (var token in tokens.FindByAuthorizationIdAsync(id, cancellationToken))
            {
                var created = await tokens.GetCreationDateAsync(token, cancellationToken);
                if (lastSeen == null || created > lastSeen)
                {
                    lastSeen = created;
                }
                if (await tokens.GetTypeAsync(token, cancellationToken) == TokenTypeIdentifiers.RefreshToken
                    && await tokens.GetStatusAsync(token, cancellationToken) == Statuses.Valid)
                {
                    var expiration = await tokens.GetExpirationDateAsync(token, cancellationToken);
                    if (expiration > DateTimeOffset.UtcNow && (expires == null || expiration > expires))
                    {
                        expires = expiration;
                    }
                }
            }

            // A code nobody has approved yet has no tokens, and a screen with nothing left to renew itself with has to be paired
            // again: neither is a paired screen.
            if (expires != null)
            {
                devices.Add(new PairedDevice(id, await authorizations.GetCreationDateAsync(authorization, cancellationToken), lastSeen, expires));
            }
        }
        return devices.OrderByDescending(d => d.PairedUtc).ToList();
    }
}
