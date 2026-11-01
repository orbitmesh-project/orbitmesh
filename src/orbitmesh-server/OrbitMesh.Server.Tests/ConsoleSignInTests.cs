using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Web;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using OrbitMesh.Server.OAuth;
using OrbitMesh.Server.Services;
using OrbitMesh.Server.Tests.Harness;

namespace OrbitMesh.Server.Tests;

/// <summary>A Server that also serves a Console (a single-page application under /console), and knows of one hosted elsewhere.</summary>
public class ConsoleOAuthServer : ServerFixture
{
    /// <summary>The callback of the Console this Server serves: not listed anywhere, learned on its first sign-in.</summary>
    public const string OwnCallback = "http://localhost/console/signin-callback";

    /// <summary>The callback of a Console hosted on another site: listed in the configuration.</summary>
    public const string ExternalCallback = "https://console.example.com/signin-callback";

    protected override void Customize(JsonObject orbitmesh)
    {
        var folder = Path.Combine(ContentRoot, "console");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "index.html"), "<!doctype html><title>console</title>");
        ((JsonArray)orbitmesh["fileServers"]!).Add(new JsonObject { ["enable"] = true, ["path"] = "/console", ["physicalPath"] = folder, ["isSpa"] = true });
        ((JsonObject)orbitmesh["auth"]!)["oauth"] = new JsonObject { ["consoleRedirectUris"] = new JsonArray(ExternalCallback) };
    }
}

/// <summary>A person signing in to the Console (a browser application): the authorization-code flow with PKCE, the sign-in page,
/// and what the resulting token is - a proof that the person's session exists, ending with it.</summary>
public sealed class ConsoleSignInTests(ConsoleOAuthServer server) : IClassFixture<ConsoleOAuthServer>
{
    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static string NewVerifier() => Base64Url(RandomNumberGenerator.GetBytes(32));

    private static string ChallengeOf(string verifier) => Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    private static Task<HttpResponseMessage> AuthorizeAsync(Api api, string? loginCookie, string redirect, string? challenge, string state = "state-1")
    {
        var query = new Dictionary<string, string?>
        {
            ["client_id"] = OAuthSetup.ConsoleClientId, ["response_type"] = "code", ["redirect_uri"] = redirect,
            ["scope"] = "offline_access", ["state"] = state,
            ["code_challenge"] = challenge, ["code_challenge_method"] = challenge == null ? null : "S256"
        };
        var url = "/connect/authorize?" + string.Join("&", query.Where(p => p.Value != null).Select(p => $"{p.Key}={Uri.EscapeDataString(p.Value!)}"));
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (loginCookie != null)
        {
            request.Headers.TryAddWithoutValidation("Cookie", $"orbitmesh_login={loginCookie}");
        }
        return api.Http.SendAsync(request);
    }

    private static string? CodeIn(HttpResponseMessage response) =>
        response.Headers.Location is { IsAbsoluteUri: true } location ? HttpUtility.ParseQueryString(location.Query)["code"] : null;

    private static Task<OAuthKit.Response> RedeemAsync(Api api, string code, string redirect, string verifier) =>
        OAuthKit.PostAsync(api.Http, "/connect/token", new()
        {
            ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = redirect,
            ["client_id"] = OAuthSetup.ConsoleClientId, ["code_verifier"] = verifier
        });

    /// <summary>Signs <paramref name="account"/> in on the sign-in page's API and walks the whole flow, as the Console does.</summary>
    private async Task<(Api Api, string Session, OAuthKit.Response Tokens)> SignedInAsync(HumanAccount account, string redirect = ConsoleOAuthServer.OwnCallback)
    {
        var api = server.CreateApi();
        var session = await api.SignInAsync(account.Name, account.Password);
        var verifier = NewVerifier();
        using var authorized = await AuthorizeAsync(api, session, redirect, ChallengeOf(verifier));
        var code = CodeIn(authorized);
        Assert.True(code != null, $"No code: {(int)authorized.StatusCode} {authorized.Headers.Location}");
        var tokens = await RedeemAsync(api, code!, redirect, verifier);
        Assert.True(tokens.Status == 200 && tokens.Token != null, $"No token: {tokens.Raw}");
        return (api, session, tokens);
    }

