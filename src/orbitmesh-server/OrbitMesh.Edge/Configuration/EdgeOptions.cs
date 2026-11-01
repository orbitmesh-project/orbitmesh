using OrbitMesh.Updating;

namespace OrbitMesh.Edge.Configuration;

public sealed class EdgeOptions
{
    public const string SectionName = "Edge";

    public required string OrbitMeshServerUri { get; set; }

    /// <summary>The AccessKey of this Edge, for an Edge that authenticates with a shared secret (the way it always has). Leave it
    /// empty and the Edge proves who it is with a key pair instead: it creates one on first start (edge-key.pem), asks to be
    /// approved with the public half, and from then on gets short-lived access tokens from the Server. No secret is shared.</summary>
    public string OrbitMeshAccessKey { get; set; } = string.Empty;

    /// <summary>Refuse to start when <see cref="OrbitMeshServerUri"/> is plain HTTP to a non-loopback
    /// host (the AccessKey would cross the network unencrypted). Off by default - the Edge only logs a
    /// warning - so enabling TLS on the Server is a deliberate step, not a side effect of an update.</summary>
    public bool RequireHttps { get; set; }

    public string LocalPackagesDirectory { get; set; } = "Packages";

    public string? EdgeName { get; set; }

    public int ReportPackageUsageIntervalMs { get; set; } = 1000;

    public int ShutdownPackageTimeoutMs { get; set; } = 10_000;

    public UpdateOptions UpdateOptions { get; set; } = new() { ProjectSlug = "orbitmesh-edge" };
}
