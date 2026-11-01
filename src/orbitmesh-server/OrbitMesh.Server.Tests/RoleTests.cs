using System.Net;
using System.Text.Json.Nodes;
using OrbitMesh.Server.Configuration;
using OrbitMesh.Server.Services;
using OrbitMesh.Server.Tests.Harness;

namespace OrbitMesh.Server.Tests;

/// <summary>The role table itself: what each built-in role holds, and how a role, extra scopes and denied scopes combine.</summary>
public sealed class RoleTableTests
{
    [Fact]
    public void No_role_for_people_holds_a_scope_only_a_machine_can_use()
    {
        foreach (var role in OrbitMeshRole.ForPeople)
        {
            Assert.DoesNotContain(OrbitMeshRole.ScopesOf(role), OrbitMeshScope.MachineOnly.Contains);
        }
    }

    [Fact]
    public void Every_scope_a_role_names_exists()
    {
        foreach (var role in OrbitMeshRole.All)
        {
            Assert.All(OrbitMeshRole.ScopesOf(role), scope => Assert.Contains(scope, OrbitMeshScope.All));
        }
    }

    [Fact]
    public void The_administrator_holds_every_scope_a_person_can_hold()
    {
        Assert.Equal(OrbitMeshScope.ForPeople.Order(), OrbitMeshRole.ScopesOf(OrbitMeshRole.Administrator).Order());
    }

    [Fact]
    public void Each_role_for_people_holds_what_the_previous_one_does()
    {
        var viewer = OrbitMeshRole.ScopesOf(OrbitMeshRole.Viewer);
        var operatorScopes = OrbitMeshRole.ScopesOf(OrbitMeshRole.Operator);
        var administrator = OrbitMeshRole.ScopesOf(OrbitMeshRole.Administrator);

        Assert.All(viewer, s => Assert.Contains(s, operatorScopes));
        Assert.All(operatorScopes, s => Assert.Contains(s, administrator));
        Assert.True(viewer.Count < operatorScopes.Count && operatorScopes.Count < administrator.Count);
        // The Viewer changes nothing.
        Assert.All(viewer, s => Assert.True(s.EndsWith(":read", StringComparison.Ordinal), s));
    }

    [Fact]
    public void The_edge_role_is_only_the_right_to_connect()
    {
        Assert.Equal([OrbitMeshScope.EdgeConnect], OrbitMeshRole.ScopesOf(OrbitMeshRole.Edge));
    }

    [Fact]
    public void An_unknown_role_grants_nothing()
    {
        Assert.False(OrbitMeshRole.IsKnown("Root"));
        Assert.Empty(OrbitMeshRole.ScopesOf("Root"));
        Assert.Empty(OrbitMeshRole.ScopesOf(null));
        Assert.Empty(OrbitMeshRole.Resolve("Root", [], []));
    }

    [Fact]
    public void A_role_name_is_not_case_sensitive()
    {
        Assert.True(OrbitMeshRole.IsKnown("viewer"));
        Assert.Equal(OrbitMeshRole.ScopesOf("Viewer"), OrbitMeshRole.ScopesOf("VIEWER"));
    }

    [Fact]
    public void Extra_scopes_are_added_and_denied_scopes_win()
    {
        var resolved = OrbitMeshRole.Resolve(
            OrbitMeshRole.Operator,
            [OrbitMeshScope.CredentialsRead, OrbitMeshScope.TelemetryPurge],
            [OrbitMeshScope.TelemetryPurge, OrbitMeshScope.MessagesExecute]);

        Assert.Contains(OrbitMeshScope.CredentialsRead, resolved);
        Assert.DoesNotContain(OrbitMeshScope.TelemetryPurge, resolved);
        Assert.DoesNotContain(OrbitMeshScope.MessagesExecute, resolved);
        Assert.Contains(OrbitMeshScope.PackagesControl, resolved);
    }