    // --- The sign-in page

    [Fact]
    public async Task A_browser_that_is_not_signed_in_is_sent_to_the_sign_in_page_and_back_to_the_same_request()
    {
        var api = server.CreateApi();

        using var response = await AuthorizeAsync(api, null, ConsoleOAuthServer.OwnCallback, ChallengeOf(NewVerifier()));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var target = response.Headers.Location!.OriginalString;
        Assert.StartsWith("/connect/login?returnUrl=", target, StringComparison.Ordinal);
        var back = HttpUtility.ParseQueryString(target[(target.IndexOf('?') + 1)..])["returnUrl"]!;
        Assert.StartsWith("/connect/authorize?", back, StringComparison.Ordinal);
        Assert.Contains("client_id=" + OAuthSetup.ConsoleClientId, back, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_cookie_that_belongs_to_no_session_is_the_same_as_none()
    {
        var api = server.CreateApi();

        using var response = await AuthorizeAsync(api, "not-a-session", ConsoleOAuthServer.OwnCallback, ChallengeOf(NewVerifier()));

        Assert.StartsWith("/connect/login?returnUrl=", response.Headers.Location!.OriginalString, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_sign_in_page_is_served_with_a_strict_content_security_policy()
    {
        var api = server.CreateApi();

        using var page = await api.Http.GetAsync("/connect/login");
        using var script = await api.Http.GetAsync("/connect/login.js");

        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal("text/html", page.Content.Headers.ContentType!.MediaType);
        var policy = string.Join(";", page.Headers.GetValues("Content-Security-Policy"));
        Assert.Contains("script-src 'self'", policy, StringComparison.Ordinal);
        Assert.Contains("frame-ancestors 'none'", policy, StringComparison.Ordinal);
        Assert.DoesNotContain("<script>", await page.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, script.StatusCode);
    }

    [Fact]
    public async Task Signing_in_sets_the_login_cookie_for_the_authorization_endpoint_only()
    {
        var api = server.CreateApi();

        using var response = await api.LoginAsync(Accounts.Viewer.Name, Accounts.Viewer.Password);

        var cookie = response.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("orbitmesh_login=", StringComparison.Ordinal));
        Assert.Contains("path=/connect", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", cookie, StringComparison.OrdinalIgnoreCase);
    }

    // --- The flow

    [Fact]
    public async Task A_signed_in_browser_gets_a_code_that_buys_a_token_for_that_person()
    {
        var (_, _, tokens) = await SignedInAsync(Accounts.Viewer);

        var jwt = new JsonWebToken(tokens.Token);
        Assert.Equal("at+jwt", jwt.Typ);
        Assert.Equal(Accounts.Viewer.Name, jwt.Subject);
        Assert.Equal("person", jwt.GetClaim(OAuthClaims.Kind).Value);
        Assert.NotNull(tokens.Refresh);
    }

    [Fact]
    public async Task The_state_comes_back_untouched()
    {
        var api = server.CreateApi();
        var session = await api.SignInAsync(Accounts.Viewer.Name, Accounts.Viewer.Password);

        using var response = await AuthorizeAsync(api, session, ConsoleOAuthServer.OwnCallback, ChallengeOf(NewVerifier()), state: "abc-123");

        Assert.Equal("abc-123", HttpUtility.ParseQueryString(response.Headers.Location!.Query)["state"]);
    }

    [Fact]
    public async Task A_code_buys_nothing_without_the_verifier_it_was_bound_to_and_only_once()
    {
        var api = server.CreateApi();
        var session = await api.SignInAsync(Accounts.Viewer.Name, Accounts.Viewer.Password);
        var verifier = NewVerifier();
        using var authorized = await AuthorizeAsync(api, session, ConsoleOAuthServer.OwnCallback, ChallengeOf(verifier));
        var code = CodeIn(authorized)!;

        var stolen = await RedeemAsync(api, code, ConsoleOAuthServer.OwnCallback, NewVerifier());
        var owner = await RedeemAsync(api, code, ConsoleOAuthServer.OwnCallback, verifier);
        var replay = await RedeemAsync(api, code, ConsoleOAuthServer.OwnCallback, verifier);

        Assert.True(stolen.Error == "invalid_grant", $"wrong verifier: {stolen.Status} {stolen.Raw}");
        Assert.NotNull(owner.Token);
        Assert.True(replay.Error == "invalid_grant", $"a code can be redeemed once: {replay.Status}");
    }

    [Fact]
    public async Task A_request_without_a_proof_key_is_refused()
    {
        var api = server.CreateApi();
        var session = await api.SignInAsync(Accounts.Viewer.Name, Accounts.Viewer.Password);

        using var response = await AuthorizeAsync(api, session, ConsoleOAuthServer.OwnCallback, challenge: null);

        Assert.Null(CodeIn(response));
    }

    [Theory]
    [InlineData("http://evil.example/console/signin-callback")]
    [InlineData("http://localhost/elsewhere/signin-callback")]
    [InlineData("http://localhost/console/signin-callback?next=//evil.example")]
    [InlineData("https://console.example.com.evil.example/signin-callback")]
    public async Task A_return_address_nobody_configured_is_never_redirected_to(string redirect)
    {
        var api = server.CreateApi();
        var session = await api.SignInAsync(Accounts.Viewer.Name, Accounts.Viewer.Password);

        using var response = await AuthorizeAsync(api, session, redirect, ChallengeOf(NewVerifier()));

        Assert.Null(CodeIn(response));
        Assert.True(response.Headers.Location == null || !response.Headers.Location.OriginalString.StartsWith(redirect, StringComparison.Ordinal),
            "the browser must not be sent to an address nobody registered");
    }

    [Fact]
    public async Task A_console_hosted_elsewhere_signs_in_through_the_address_listed_for_it()
    {
        var (_, _, tokens) = await SignedInAsync(Accounts.Viewer, ConsoleOAuthServer.ExternalCallback);

        Assert.NotNull(tokens.Token);
    }

    // --- What the token is

    [Fact]
    public async Task The_token_opens_the_consoles_doors_with_exactly_the_scopes_of_the_account()
    {
        var (api, _, tokens) = await SignedInAsync(Accounts.Viewer);

        using var me = await api.GetAsync("rest/auth/me", Caller.Bearer(tokens.Token!));
        using var gate = await api.GetAsync(Doors.ManagementGate, Caller.Bearer(tokens.Token!, "Management", "console"));
        using var write = await api.PostAsync("rest/management/configuration", Caller.Bearer(tokens.Token!, "Management", "console"), "{}");

        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        var body = JsonNode.Parse(await me.Content.ReadAsStringAsync())!;
        Assert.Equal(Accounts.Viewer.Name, (string)body["Name"]!);
        Assert.Equal(Accounts.ReadScopes.Order(), ((JsonArray)body["Scopes"]!).Select(s => (string)s!).Order());
        Assert.Equal(HttpStatusCode.OK, gate.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, write.StatusCode);
    }

    [Fact]
    public async Task The_token_of_a_person_is_never_an_edge_or_a_package()
    {
        var (_, _, tokens) = await SignedInAsync(Accounts.Admin);

        Assert.False(await HubProbe.ConnectsAsync(server, OrbitMeshHubNames.Edge, Caller.Bearer(tokens.Token!, "any-edge", OrbitMeshDefaultNames.EdgePackageName)));
        Assert.False(await HubProbe.ConnectsAsync(server, OrbitMeshHubNames.OrbitMesh, Caller.Bearer(tokens.Token!, "any-edge", "any-package")));
        Assert.True(await HubProbe.ConnectsAsync(server, OrbitMeshHubNames.Consumer, Caller.Bearer(tokens.Token!, "Consumer", "console")));
    }

    [Fact]
    public async Task Signing_out_with_the_token_ends_it_at_once_and_its_refresh_token_with_it()
    {
        var (api, _, tokens) = await SignedInAsync(Accounts.Viewer);

        using var loggedOut = await api.PostAsync("rest/auth/logout", Caller.Bearer(tokens.Token!, "Console"));
        using var after = await api.GetAsync(Doors.ManagementGate, Caller.Bearer(tokens.Token!, "Management", "console"));
        var refreshed = await OAuthKit.PostAsync(api.Http, "/connect/token", new()
        {
            ["grant_type"] = "refresh_token", ["refresh_token"] = tokens.Refresh!, ["client_id"] = OAuthSetup.ConsoleClientId
        });

        Assert.Equal(HttpStatusCode.OK, loggedOut.StatusCode);
        Assert.Contains(after.StatusCode, new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden });
        Assert.Equal("invalid_grant", refreshed.Error);
    }

    [Fact]
    public async Task The_refresh_token_renews_the_token_for_the_same_session()
    {
        var (api, _, tokens) = await SignedInAsync(Accounts.Viewer);

        var refreshed = await OAuthKit.PostAsync(api.Http, "/connect/token", new()
        {
            ["grant_type"] = "refresh_token", ["refresh_token"] = tokens.Refresh!, ["client_id"] = OAuthSetup.ConsoleClientId
        });

        Assert.Equal(200, refreshed.Status);
        Assert.Equal(new JsonWebToken(tokens.Token).GetClaim(OAuthClaims.Session).Value, new JsonWebToken(refreshed.Token).GetClaim(OAuthClaims.Session).Value);
        using var me = await api.GetAsync("rest/auth/me", Caller.Bearer(refreshed.Token!));
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
    }

    [Fact]
    public async Task A_password_change_elsewhere_ends_the_token_the_same_way_it_ends_the_cookie()
    {
        var (api, _, tokens) = await SignedInAsync(Accounts.ResetMe);

        server.Sessions.RevokeAllFor(Accounts.ResetMe.Name);

        using var after = await api.GetAsync("rest/auth/me", Caller.Bearer(tokens.Token!));
        Assert.Equal(HttpStatusCode.Unauthorized, after.StatusCode);
    }

    [Fact]
    public async Task An_account_disabled_after_sign_in_loses_the_token_at_once()
    {
        var (api, _, tokens) = await SignedInAsync(Accounts.DisableMe);
        using (var before = await api.GetAsync(Doors.ManagementGate, Caller.Bearer(tokens.Token!, "Management", "console")))
        {
            Assert.Equal(HttpStatusCode.OK, before.StatusCode);
        }

        server.Services.GetRequiredService<IOrbitMeshConfigWriter>().Update(cfg =>
            cfg.Credentials.First(c => c.Name == Accounts.DisableMe.Name).Enable = false);

        await ServerFixture.EventuallyAsync(() =>
            api.GetAsync(Doors.ManagementGate, Caller.Bearer(tokens.Token!, "Management", "console")).GetAwaiter().GetResult().StatusCode != HttpStatusCode.OK,
            "disabling the account should end its token");
    }

    // --- On an open connection

    private HubConnection OpenConsumer(Api api, string token) =>
        new HubConnectionBuilder()
            .WithUrl(new Uri(server.Server.BaseAddress, "signalr/hubs/ConsumerHub?EdgeName=Consumer&PackageName=console"), options =>
            {
                options.HttpMessageHandlerFactory = _ => server.Server.CreateHandler();
                options.Transports = HttpTransportType.LongPolling;
                options.Headers["X-Test-Remote-Ip"] = api.Ip;
                options.AccessTokenProvider = () => Task.FromResult<string?>(token);
            })
            .Build();

    [Fact]
    public async Task A_connection_renews_the_persons_token_and_is_closed_when_the_person_signs_out()
    {
        var (api, _, tokens) = await SignedInAsync(Accounts.Viewer);
        await using var connection = OpenConsumer(api, tokens.Token!);
        var closed = new TaskCompletionSource();
        connection.Closed += _ => { closed.TrySetResult(); return Task.CompletedTask; };
        await connection.StartAsync();

        var refreshed = await OAuthKit.PostAsync(api.Http, "/connect/token", new()
        {
            ["grant_type"] = "refresh_token", ["refresh_token"] = tokens.Refresh!, ["client_id"] = OAuthSetup.ConsoleClientId
        });
        var expiry = await connection.InvokeAsync<long>("Reauthenticate", refreshed.Token);
        Assert.True(expiry > 0);
        Assert.Equal(HubConnectionState.Connected, connection.State);

        using var loggedOut = await api.PostAsync("rest/auth/logout", Caller.Bearer(refreshed.Token!, "Console"));

        Assert.Same(closed.Task, await Task.WhenAny(closed.Task, Task.Delay(TimeSpan.FromSeconds(10))));
    }
}
