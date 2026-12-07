using System.Net;
using OrbitMesh.Server.Tests.Harness;

namespace OrbitMesh.Server.Tests;

/// <summary>The Console deploys a package in two calls - it adds the package, then sets its settings - one right after the other.</summary>
public sealed class PackageDeploymentTests(ServerFixture server) : IClassFixture<ServerFixture>
{
    [Fact]
    public async Task Settings_can_be_set_on_a_package_added_a_moment_ago()
    {
        var api = server.CreateApi();
        var caller = Caller.Key(Doors.Management, Accounts.MachineAll.Key);

        // Several times over: the options only catch up with a write after a moment, so one try could get lucky.
        for (var i = 0; i < 8; i++)
        {
            var name = $"deployed-{i}";

            using var added = await api.PostAsync("rest/management/edges/edge-a/packages", caller, new { Name = name, Enable = true });
            Assert.Equal(HttpStatusCode.OK, added.StatusCode);

            using var configured = await api.PostAsync($"rest/management/edges/edge-a/packages/{name}/settings", caller,
                new { Settings = new Dictionary<string, string> { ["Region"] = "eu" }, RefreshPackage = false });
            Assert.True(configured.StatusCode == HttpStatusCode.OK, $"{name}: the settings answered {(int)configured.StatusCode}");
        }
    }

    [Fact]
    public async Task Settings_of_a_package_that_does_not_exist_are_still_refused()
    {
        var api = server.CreateApi();

        using var response = await api.PostAsync("rest/management/edges/edge-a/packages/no-such-package/settings",
            Caller.Key(Doors.Management, Accounts.MachineAll.Key),
            new { Settings = new Dictionary<string, string>(), RefreshPackage = false });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