    [Fact]
    public void A_credential_without_a_role_holds_exactly_its_scopes()
    {
        var credential = new CredentialOptions { Name = "old", AccessKey = "x", Scopes = [OrbitMeshScope.EdgesRead] };

        Assert.Equal([OrbitMeshScope.EdgesRead], credential.EffectiveScopes);
        Assert.True(credential.HasScope(OrbitMeshScope.EdgesRead));
        Assert.False(credential.HasScope(OrbitMeshScope.EdgesWrite));
    }

    [Fact]
    public void HasScope_agrees_with_the_effective_scopes()
    {
        var credential = new CredentialOptions
        {
            Name = "c", AccessKey = "x", Role = OrbitMeshRole.Operator,
            Scopes = [OrbitMeshScope.CredentialsRead], DeniedScopes = [OrbitMeshScope.TelemetryPurge]
        };

        foreach (var scope in OrbitMeshScope.All)
        {
            Assert.Equal(credential.EffectiveScopes.Contains(scope), credential.HasScope(scope));
        }
    }

    private static OidcOptions Provider(params OidcRoleMapping[] mappings) => new() { Enable = true, RoleMappings = [.. mappings] };

    [Fact]
    public void A_single_sign_on_group_mapped_to_a_role_gets_that_roles_scopes()
    {
        var provider = Provider(new OidcRoleMapping { Group = "ops", Role = OrbitMeshRole.Operator });

        Assert.Equal(OrbitMeshRole.ScopesOf(OrbitMeshRole.Operator).Order(), OidcRoleMapper.ScopesFor(provider, ["ops"]).Order());
        Assert.Empty(OidcRoleMapper.ScopesFor(provider, ["interns"]));
    }

    [Fact]
    public void A_mapping_can_add_scopes_to_its_role()
    {
        var provider = Provider(new OidcRoleMapping { Group = "ops", Role = OrbitMeshRole.Viewer, Scopes = [OrbitMeshScope.PackagesControl] });

        var scopes = OidcRoleMapper.ScopesFor(provider, ["ops"]);

        Assert.Contains(OrbitMeshScope.PackagesControl, scopes);
        Assert.Contains(OrbitMeshScope.EdgesRead, scopes);
    }

    [Fact]
    public void A_mapping_to_the_edge_role_grants_nobody_anything()
    {
        var provider = Provider(new OidcRoleMapping { Group = "ops", Role = OrbitMeshRole.Edge });

        Assert.Empty(OidcRoleMapper.ScopesFor(provider, ["ops"]));
    }
}

/// <summary>Accounts that hold a role: what they can do, and what the Server refuses when one is saved.</summary>
public sealed class RoleAccountTests(ServerFixture server) : IClassFixture<ServerFixture>
{
    private static async Task<string[]> ScopesOfAsync(Api api, string token)
    {
        using var me = await api.GetAsync("rest/auth/me", Caller.Session(token));
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        var body = JsonNode.Parse(await me.Content.ReadAsStringAsync())!;
        return ((JsonArray)body["Scopes"]!).Select(s => (string)s!).Order().ToArray();
    }

    [Fact]
    public async Task A_person_with_a_role_signs_in_with_the_roles_scopes()
    {
        var api = server.CreateApi();
        var token = await api.SignInAsync(Accounts.RoleViewer.Name, Accounts.RoleViewer.Password);

        Assert.Equal(OrbitMeshRole.ScopesOf(OrbitMeshRole.Viewer).Order(), await ScopesOfAsync(api, token));
    }

    [Fact]
    public async Task Extra_scopes_add_to_the_role_and_denied_ones_are_taken_away()
    {
        var api = server.CreateApi();
        var token = await api.SignInAsync(Accounts.RoleTuned.Name, Accounts.RoleTuned.Password);

        var expected = OrbitMeshRole.ScopesOf(OrbitMeshRole.Operator)
            .Append(OrbitMeshScope.CredentialsRead)
            .Where(s => s != OrbitMeshScope.TelemetryPurge)
            .Order();
        Assert.Equal(expected, await ScopesOfAsync(api, token));
    }

