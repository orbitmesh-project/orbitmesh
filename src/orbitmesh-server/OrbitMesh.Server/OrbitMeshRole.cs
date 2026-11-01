namespace OrbitMesh.Server;

/// <summary>
/// Built-in roles: named, fixed sets of <see cref="OrbitMeshScope"/>s. A role is only a shorthand - what is checked
/// everywhere (endpoints, hubs, tokens) is still the scope. A credential or a single-sign-on mapping names a role and
/// may add scopes on top of it (Scopes) or take some away (DeniedScopes); because the role is resolved when a request is
/// checked, an account follows a role when a newer Server changes it.
/// </summary>
public static class OrbitMeshRole
{
    public const string Viewer = "Viewer";
    public const string Operator = "Operator";
    public const string Administrator = "Administrator";
    public const string Edge = "Edge";
    public const string Integration = "Integration";

    private static readonly string[] ViewerScopes =
    [
        OrbitMeshScope.EdgesRead, OrbitMeshScope.PackagesRead, OrbitMeshScope.TelemetryRead, OrbitMeshScope.SchedulesRead
    ];

    private static readonly Dictionary<string, IReadOnlyList<string>> Table = new(StringComparer.OrdinalIgnoreCase)
    {
        // Looks, changes nothing.
        [Viewer] = ViewerScopes,
        // Looks, and runs what is already set up: control packages, send messages, purge stored telemetry.
        [Operator] = [.. ViewerScopes, OrbitMeshScope.PackagesControl, OrbitMeshScope.MessagesExecute, OrbitMeshScope.TelemetryPurge],
        // Every scope a person can hold (not the Edge/package connection ones, see OrbitMeshScope.ForPeople).
        [Administrator] = OrbitMeshScope.ForPeople,
        // What an Edge's own credential needs to open its connection. Machine only.
        [Edge] = [OrbitMeshScope.EdgeConnect],
        // A script, a dashboard or a kiosk: reads, and sends messages.
        [Integration] = [OrbitMeshScope.EdgesRead, OrbitMeshScope.PackagesRead, OrbitMeshScope.TelemetryRead, OrbitMeshScope.MessagesExecute]
    };

    /// <summary>Every role, in the order a picker shows them.</summary>
    public static readonly IReadOnlyList<string> All = [Viewer, Operator, Administrator, Integration, Edge];

    /// <summary>The roles that mean something for a signed-in person (a Human credential or a single-sign-on mapping).</summary>
    public static readonly IReadOnlyList<string> ForPeople = [Viewer, Operator, Administrator];

    public static bool IsKnown(string? role) => !string.IsNullOrEmpty(role) && Table.ContainsKey(role);

    /// <summary>The scopes of <paramref name="role"/>; empty when there is no role or it is unknown (an unknown role grants nothing).</summary>
    public static IReadOnlyList<string> ScopesOf(string? role) =>
        !string.IsNullOrEmpty(role) && Table.TryGetValue(role, out var scopes) ? scopes : [];

    /// <summary>The scopes that actually apply: the role's, plus <paramref name="extra"/>, minus <paramref name="denied"/>.</summary>
    public static IReadOnlyCollection<string> Resolve(string? role, IEnumerable<string> extra, IEnumerable<string> denied)
    {
        var result = new HashSet<string>(ScopesOf(role), StringComparer.Ordinal);
        result.UnionWith(extra);
        result.ExceptWith(denied);
        return result;
    }
}
