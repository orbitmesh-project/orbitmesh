using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.SignalR.Client;

namespace OrbitMesh;

/// <summary>An access token from the Server's authorization server, and the moment it stops being valid.</summary>
public readonly record struct AccessToken(string Value, DateTimeOffset ExpiresUtc);

/// <summary>
/// The current access token of a client (an Edge, a package) and the way to get the next one. A token is reused until a fifth
/// of its life is left, so whoever asks - a connection being (re)established, the renewal loop - always gets one that is good
/// for a while; <c>forceNew</c> asks for a fresh one now.
/// </summary>
public sealed class AccessTokenSession(Func<CancellationToken, Task<AccessToken>> obtain)
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private AccessToken current;
    private DateTimeOffset obtainedUtc;

    /// <summary>When the token currently held ends (the minimum value before the first one is obtained).</summary>
    public DateTimeOffset ExpiresUtc => current.ExpiresUtc;

    public async Task<AccessToken> GetAsync(bool forceNew = false, CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (!forceNew && current.Value != null)
            {
                var lifetime = current.ExpiresUtc - obtainedUtc;
                if (current.ExpiresUtc - DateTimeOffset.UtcNow > lifetime / 5)
                {
                    return current;
                }
            }
            current = await obtain(cancellationToken);
            obtainedUtc = DateTimeOffset.UtcNow;
            return current;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Seeds the session with a token obtained elsewhere (the one an Edge hands to a package it starts).</summary>
    public void Prime(AccessToken token)
    {
        current = token;
        obtainedUtc = DateTimeOffset.UtcNow;
    }
}

public static class HubConnectionTokenExtensions
{
    /// <summary>
    /// Renews the access token a connection came in with, on the open connection, at about half of the token's life: the
    /// Server (2.0 and later) tracks when each connection's token ends and closes the connection if it is not renewed in
    /// time. Nothing is disconnected and nothing is lost by renewing. Runs until <paramref name="cancellationToken"/> ends.
    /// </summary>
    public static async Task KeepTokenFreshAsync(this HubConnection connection, AccessTokenSession session, Action<string, Exception?> log, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var remaining = session.ExpiresUtc - DateTimeOffset.UtcNow;
                await Task.Delay(remaining > TimeSpan.FromSeconds(2) ? remaining / 2 : TimeSpan.FromSeconds(1), cancellationToken);
                if (connection.State != HubConnectionState.Connected)
                {
                    await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
                    continue;
                }
                var fresh = await session.GetAsync(forceNew: true, cancellationToken);
                await connection.InvokeAsync<long>("Reauthenticate", fresh.Value, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                // The Server closes the connection at the end of the token if this keeps failing; the reconnection then
                // negotiates with a new one. Try again soon rather than waiting for half of a life that may be nearly over.
                log("Could not renew the access token on the open connection - will try again.", ex);
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }

    /// <summary>
    /// Starts the connection again, for as long as <paramref name="shouldRun"/> says so, each time it closes. SignalR's own
    /// automatic reconnect covers a connection that was cut; one the <i>server</i> closed (its token ended, its Edge was
    /// removed from the configuration) is a clean close that it leaves alone - and a client that gives up after one refusal
    /// stays dead for good. <paramref name="afterStart"/> runs after each successful restart (registering again, resubscribing).
    /// </summary>
    public static void ReconnectWhenClosed(this HubConnection connection, Func<bool> shouldRun, TimeSpan delay, Func<Task> afterStart, Action<string, Exception?> log)
    {
        connection.Closed += async _ =>
        {
            // The pause grows (up to a minute) while the Server keeps refusing: an Edge that was removed from the configuration
            // must not hammer it - every refusal counts toward the lock-out of the address.
            var pause = delay;
            while (shouldRun())
            {
                try
                {
                    await Task.Delay(pause);
                    if (!shouldRun())
                    {
                        return;
                    }
                    await connection.StartAsync();
                    log("Reconnected to the OrbitMesh server.", null);
                    await afterStart();
                    return;
                }
                catch (Exception ex)
                {
                    pause = TimeSpan.FromSeconds(Math.Min(60, pause.TotalSeconds * 2));
                    log($"Unable to reconnect, trying again in {pause.TotalSeconds:0} seconds.", ex);
                }
            }
        };
    }
}

/// <summary>Well-known client ids of the Server's authorization server.</summary>
public static class OrbitMeshClientIds
{
    /// <summary>The public client every package's tokens are issued to (it holds no key of its Edge's to authenticate with).</summary>
    public const string Package = "orbitmesh-package";
}

/// <summary>
/// What an Edge hands to a package it starts, in the <see cref="EnvironmentVariable"/> environment variable (not on the
/// command line, where any local user could read it): the package's first access token and the refresh token it renews
/// itself with afterwards.
/// </summary>
public sealed record PackageTokenBundle(string AccessToken, string RefreshToken, DateTimeOffset ExpiresUtc)
{
    public const string EnvironmentVariable = "ORBITMESH_PACKAGE_TOKENS";

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static PackageTokenBundle? FromEnvironment()
    {
        var raw = Environment.GetEnvironmentVariable(EnvironmentVariable);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }
        try
        {
            var bundle = JsonSerializer.Deserialize<PackageTokenBundle>(raw, Json);
            return bundle is { AccessToken.Length: > 0, RefreshToken.Length: > 0 } ? bundle : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>A package's way to keep its access token valid: renew it with the refresh token the Edge gave it (the Server rotates
/// the refresh token on every use). Nothing here needs a key of the Edge's.</summary>
public sealed class PackageTokenClient
{
    private readonly HttpClient http;
    private readonly string tokenEndpoint;
    private string refreshToken;

    public PackageTokenClient(HttpClient http, string serverUri, PackageTokenBundle initial)
    {
        this.http = http;
        tokenEndpoint = serverUri.TrimEnd('/') + "/connect/token";
        refreshToken = initial.RefreshToken;
        Session = new AccessTokenSession(RenewAsync);
        Session.Prime(new AccessToken(initial.AccessToken, initial.ExpiresUtc));
    }

    public AccessTokenSession Session { get; }

    private async Task<AccessToken> RenewAsync(CancellationToken cancellationToken)
    {
        using var response = await http.PostAsync(tokenEndpoint, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refreshToken,
            ["client_id"] = OrbitMeshClientIds.Package
        }), cancellationToken);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<TokenResponse>(cancellationToken)
            ?? throw new InvalidOperationException("The token endpoint answered with nothing.");
        if (!string.IsNullOrEmpty(body.RefreshToken))
        {
            refreshToken = body.RefreshToken;
        }
        return new AccessToken(body.AccessToken, DateTimeOffset.UtcNow.AddSeconds(body.ExpiresIn));
    }

    private sealed class TokenResponse
    {
        [JsonPropertyName("access_token")]
        public string AccessToken { get; set; } = string.Empty;

        [JsonPropertyName("refresh_token")]
        public string? RefreshToken { get; set; }

        [JsonPropertyName("expires_in")]
        public int ExpiresIn { get; set; }
    }
}
