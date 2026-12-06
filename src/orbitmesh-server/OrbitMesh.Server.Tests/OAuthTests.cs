using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using OrbitMesh.Server.OAuth;
using OrbitMesh.Server.Services;
using OrbitMesh.Server.Tests.Harness;

namespace OrbitMesh.Server.Tests;

/// <summary>A server whose Edges and clients authenticate with key pairs instead of AccessKeys. Access tokens last one minute
/// (the shortest the Server allows), so that the tests that wait for an expiry do not wait long.</summary>
public class OAuthServer : ServerFixture
{
    public const string Edge = "edge-key";
    public const string EdgeRevoked = "edge-revoke";
    public const string EdgeOther = "edge-other";
    public const string Package = "weather";
    public const string Script = "script-key";
    public const string Kiosk = "kiosk-hall";

    protected override void Customize(JsonObject orbitmesh)
    {
        var edges = (JsonArray)orbitmesh["edges"]!;
        var main = OAuthKit.EdgeEntry(Edge, Package, "off-package");
        ((JsonObject)((JsonArray)main["packages"]!)[1]!)["enable"] = false;
        edges.Add(main);
        edges.Add(OAuthKit.EdgeEntry(EdgeRevoked, Package));
        edges.Add(OAuthKit.EdgeEntry(EdgeOther, Package));

        ((JsonObject)orbitmesh["auth"]!)["oauth"] = new JsonObject
        {
            ["accessTokenMinutes"] = 1,
            ["refreshTokenReuseLeewaySeconds"] = 3, // short, so that the test that waits for it to pass does not wait long
            ["clients"] = new JsonArray
            {
                new JsonObject { ["clientId"] = Script, ["publicKey"] = OAuthKit.PublicJwk, ["scopes"] = new JsonArray(OrbitMeshScope.EdgesRead) },
                new JsonObject { ["clientId"] = Kiosk, ["allowDeviceFlow"] = true, ["scopes"] = new JsonArray(OrbitMeshScope.TelemetryRead) }
            }
        };
    }
}

/// <summary>The authorization server: who gets a token, what the token opens, and when it stops opening it.</summary>
public sealed class OAuthTests(OAuthServer server) : IClassFixture<OAuthServer>
{
    // --- Getting a token

    [Fact]
    public async Task An_edge_gets_a_token_with_nothing_but_its_private_key()
    {
        var http = server.CreateApi().Http;

        var response = await OAuthKit.ClientTokenAsync(server, http, OAuthServer.Edge);

        Assert.Equal(200, response.Status);
        Assert.NotNull(response.Token);
        var jwt = new JsonWebToken(response.Token);
        Assert.Equal("at+jwt", jwt.Typ);
        Assert.Equal(OAuthServer.Edge, jwt.Subject);
        Assert.Equal("edge", jwt.GetClaim(OAuthClaims.Kind).Value);
        Assert.Equal(OAuthServer.Edge, jwt.GetClaim(OAuthClaims.Edge).Value);
        Assert.Contains(OAuthClaims.Audience, jwt.Audiences);
        Assert.True(jwt.ValidTo - DateTime.UtcNow <= TimeSpan.FromMinutes(1.1), "the token should live about a minute");
    }

    [Fact]
    public async Task An_assertion_signed_with_another_key_gets_nothing()
    {
        var http = server.CreateApi().Http;
        using var stranger = RSA.Create(2048);

        var response = await OAuthKit.ClientTokenAsync(server, http, OAuthServer.Edge, stranger);

        Assert.Equal(401, response.Status);
        Assert.Equal("invalid_client", response.Error);
    }

    [Fact]
    public async Task A_client_that_is_not_configured_gets_nothing()
    {
        var response = await OAuthKit.ClientTokenAsync(server, server.CreateApi().Http, "nobody");

        Assert.True(response.Status is 400 or 401, response.Raw);
        Assert.NotNull(response.Error);
    }

    [Fact]
    public async Task An_assertion_for_another_audience_is_refused()
    {
        var http = server.CreateApi().Http;
        var form = OAuthKit.Credentials(server, OAuthServer.Edge);
        form["client_assertion"] = OAuthKit.Assertion(OAuthServer.Edge, "http://elsewhere.example/");

        var response = await OAuthKit.PostAsync(http, "/connect/token", form);

        Assert.True(response.Status >= 400, response.Raw);
        Assert.Null(response.Token);
    }

