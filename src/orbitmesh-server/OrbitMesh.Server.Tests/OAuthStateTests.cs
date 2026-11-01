using System.Reflection;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using OrbitMesh.Server.Services;
using OrbitMesh.Server.Tests.Harness;

namespace OrbitMesh.Server.Tests;

/// <summary>What the authorization server keeps on disk (<c>data/</c>), and that an update carries it over.</summary>
public sealed class OAuthStateTests(OAuthServer server) : IClassFixture<OAuthServer>
{
    [Fact]
    public async Task The_keys_and_the_token_database_live_in_data_and_nowhere_near_the_configuration()
    {
        // A token has been issued, so the database holds something.
        await OAuthKit.TokenAsync(server, server.CreateApi().Http, OAuthServer.Edge);

        var data = Path.Combine(server.ContentRoot, "data");

        Assert.True(File.Exists(Path.Combine(data, "signing.pem")));
        Assert.True(File.Exists(Path.Combine(data, "encryption.key")));
        Assert.True(File.Exists(Path.Combine(data, "openiddict.db")));
        // No secret of any client is ever written to the configuration: only public keys.
        var configuration = File.ReadAllText(Path.Combine(server.ContentRoot, "appsettings.json"));
        Assert.DoesNotContain("PRIVATE KEY", configuration, StringComparison.Ordinal);
        Assert.DoesNotContain("\"d\":", configuration, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_self_update_carries_the_keys_and_a_consistent_copy_of_the_database_over()
    {
        await OAuthKit.TokenAsync(server, server.CreateApi().Http, OAuthServer.Edge);
        var staging = Path.Combine(Path.GetTempPath(), "orbitmesh-tests", "staging-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            var updater = server.Services.GetRequiredService<ServerSelfUpdater>();
            var preserve = typeof(ServerSelfUpdater).GetMethod("PreserveAuthorizationServerState", BindingFlags.Instance | BindingFlags.NonPublic)!;

            preserve.Invoke(updater, [server.ContentRoot, staging]);

            var staged = Path.Combine(staging, "data");
            Assert.Equal(File.ReadAllText(Path.Combine(server.ContentRoot, "data", "signing.pem")), File.ReadAllText(Path.Combine(staged, "signing.pem")));
            Assert.Equal(File.ReadAllText(Path.Combine(server.ContentRoot, "data", "encryption.key")), File.ReadAllText(Path.Combine(staged, "encryption.key")));
            using var copy = new SqliteConnection($"Data Source={Path.Combine(staged, "openiddict.db")};Pooling=False");
            copy.Open();
            using var command = copy.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM OpenIddictApplications";
            Assert.True((long)command.ExecuteScalar()! >= 4, "the clients synchronised from the configuration should be in the copy");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(staging, recursive: true);
        }
    }
}