    [Fact]
    public async Task The_scopes_of_the_role_open_exactly_the_endpoints_they_cover()
    {
        var api = server.CreateApi();
        var viewer = await api.SignInAsync(Accounts.RoleViewer.Name, Accounts.RoleViewer.Password);
        var tuned = await api.SignInAsync(Accounts.RoleTuned.Name, Accounts.RoleTuned.Password);

        using var edges = await api.GetAsync("rest/management/edges", Caller.Session(viewer));
        using var credentialsAsViewer = await api.GetAsync("rest/management/credentials", Caller.Session(viewer));
        using var credentialsAsTuned = await api.GetAsync("rest/management/credentials", Caller.Session(tuned));
        using var configuration = await api.GetAsync("rest/management/configuration", Caller.Session(tuned));

        Assert.Equal(HttpStatusCode.OK, edges.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, credentialsAsViewer.StatusCode);
        Assert.Equal(HttpStatusCode.OK, credentialsAsTuned.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, configuration.StatusCode);
    }

    [Fact]
    public async Task The_list_of_credentials_shows_the_role_and_what_it_comes_to()
    {
        var api = server.CreateApi();
        var admin = await api.SignInAsync(Accounts.Admin.Name, Accounts.Admin.Password);

        using var list = await api.GetAsync("rest/management/credentials", Caller.Session(admin));
        var tuned = ((JsonArray)JsonNode.Parse(await list.Content.ReadAsStringAsync())!).Single(c => (string)c!["Name"]! == Accounts.RoleTuned.Name)!;

        Assert.Equal(OrbitMeshRole.Operator, (string)tuned["Role"]!);
        Assert.Equal([OrbitMeshScope.CredentialsRead], ((JsonArray)tuned["Scopes"]!).Select(s => (string)s!));
        Assert.Equal([OrbitMeshScope.TelemetryPurge], ((JsonArray)tuned["DeniedScopes"]!).Select(s => (string)s!));
        var effective = ((JsonArray)tuned["EffectiveScopes"]!).Select(s => (string)s!).ToArray();
        Assert.Contains(OrbitMeshScope.CredentialsRead, effective);
        Assert.DoesNotContain(OrbitMeshScope.TelemetryPurge, effective);
    }

    [Fact]
    public async Task The_server_lists_the_roles()
    {
        var api = server.CreateApi();
        var admin = await api.SignInAsync(Accounts.Admin.Name, Accounts.Admin.Password);

        using var response = await api.GetAsync("rest/management/roles", Caller.Session(admin));
        var roles = (JsonArray)JsonNode.Parse(await response.Content.ReadAsStringAsync())!;

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(OrbitMeshRole.All, roles.Select(r => (string)r!["Name"]!));
        var viewer = roles.Single(r => (string)r!["Name"]! == OrbitMeshRole.Viewer)!;
        Assert.True((bool)viewer["ForPeople"]!);
        Assert.False((bool)roles.Single(r => (string)r!["Name"]! == OrbitMeshRole.Edge)!["ForPeople"]!);
    }