    [Fact]
    public async Task Repeated_failures_lock_the_address_out_like_wrong_access_keys_do()
    {
        var api = server.CreateApi();
        using var stranger = RSA.Create(2048);
        for (var i = 0; i < 10; i++)
        {
            await OAuthKit.ClientTokenAsync(server, api.Http, OAuthServer.Edge, stranger);
        }

        var response = await OAuthKit.ClientTokenAsync(server, api.Http, OAuthServer.Edge);

        Assert.Equal(429, response.Status);
    }

    // --- What a token opens

    [Fact]
    public async Task An_edge_token_opens_the_edge_hub_without_naming_itself()
    {
        var token = await OAuthKit.TokenAsync(server, server.CreateApi().Http, OAuthServer.Edge);

        Assert.True(await HubProbe.ConnectsAsync(server, OrbitMeshHubNames.Edge, Caller.Bearer(token)));
    }

    [Fact]
    public async Task An_edge_token_cannot_be_used_to_pose_as_another_edge()
    {
        var token = await OAuthKit.TokenAsync(server, server.CreateApi().Http, OAuthServer.Edge);

        Assert.False(await HubProbe.ConnectsAsync(server, OrbitMeshHubNames.Edge, Caller.Bearer(token, OAuthServer.EdgeOther, OrbitMeshDefaultNames.EdgePackageName)));
        Assert.False(await HubProbe.ConnectsAsync(server, OrbitMeshHubNames.Edge, Caller.Bearer(token, "edge-a", OrbitMeshDefaultNames.EdgePackageName)));
    }

    [Fact]
    public async Task An_edge_token_is_not_a_package()
    {
        var token = await OAuthKit.TokenAsync(server, server.CreateApi().Http, OAuthServer.Edge);

        Assert.False(await HubProbe.ConnectsAsync(server, OrbitMeshHubNames.OrbitMesh, Caller.Bearer(token)));
        Assert.False(await HubProbe.ConnectsAsync(server, OrbitMeshHubNames.OrbitMesh, Caller.Bearer(token, OAuthServer.Edge, OAuthServer.Package)));
    }

    [Fact]
    public async Task A_client_token_works_at_the_consoles_doors_with_its_own_scopes()
    {
        var api = server.CreateApi();
        var token = await OAuthKit.TokenAsync(server, api.Http, OAuthServer.Script);

        using var edges = await api.GetAsync("rest/management/edges", Caller.Bearer(token));
        using var credentials = await api.GetAsync("rest/management/credentials", Caller.Bearer(token));
        using var consumer = await api.GetAsync(Doors.ConsumerGate, Caller.Bearer(token));

        Assert.Equal(HttpStatusCode.OK, edges.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, credentials.StatusCode);
        Assert.Equal(HttpStatusCode.OK, consumer.StatusCode);
    }

    [Fact]
    public async Task A_client_token_is_never_an_edge_or_a_package()
    {
        var token = await OAuthKit.TokenAsync(server, server.CreateApi().Http, OAuthServer.Script);

        Assert.False(await HubProbe.ConnectsAsync(server, OrbitMeshHubNames.Edge, Caller.Bearer(token)));
        Assert.False(await HubProbe.ConnectsAsync(server, OrbitMeshHubNames.Edge, Caller.Bearer(token, OAuthServer.Edge, OrbitMeshDefaultNames.EdgePackageName)));
        Assert.False(await HubProbe.ConnectsAsync(server, OrbitMeshHubNames.OrbitMesh, Caller.Bearer(token, OAuthServer.Edge, OAuthServer.Package)));
    }

