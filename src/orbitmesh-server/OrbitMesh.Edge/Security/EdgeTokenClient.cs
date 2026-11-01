using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace OrbitMesh.Edge.Security;

/// <summary>
/// An Edge's conversation with the Server's authorization server: its own access token (client credentials, proved with a
/// signed assertion) and, for each package it starts, a token obtained in exchange for it (RFC 8693) together with the refresh
/// token the package renews itself with. The Server's address and the audience of the assertion are discovered from the
/// standard <c>/.well-known/openid-configuration</c>, so a Server behind a proxy that rewrites its address still works.
/// </summary>
public sealed class EdgeTokenClient(HttpClient http, string serverUri, string edgeName, EdgeIdentityKey key)
{
    private const string AssertionType = "urn:ietf:params:oauth:client-assertion-type:jwt-bearer";
    private const string TokenExchangeGrant = "urn:ietf:params:oauth:grant-type:token-exchange";
    private const string AccessTokenType = "urn:ietf:params:oauth:token-type:access_token";

    private readonly string baseUri = serverUri.TrimEnd('/');
    private (string Issuer, string TokenEndpoint)? discovered;

    /// <summary>This Edge's own access token.</summary>
    public async Task<AccessToken> GetEdgeTokenAsync(CancellationToken cancellationToken)
    {
        var form = await ClientFormAsync("client_credentials", cancellationToken);
        return (await RequestAsync(form, cancellationToken)).ToAccessToken();
    }

    /// <summary>A token for one of this Edge's packages, in exchange for <paramref name="edgeToken"/>.</summary>
    public async Task<PackageTokenBundle> GetPackageTokensAsync(string edgeToken, string packageName, CancellationToken cancellationToken)
    {
        var form = await ClientFormAsync(TokenExchangeGrant, cancellationToken);
        form["subject_token"] = edgeToken;
        form["subject_token_type"] = AccessTokenType;
        form["package"] = packageName;
        form["scope"] = "offline_access";
        var response = await RequestAsync(form, cancellationToken);
        if (string.IsNullOrEmpty(response.RefreshToken))
        {
            throw new InvalidOperationException("The Server issued no refresh token for the package.");
        }
        return new PackageTokenBundle(response.AccessToken, response.RefreshToken, DateTimeOffset.UtcNow.AddSeconds(response.ExpiresIn));
    }

    private async Task<Dictionary<string, string>> ClientFormAsync(string grantType, CancellationToken cancellationToken)
    {
        var (issuer, _) = await DiscoverAsync(cancellationToken);
        return new Dictionary<string, string>
        {
            ["grant_type"] = grantType,
            ["client_id"] = edgeName,
            ["client_assertion_type"] = AssertionType,
            ["client_assertion"] = key.CreateClientAssertion(edgeName, issuer)
        };
    }

    private async Task<TokenResponse> RequestAsync(Dictionary<string, string> form, CancellationToken cancellationToken)
    {
        var (_, endpoint) = await DiscoverAsync(cancellationToken);
        using var response = await http.PostAsync(endpoint, new FormUrlEncodedContent(form), cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            // 401 invalid_client is also what an Edge that has not been approved yet gets: the caller treats any failure as
            // "not connected" and falls back to enrolling.
            throw new HttpRequestException($"The authorization server refused the request ({(int)response.StatusCode}): {await response.Content.ReadAsStringAsync(cancellationToken)}", null, response.StatusCode);
        }
        return await response.Content.ReadFromJsonAsync<TokenResponse>(cancellationToken)
            ?? throw new InvalidOperationException("The token endpoint answered with nothing.");
    }

    private async Task<(string Issuer, string TokenEndpoint)> DiscoverAsync(CancellationToken cancellationToken)
    {
        if (discovered is { } known)
        {
            return known;
        }
        try
        {
            var document = await http.GetFromJsonAsync<DiscoveryDocument>($"{baseUri}/.well-known/openid-configuration", cancellationToken);
            if (document is { Issuer.Length: > 0, TokenEndpoint.Length: > 0 })
            {
                discovered = (document.Issuer, document.TokenEndpoint);
                return discovered.Value;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException)
        {
            // Not reachable yet: the default below is right unless a proxy rewrites the address, and is not remembered.
        }
        return (baseUri + "/", baseUri + "/connect/token");
    }

    private sealed class DiscoveryDocument
    {
        [JsonPropertyName("issuer")]
        public string? Issuer { get; set; }

        [JsonPropertyName("token_endpoint")]
        public string? TokenEndpoint { get; set; }
    }

    private sealed class TokenResponse
    {
        [JsonPropertyName("access_token")]
        public string AccessToken { get; set; } = string.Empty;

        [JsonPropertyName("refresh_token")]
        public string? RefreshToken { get; set; }

        [JsonPropertyName("expires_in")]
        public int ExpiresIn { get; set; }

        public AccessToken ToAccessToken() => new(AccessToken, DateTimeOffset.UtcNow.AddSeconds(ExpiresIn));
    }
}
