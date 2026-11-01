using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace OrbitMesh.Server.Tests.Harness;

/// <summary>The client side of the authorization server for the tests: a key pair, the assertion a client signs with it, and
/// the token requests of each grant.</summary>
public static class OAuthKit
{
    public const string AssertionType = "urn:ietf:params:oauth:client-assertion-type:jwt-bearer";
    public const string TokenExchange = "urn:ietf:params:oauth:grant-type:token-exchange";
    public const string AccessTokenType = "urn:ietf:params:oauth:token-type:access_token";

    // One key pair for every Edge and client of the test servers (they are different identities with the same key).
    private static readonly RSA SharedKey = RSA.Create(2048);

    public static readonly string PublicJwk = ToPublicJwk(SharedKey);

    public static string ToPublicJwk(RSA key)
    {
        var jwk = JsonWebKeyConverter.ConvertFromRSASecurityKey(new RsaSecurityKey(key.ExportParameters(false)) { KeyId = "test-key" });
        return JsonSerializer.Serialize(new { kty = jwk.Kty, kid = jwk.Kid, use = "sig", alg = "RS256", n = jwk.N, e = jwk.E });
    }

    /// <summary>The audience of an assertion: the issuer, which the Server takes from the request.</summary>
    public static string Audience(ServerFixture server) => server.Server.BaseAddress.ToString();

    public static string Assertion(string clientId, string audience, RSA? key = null, string type = "client-authentication+jwt")
    {
        var credentials = new SigningCredentials(new RsaSecurityKey(key ?? SharedKey) { KeyId = "test-key" }, SecurityAlgorithms.RsaSha256);
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = clientId, Audience = audience, Expires = DateTime.UtcNow.AddMinutes(2), TokenType = type,
            Claims = new Dictionary<string, object> { ["sub"] = clientId, ["jti"] = Guid.NewGuid().ToString() },
            SigningCredentials = credentials
        });
    }

    public sealed record Response(int Status, JsonNode? Body, string Raw)
    {
        public string? Token => Body?["access_token"]?.GetValue<string>();

        public string? Refresh => Body?["refresh_token"]?.GetValue<string>();

        public string? Error => Body?["error"]?.GetValue<string>();
    }

    public static async Task<Response> PostAsync(HttpClient http, string path, Dictionary<string, string> form, Action<HttpRequestMessage>? configure = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new FormUrlEncodedContent(form) };
        configure?.Invoke(request);
        using var response = await http.SendAsync(request);
        var raw = await response.Content.ReadAsStringAsync();
        JsonNode? body = null;
        try { body = JsonNode.Parse(raw); } catch (JsonException) { }
        return new Response((int)response.StatusCode, body, raw);
    }

    public static Dictionary<string, string> Credentials(ServerFixture server, string clientId, RSA? key = null) => new()
    {
        ["grant_type"] = "client_credentials",
        ["client_id"] = clientId,
        ["client_assertion_type"] = AssertionType,
        ["client_assertion"] = Assertion(clientId, Audience(server), key)
    };

    public static Task<Response> ClientTokenAsync(ServerFixture server, HttpClient http, string clientId, RSA? key = null) =>
        PostAsync(http, "/connect/token", Credentials(server, clientId, key));

    public static async Task<string> TokenAsync(ServerFixture server, HttpClient http, string clientId)
    {
        var response = await ClientTokenAsync(server, http, clientId);
        Assert.True(response.Status == 200 && response.Token != null, $"No token for '{clientId}': {response.Raw}");
        return response.Token!;
    }

    /// <summary>What an Edge does for one of its packages: exchange its own access token.</summary>
    public static Task<Response> ExchangeAsync(ServerFixture server, HttpClient http, string edge, string edgeToken, string package)
    {
        var form = Credentials(server, edge);
        form["grant_type"] = TokenExchange;
        form["subject_token"] = edgeToken;
        form["subject_token_type"] = AccessTokenType;
        form["package"] = package;
        form["scope"] = "offline_access";
        return PostAsync(http, "/connect/token", form);
    }

    /// <summary>What a package does to renew: it holds no key, so it is a public client.</summary>
    public static Task<Response> RefreshAsync(HttpClient http, string refreshToken) =>
        PostAsync(http, "/connect/token", new()
        {
            ["grant_type"] = "refresh_token", ["refresh_token"] = refreshToken, ["client_id"] = "orbitmesh-package"
        });

    public static JsonObject EdgeEntry(string name, params string[] packages) => new()
    {
        ["name"] = name,
        ["publicKey"] = PublicJwk,
        ["packages"] = new JsonArray(packages.Select(p => (JsonNode)new JsonObject { ["name"] = p }).ToArray())
    };

    /// <summary>A hub connection the test keeps open (long polling, through the test server).</summary>
    public static HubConnection OpenHub(ServerFixture server, string hub, string token, string ip)
    {
        return new HubConnectionBuilder()
            .WithUrl(new Uri(server.Server.BaseAddress, $"signalr/hubs/{hub}"), options =>
            {
                options.HttpMessageHandlerFactory = _ => server.Server.CreateHandler();
                options.Transports = HttpTransportType.LongPolling;
                options.Headers["X-Test-Remote-Ip"] = ip;
                options.AccessTokenProvider = () => Task.FromResult<string?>(token);
            })
            .Build();
    }

    public static AuthenticationHeaderValue Bearer(string token) => new("Bearer", token);
}