    [Fact]
    public async Task An_access_key_still_works_beside_the_tokens()
    {
        var api = server.CreateApi();

        using var response = await api.GetAsync(Doors.ManagementGate, Caller.Bearer(Accounts.MachineAll.Key));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    // --- A package's token, obtained by its Edge

    [Fact]
    public async Task An_edge_obtains_a_token_for_one_of_its_packages_and_it_opens_the_package_hub_only()
    {
        var http = server.CreateApi().Http;
        var edgeToken = await OAuthKit.TokenAsync(server, http, OAuthServer.Edge);

        var exchange = await OAuthKit.ExchangeAsync(server, http, OAuthServer.Edge, edgeToken, OAuthServer.Package);

        Assert.Equal(200, exchange.Status);
        Assert.NotNull(exchange.Refresh);
        var jwt = new JsonWebToken(exchange.Token);
        Assert.Equal($"{OAuthServer.Edge}/{OAuthServer.Package}", jwt.Subject);
        Assert.Equal("package", jwt.GetClaim(OAuthClaims.Kind).Value);
        Assert.True(await HubProbe.ConnectsAsync(server, OrbitMeshHubNames.OrbitMesh, Caller.Bearer(exchange.Token!)));
        Assert.False(await HubProbe.ConnectsAsync(server, OrbitMeshHubNames.Edge, Caller.Bearer(exchange.Token!)));
        Assert.False(await HubProbe.ConnectsAsync(server, OrbitMeshHubNames.OrbitMesh, Caller.Bearer(exchange.Token!, OAuthServer.Edge, "another-package")));
        Assert.False(await HubProbe.ConnectsAsync(server, OrbitMeshHubNames.OrbitMesh, Caller.Bearer(exchange.Token!, OAuthServer.EdgeOther, OAuthServer.Package)));
    }

    [Fact]
    public async Task An_edge_cannot_obtain_a_token_for_a_package_it_does_not_have_or_that_is_disabled()
    {
        var http = server.CreateApi().Http;
        var edgeToken = await OAuthKit.TokenAsync(server, http, OAuthServer.Edge);

        var unknown = await OAuthKit.ExchangeAsync(server, http, OAuthServer.Edge, edgeToken, "nobody-home");
        var disabled = await OAuthKit.ExchangeAsync(server, http, OAuthServer.Edge, edgeToken, "off-package");

        Assert.True(unknown.Status >= 400 && unknown.Token == null, unknown.Raw);
        Assert.True(disabled.Status >= 400 && disabled.Token == null, disabled.Raw);
    }

    [Fact]
    public async Task One_edge_cannot_present_another_edges_token_to_get_its_packages()
    {
        var http = server.CreateApi().Http;
        var otherEdgeToken = await OAuthKit.TokenAsync(server, http, OAuthServer.EdgeOther);

        // Edge "edge-key" authenticates as itself but presents the token of "edge-other" as the subject.
        var response = await OAuthKit.ExchangeAsync(server, http, OAuthServer.Edge, otherEdgeToken, OAuthServer.Package);

        Assert.True(response.Status >= 400 && response.Token == null, response.Raw);
    }

    [Fact]
    public async Task A_client_that_is_not_an_edge_cannot_exchange_its_token_for_a_package()
    {
        var http = server.CreateApi().Http;
        var scriptToken = await OAuthKit.TokenAsync(server, http, OAuthServer.Script);

        var response = await OAuthKit.ExchangeAsync(server, http, OAuthServer.Script, scriptToken, OAuthServer.Package);

        Assert.True(response.Status >= 400 && response.Token == null, response.Raw);
    }

    [Fact]
    public async Task A_packages_refresh_token_renews_it_without_a_key_and_is_rotated()
    {
        var http = server.CreateApi().Http;
        var edgeToken = await OAuthKit.TokenAsync(server, http, OAuthServer.Edge);
        var first = await OAuthKit.ExchangeAsync(server, http, OAuthServer.Edge, edgeToken, OAuthServer.Package);

        var renewed = await OAuthKit.RefreshAsync(http, first.Refresh!);

        Assert.Equal(200, renewed.Status);
        Assert.NotEqual(first.Refresh, renewed.Refresh);
        Assert.True(await HubProbe.ConnectsAsync(server, OrbitMeshHubNames.OrbitMesh, Caller.Bearer(renewed.Token!)));
    }

    [Fact]
    public async Task A_refresh_token_used_twice_ends_the_whole_chain()
    {
        var http = server.CreateApi().Http;
        var edgeToken = await OAuthKit.TokenAsync(server, http, OAuthServer.Edge);
        var first = await OAuthKit.ExchangeAsync(server, http, OAuthServer.Edge, edgeToken, OAuthServer.Package);
        var second = await OAuthKit.RefreshAsync(http, first.Refresh!);
        await Task.Delay(TimeSpan.FromSeconds(4)); // past the leeway of this server (3 seconds)

        var replay = await OAuthKit.RefreshAsync(http, first.Refresh!);
        var afterReplay = await OAuthKit.RefreshAsync(http, second.Refresh!);

        Assert.True(replay.Status >= 400, "a redeemed refresh token must not work again");
        Assert.True(afterReplay.Status >= 400, "the whole chain should have been revoked");
    }

    [Fact]
    public async Task A_renewal_whose_answer_was_lost_can_be_tried_again_without_ending_the_chain()
    {
        var http = server.CreateApi().Http;
        var edgeToken = await OAuthKit.TokenAsync(server, http, OAuthServer.Edge);
        var first = await OAuthKit.ExchangeAsync(server, http, OAuthServer.Edge, edgeToken, OAuthServer.Package);
        var lost = await OAuthKit.RefreshAsync(http, first.Refresh!); // the Server answered, the client never saw it

        var retry = await OAuthKit.RefreshAsync(http, first.Refresh!);
        Assert.Equal(200, retry.Status);
        Assert.False(string.IsNullOrEmpty(retry.Refresh), "the retry must come back with a refresh token to carry on with");
        var onward = await OAuthKit.RefreshAsync(http, retry.Refresh!);

        Assert.Equal(200, onward.Status);
    }

    // --- Tokens that are not what they look like

    private static string Forge(OAuthKeyMaterial keys, Action<SecurityTokenDescriptor>? change = null, SecurityKey? signWith = null, string? typ = "at+jwt")
    {
        var descriptor = new SecurityTokenDescriptor
        {
            TokenType = typ, Audience = OAuthClaims.Audience, Expires = DateTime.UtcNow.AddMinutes(5), NotBefore = DateTime.UtcNow.AddMinutes(-1),
            Claims = new Dictionary<string, object>
            {
                ["sub"] = OAuthServer.Edge, [OAuthClaims.Kind] = "edge", [OAuthClaims.Edge] = OAuthServer.Edge
            },
            SigningCredentials = new SigningCredentials(signWith ?? keys.SigningKey, SecurityAlgorithms.RsaSha256)
        };
        change?.Invoke(descriptor);
        return new JsonWebTokenHandler().CreateToken(descriptor);
    }

    [Fact]
    public void The_validator_accepts_a_good_token_and_refuses_every_forgery()
    {
        var validator = server.Services.GetRequiredService<OAuthTokenValidator>();
        var keys = server.Services.GetRequiredService<OAuthKeyMaterial>();
        using var stranger = RSA.Create(2048);

        Assert.NotNull(validator.Validate(Forge(keys)));
        Assert.Null(validator.Validate(Forge(keys, d => { d.Expires = DateTime.UtcNow.AddSeconds(-5); d.NotBefore = DateTime.UtcNow.AddMinutes(-5); })));
        Assert.Null(validator.Validate(Forge(keys, signWith: new RsaSecurityKey(stranger))));
        Assert.Null(validator.Validate(Forge(keys, d => d.Audience = "somebody-else")));
        Assert.Null(validator.Validate(Forge(keys, typ: "JWT")));
        Assert.Null(validator.Validate(Forge(keys, d => d.Claims![OAuthClaims.Kind] = "root")));
        Assert.Null(validator.Validate(Forge(keys, d => d.Claims![OAuthClaims.Edge] = "an-edge-that-does-not-exist")));
        Assert.Null(validator.Validate("not.a.token"));
        Assert.Null(validator.Validate(null));
    }

    [Fact]
    public async Task A_token_with_a_flipped_character_opens_nothing()
    {
        var api = server.CreateApi();
        var token = await OAuthKit.TokenAsync(server, api.Http, OAuthServer.Script);
        var tampered = token[..^3] + (token[^3] == 'A' ? 'B' : 'A') + token[^2..];

        using var response = await api.GetAsync("rest/management/edges", Caller.Bearer(tampered));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    // --- The configuration is the authority

    [Fact]
    public async Task Removing_an_edges_key_ends_its_tokens_at_once_and_stops_it_getting_new_ones()
    {
        var http = server.CreateApi().Http;
        var edgeToken = await OAuthKit.TokenAsync(server, http, OAuthServer.EdgeRevoked);
        var exchange = await OAuthKit.ExchangeAsync(server, http, OAuthServer.EdgeRevoked, edgeToken, OAuthServer.Package);
        Assert.True(await HubProbe.ConnectsAsync(server, OrbitMeshHubNames.Edge, Caller.Bearer(edgeToken)));
        Assert.True(await HubProbe.ConnectsAsync(server, OrbitMeshHubNames.OrbitMesh, Caller.Bearer(exchange.Token!)));

        server.Services.GetRequiredService<IOrbitMeshConfigWriter>().Update(cfg =>
            cfg.Edges.First(e => e.Name == OAuthServer.EdgeRevoked).PublicKey = null);
        await ServerFixture.EventuallyAsync(() => server.Options.CurrentValue.Edges.First(e => e.Name == OAuthServer.EdgeRevoked).PublicKey == null, "the change should have been loaded");

        Assert.False(await HubProbe.ConnectsAsync(server, OrbitMeshHubNames.Edge, Caller.Bearer(edgeToken)));
        Assert.False(await HubProbe.ConnectsAsync(server, OrbitMeshHubNames.OrbitMesh, Caller.Bearer(exchange.Token!)));
        var refreshed = await OAuthKit.RefreshAsync(http, exchange.Refresh!);
        Assert.True(refreshed.Status >= 400 && refreshed.Token == null, "its package could still renew: " + refreshed.Raw);
        await ServerFixture.EventuallyAsync(() => OAuthKit.ClientTokenAsync(server, http, OAuthServer.EdgeRevoked).GetAwaiter().GetResult().Status >= 400, "the edge should no longer get tokens");
    }

    // --- Renewing on the open connection

    [Fact]
    public async Task A_connection_renews_its_token_on_the_open_connection_for_the_same_identity_only()
    {
        var api = server.CreateApi();
        var http = api.Http;
        var token = await OAuthKit.TokenAsync(server, http, OAuthServer.Edge);
        await using var connection = OAuthKit.OpenHub(server, OrbitMeshHubNames.Edge, token, api.Ip);
        await connection.StartAsync();

        var fresh = await OAuthKit.TokenAsync(server, http, OAuthServer.Edge);
        var expiry = await connection.InvokeAsync<long>("Reauthenticate", fresh);
        var someoneElse = await OAuthKit.TokenAsync(server, http, OAuthServer.EdgeOther);

        Assert.True(expiry >= new DateTimeOffset(new JsonWebToken(token).ValidTo, TimeSpan.Zero).ToUnixTimeSeconds());
        await Assert.ThrowsAsync<HubException>(() => connection.InvokeAsync<long>("Reauthenticate", someoneElse));
        await Assert.ThrowsAsync<HubException>(() => connection.InvokeAsync<long>("Reauthenticate", "not-a-token"));
        Assert.Equal(HubConnectionState.Connected, connection.State);
    }

    // --- The device flow (a screen with no keyboard)

    [Fact]
    public async Task A_screen_shows_a_code_an_administrator_approves_it_and_the_screen_acts_with_its_clients_scopes()
    {
        var api = server.CreateApi();
        var http = api.Http;
        var started = await OAuthKit.PostAsync(http, "/connect/device", new() { ["client_id"] = OAuthServer.Kiosk, ["scope"] = "offline_access" });
        Assert.Equal(200, started.Status);
        var deviceCode = started.Body!["device_code"]!.GetValue<string>();
        var userCode = started.Body["user_code"]!.GetValue<string>();

        Task<OAuthKit.Response> Poll() => OAuthKit.PostAsync(http, "/connect/token", new()
        {
            ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code", ["device_code"] = deviceCode, ["client_id"] = OAuthServer.Kiosk
        });

        Assert.Equal("authorization_pending", (await Poll()).Error);

        // Somebody who is not an administrator cannot approve it.
        var viewer = await api.SignInAsync(Accounts.Viewer.Name, Accounts.Viewer.Password);
        var refused = await OAuthKit.PostAsync(http, "/connect/verify", new() { ["user_code"] = userCode }, r => AsConsole(r, viewer));
        Assert.True(refused.Status is 401 or 403, refused.Raw);

        var admin = await api.SignInAsync(Accounts.Admin.Name, Accounts.Admin.Password);
        var approved = await OAuthKit.PostAsync(http, "/connect/verify", new() { ["user_code"] = userCode }, r => AsConsole(r, admin));
        Assert.True(approved.Status is >= 200 and < 300, approved.Raw);

        await Task.Delay(TimeSpan.FromSeconds(6)); // the polling interval the Server asks for
        var tokens = await Poll();
        Assert.Equal(200, tokens.Status);

        using var consumer = await api.GetAsync(Doors.ConsumerGate, Caller.Bearer(tokens.Token!));
        using var management = await api.GetAsync("rest/management/edges", Caller.Bearer(tokens.Token!));
        Assert.Equal(HttpStatusCode.OK, consumer.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, management.StatusCode); // telemetry:read only

        var renewed = await OAuthKit.PostAsync(http, "/connect/token", new()
        {
            ["grant_type"] = "refresh_token", ["refresh_token"] = tokens.Refresh!, ["client_id"] = OAuthServer.Kiosk
        });
        Assert.Equal(200, renewed.Status);
    }

    [Fact]
    public async Task A_paired_screen_is_listed_and_ending_its_pairing_stops_it_renewing()
    {
        var api = server.CreateApi();
        var http = api.Http;
        var admin = await api.SignInAsync(Accounts.Admin.Name, Accounts.Admin.Password);
        var started = await OAuthKit.PostAsync(http, "/connect/device", new() { ["client_id"] = OAuthServer.Kiosk, ["scope"] = "offline_access" });
        var deviceCode = started.Body!["device_code"]!.GetValue<string>();
        var userCode = started.Body["user_code"]!.GetValue<string>();

        async Task<JsonNode?> Kiosk()
        {
            using var response = await api.GetAsync("rest/management/oauth/clients", Caller.Session(admin));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var clients = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsArray();
            return clients.Single(c => (string?)c!["ClientId"] == OAuthServer.Kiosk);
        }

        // A code nobody has approved is not a paired screen (other tests of this class pair some of their own).
        async Task<List<string>> Paired() => (await Kiosk())!["Devices"]!.AsArray().Select(d => (string)d!["Id"]!).ToList();
        var before = await Paired();

        var approved = await OAuthKit.PostAsync(http, "/connect/verify", new() { ["user_code"] = userCode }, r => AsConsole(r, admin));
        Assert.True(approved.Status is >= 200 and < 300, approved.Raw);
        await Task.Delay(TimeSpan.FromSeconds(6)); // the polling interval the Server asks for
        var tokens = await OAuthKit.PostAsync(http, "/connect/token", new()
        {
            ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code", ["device_code"] = deviceCode, ["client_id"] = OAuthServer.Kiosk
        });
        Assert.Equal(200, tokens.Status);

        var listed = (await Kiosk())!;
        Assert.True((bool)listed["AllowDeviceFlow"]!);
        var added = listed["Devices"]!.AsArray().Where(d => !before.Contains((string)d!["Id"]!)).ToList();
        var device = Assert.Single(added)!;
        Assert.NotNull(device["PairedUtc"]);
        Assert.NotNull(device["ExpiresUtc"]);

        // A screen nobody sits in front of renews itself for the device lifetime (30 days), not the 24 hours of the others - and
        // keeps doing so each time it renews.
        DateTimeOffset Expires(JsonNode? d) => DateTimeOffset.Parse((string)d!["ExpiresUtc"]!);
        Assert.True(Expires(device) > DateTimeOffset.UtcNow.AddDays(29), "a paired screen should hold its pairing for the device lifetime");
        var renewedOnce = await OAuthKit.PostAsync(http, "/connect/token", new()
        {
            ["grant_type"] = "refresh_token", ["refresh_token"] = tokens.Refresh!, ["client_id"] = OAuthServer.Kiosk
        });
        Assert.Equal(200, renewedOnce.Status);
        var afterRenewal = (await Kiosk())!["Devices"]!.AsArray().Single(d => (string)d!["Id"]! == (string)device["Id"]!);
        Assert.True(Expires(afterRenewal) > DateTimeOffset.UtcNow.AddDays(29), "renewing must not shorten the pairing");

        using var ended = await api.SendAsync(HttpMethod.Delete, $"rest/management/oauth/devices/{device["Id"]}", Caller.Session(admin));
        Assert.Equal(HttpStatusCode.OK, ended.StatusCode);
        Assert.Equal(before, await Paired());

        var renewed = await OAuthKit.PostAsync(http, "/connect/token", new()
        {
            ["grant_type"] = "refresh_token", ["refresh_token"] = renewedOnce.Body!["refresh_token"]!.GetValue<string>(), ["client_id"] = OAuthServer.Kiosk
        });
        Assert.Equal(400, renewed.Status);
    }

    [Fact]
    public async Task Pairings_are_for_whoever_manages_credentials_and_only_for_screens()
    {
        var api = server.CreateApi();
        var reader = await api.SignInAsync(Accounts.RoleViewer.Name, Accounts.RoleViewer.Password); // looks, holds no credentials scope
        var viewer = await api.SignInAsync(Accounts.Viewer.Name, Accounts.Viewer.Password); // every read scope, but manages nothing
        var admin = await api.SignInAsync(Accounts.Admin.Name, Accounts.Admin.Password);

        using var list = await api.GetAsync("rest/management/oauth/clients", Caller.Session(reader));
        using var end = await api.SendAsync(HttpMethod.Delete, "rest/management/oauth/devices/not-a-device", Caller.Session(viewer));
        using var unknown = await api.SendAsync(HttpMethod.Delete, "rest/management/oauth/devices/not-a-device", Caller.Session(admin));

        Assert.Equal(HttpStatusCode.Forbidden, list.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, end.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [Fact]
    public async Task An_unknown_device_code_is_refused_as_not_valid_not_as_a_client_problem()
    {
        var api = server.CreateApi();
        var admin = await api.SignInAsync(Accounts.Admin.Name, Accounts.Admin.Password);

        var refused = await OAuthKit.PostAsync(api.Http, "/connect/verify", new() { ["user_code"] = "0000-0000-0000" }, r => AsConsole(r, admin));

        Assert.Equal(400, refused.Status);
        Assert.Contains("not valid, or it has expired", refused.Raw);
    }

    [Fact]
    public async Task A_client_that_may_not_use_the_device_flow_cannot_start_it()
    {
        var response = await OAuthKit.PostAsync(server.CreateApi().Http, "/connect/device", new() { ["client_id"] = OAuthServer.Script });

        Assert.True(response.Status >= 400, response.Raw);
        Assert.Null(response.Body?["user_code"]);
    }

    private static void AsConsole(HttpRequestMessage request, string session)
    {
        request.Headers.TryAddWithoutValidation("EdgeName", "Management");
        request.Headers.TryAddWithoutValidation("PackageName", "test");
        request.Headers.TryAddWithoutValidation("Cookie", $"{Api.SessionCookie}={session}");
    }
}

/// <summary>A connection that comes in with a token is closed when the token ends without being renewed.</summary>
public sealed class OAuthExpiryTests(OAuthServer server) : IClassFixture<OAuthServer>
{
    [Fact]
    public async Task A_connection_whose_token_runs_out_is_closed()
    {
        var api = server.CreateApi();
        var token = await OAuthKit.TokenAsync(server, api.Http, OAuthServer.Edge);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var connection = OAuthKit.OpenHub(server, OrbitMeshHubNames.Edge, token, api.Ip);
        connection.Closed += _ => { closed.TrySetResult(); return Task.CompletedTask; };
        await connection.StartAsync();

        var finished = await Task.WhenAny(closed.Task, Task.Delay(TimeSpan.FromSeconds(80)));

        Assert.Same(closed.Task, finished);
    }
}

/// <summary>... and one that renews in time stays open past the end of the token it came in with.</summary>
public sealed class OAuthRenewalTests(OAuthServer server) : IClassFixture<OAuthServer>
{
    [Fact]
    public async Task A_connection_that_renews_in_time_outlives_its_first_token()
    {
        var api = server.CreateApi();
        var first = await OAuthKit.TokenAsync(server, api.Http, OAuthServer.EdgeOther);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var connection = OAuthKit.OpenHub(server, OrbitMeshHubNames.Edge, first, api.Ip);
        connection.Closed += _ => { closed.TrySetResult(); return Task.CompletedTask; };
        await connection.StartAsync();

        await Task.Delay(TimeSpan.FromSeconds(30));
        await connection.InvokeAsync<long>("Reauthenticate", await OAuthKit.TokenAsync(server, api.Http, OAuthServer.EdgeOther));
        await Task.Delay(TimeSpan.FromSeconds(40)); // past the end of the first token (60 s)

        Assert.False(closed.Task.IsCompleted, "the connection was closed although its token had been renewed");
        Assert.Equal(HubConnectionState.Connected, connection.State);
    }
}