    [Fact]
    public async Task A_person_who_cannot_read_credentials_or_configuration_cannot_list_the_roles()
    {
        var api = server.CreateApi();
        var token = await api.SignInAsync(Accounts.RoleViewer.Name, Accounts.RoleViewer.Password);

        using var response = await api.GetAsync("rest/management/roles", Caller.Session(token));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task An_unknown_role_is_refused_when_saved()
    {
        var api = server.CreateApi();
        var admin = await api.SignInAsync(Accounts.Admin.Name, Accounts.Admin.Password);

        using var response = await api.PostAsync("rest/management/credentials", Caller.Session(admin), new
        {
            Name = "bad-role", AccessKey = "Some-Passw0rd-1", Kind = "Human", Enable = true, Role = "Root", Scopes = Array.Empty<string>()
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.DoesNotContain(server.Options.CurrentValue.Credentials, c => c.Name == "bad-role");
    }

    [Fact]
    public async Task Denying_a_scope_that_does_not_exist_is_refused()
    {
        var api = server.CreateApi();
        var admin = await api.SignInAsync(Accounts.Admin.Name, Accounts.Admin.Password);

        using var response = await api.PostAsync("rest/management/credentials", Caller.Session(admin), new
        {
            Name = "bad-deny", AccessKey = "Some-Passw0rd-1", Kind = "Human", Enable = true,
            Role = OrbitMeshRole.Viewer, Scopes = Array.Empty<string>(), DeniedScopes = new[] { "edges:fly" }
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData("Human")]
    [InlineData("Token")]
    public async Task The_edge_role_is_refused_to_a_person_and_to_a_token(string kind)
    {
        var api = server.CreateApi();
        var admin = await api.SignInAsync(Accounts.Admin.Name, Accounts.Admin.Password);

        using var response = kind == "Human"
            ? await api.PostAsync("rest/management/credentials", Caller.Session(admin), new
            {
                Name = "edge-person", AccessKey = "Some-Passw0rd-1", Kind = "Human", Enable = true, Role = OrbitMeshRole.Edge, Scopes = Array.Empty<string>()
            })
            : await api.PostAsync("rest/management/credentials/tokens", Caller.Session(admin), new { Name = "edge-token", Role = OrbitMeshRole.Edge });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Handing_out_a_role_needs_every_scope_of_the_role()
    {
        var api = server.CreateApi();
        var manager = await api.SignInAsync(Accounts.Manager.Name, Accounts.Manager.Password);

        using var response = await api.PostAsync("rest/management/credentials", Caller.Session(manager), new
        {
            Name = "grabbed-admin", AccessKey = "Some-Passw0rd-1", Kind = "Human", Enable = true,
            Role = OrbitMeshRole.Administrator, Scopes = Array.Empty<string>()
        });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.DoesNotContain(server.Options.CurrentValue.Credentials, c => c.Name == "grabbed-admin");
    }

    [Fact]
    public async Task Denied_scopes_count_when_checking_what_is_being_handed_out()
    {
        var api = server.CreateApi();
        var manager = await api.SignInAsync(Accounts.Manager.Name, Accounts.Manager.Password);
        // The Viewer role is wider than the manager (it reads packages, telemetry...), but with all of that denied it comes down to edges:read.
        var denied = OrbitMeshRole.ScopesOf(OrbitMeshRole.Viewer).Where(s => s != OrbitMeshScope.EdgesRead).ToArray();

        using var response = await api.PostAsync("rest/management/credentials", Caller.Session(manager), new
        {
            Name = "narrow-viewer", AccessKey = "Some-Passw0rd-1", Kind = "Human", Enable = true,
            Role = OrbitMeshRole.Viewer, Scopes = Array.Empty<string>(), DeniedScopes = denied
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await ServerFixture.EventuallyAsync(
            () => server.Options.CurrentValue.Credentials.Any(c => c.Name == "narrow-viewer"),
            "the new account should have been written");
        var created = server.Options.CurrentValue.Credentials.Single(c => c.Name == "narrow-viewer");
        Assert.Equal([OrbitMeshScope.EdgesRead], created.EffectiveScopes);
    }

    [Fact]
    public async Task A_token_can_be_made_from_a_role()
    {
        var api = server.CreateApi();
        var admin = await api.SignInAsync(Accounts.Admin.Name, Accounts.Admin.Password);

        using var response = await api.PostAsync("rest/management/credentials/tokens", Caller.Session(admin), new
        {
            Name = "dashboard", Role = OrbitMeshRole.Integration
        });
        var token = (string)JsonNode.Parse(await response.Content.ReadAsStringAsync())!["Token"]!;

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await ServerFixture.EventuallyAsync(() => server.Options.CurrentValue.Credentials.Any(c => c.Name == "dashboard"), "the new token should have been reloaded");
        using var edges = await api.GetAsync("rest/management/edges", Caller.Key(Doors.Management, token));
        using var credentials = await api.GetAsync("rest/management/credentials", Caller.Key(Doors.Management, token));
        Assert.Equal(HttpStatusCode.OK, edges.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, credentials.StatusCode);
    }
}
