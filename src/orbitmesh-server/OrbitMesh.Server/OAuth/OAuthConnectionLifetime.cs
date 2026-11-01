using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;
using OrbitMesh.Server.Hubs;

namespace OrbitMesh.Server.OAuth;

/// <summary>
/// A hub connection is authorized once, when it is negotiated, but an access token lives only minutes. This keeps the two
/// honest for the connections that came in with a token: the connection <b>renews the token on the open connection</b>
/// (the hubs' <c>Reauthenticate</c> method, called by the client at about half the token's life - no disconnection, nothing
/// lost), and a connection whose token ran out, or whose Edge, package or client was removed from the configuration, is
/// closed - within half a second. Connections that came in with an AccessKey or a session cookie are not tracked.
/// </summary>
public sealed class OAuthConnectionLifetime(OAuthTokenValidator validator, ILogger<OAuthConnectionLifetime> logger) : BackgroundService
{
    private sealed class Entry(HubCallerContext context, OAuthIdentity identity)
    {
        public HubCallerContext Context { get; } = context;

        public OAuthIdentity Identity { get; set; } = identity;
    }

    private readonly ConcurrentDictionary<string, Entry> connections = new();

    /// <summary>Starts watching a connection that presented an access token (the metadata of the connection has been captured).</summary>
    public void Track(HubCallerContext context)
    {
        if (validator.Validate(context.GetAccessKey()) is { } identity)
        {
            connections[context.ConnectionId] = new Entry(context, identity);
        }
    }

    public void Untrack(string connectionId) => connections.TryRemove(connectionId, out _);

    /// <summary>The hubs' <c>Reauthenticate</c>: replaces the connection's token with a fresh one for the <i>same</i> identity.
    /// Returns the new expiry (Unix seconds), or null when the token is not valid, is for someone else, or the connection
    /// never came in with a token.</summary>
    public long? Renew(HubCallerContext context, string? newToken)
    {
        if (!connections.TryGetValue(context.ConnectionId, out var entry)
            || validator.Validate(newToken) is not { } fresh
            || !string.Equals(fresh.Subject, entry.Identity.Subject, StringComparison.Ordinal)
            || !string.Equals(fresh.SessionId, entry.Identity.SessionId, StringComparison.Ordinal))
        {
            return null;
        }
        entry.Identity = fresh;
        context.Items[OrbitMeshHeaderNames.AccessKey] = newToken;
        return fresh.ExpiresUtc.ToUnixTimeSeconds();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(500), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            foreach (var (connectionId, entry) in connections)
            {
                var expired = entry.Identity.ExpiresUtc <= DateTimeOffset.UtcNow;
                if (expired || !validator.StillConfigured(entry.Identity))
                {
                    connections.TryRemove(connectionId, out _);
                    logger.LogInformation("Closing the connection of '{Subject}': {Reason}.", entry.Identity.Subject.ForLog(),
                        expired ? "its access token ended without being renewed" : "it is no longer configured");
                    entry.Context.Abort();
                }
            }
        }
    }
}
