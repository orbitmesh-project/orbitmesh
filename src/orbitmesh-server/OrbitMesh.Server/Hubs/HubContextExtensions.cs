using OrbitMesh.Server;
using OrbitMesh.Server.Services;
using Microsoft.AspNetCore.SignalR;

namespace OrbitMesh.Server.Hubs;

public static class HubContextExtensions
{
    /// <summary>
    /// Captures EdgeName/PackageName/AccessKey (and related metadata) from the connection's initial
    /// HTTP request (header or querystring) into <see cref="HubCallerContext.Items"/>, so later hub method
    /// calls on the same connection can read them without re-parsing the request.
    /// </summary>
    public static void CaptureConnectionMetadata(this HubCallerContext context)
    {
        var http = context.GetHttpContext();

        string? Get(string key) => http?.Request.GetHeaderOrQuery(key);

        context.Items[OrbitMeshHeaderNames.EdgeName] = Get(OrbitMeshHeaderNames.EdgeName);
        context.Items[OrbitMeshHeaderNames.PackageName] = Get(OrbitMeshHeaderNames.PackageName);
        // Same rule as the REST middleware: the presented AccessKey, else the Console's session cookie (the
        // browser sends it on the WebSocket handshake). Only the Console hubs accept the latter - see
        // IOrbitMeshDirectory.CheckAccess.
        context.Items[OrbitMeshHeaderNames.AccessKey] = http == null
            ? null
            : CallerKeys.FromRequest(http.Request, http.RequestServices.GetRequiredService<SessionStore>(), out _);

        // An Edge's or a package's access token names its holder: no EdgeName/PackageName need be sent (one that is sent
        // is still checked against it by the door).
        if (string.IsNullOrEmpty(context.GetEdgeName()) && string.IsNullOrEmpty(context.GetPackageName())
            && http?.RequestServices.GetService<OAuth.OAuthTokenValidator>()?.Validate(context.GetAccessKey())?.DoorNames is { } names)
        {
            context.Items[OrbitMeshHeaderNames.EdgeName] = names.EdgeName;
            context.Items[OrbitMeshHeaderNames.PackageName] = names.PackageName;
        }
        context.Items[OrbitMeshHeaderNames.OrbitMeshClientVersion] = Get(OrbitMeshHeaderNames.OrbitMeshClientVersion);
        context.Items[OrbitMeshHeaderNames.OrbitMeshClientType] = Get(OrbitMeshHeaderNames.OrbitMeshClientType);
        context.Items[OrbitMeshHeaderNames.PackageVersion] = Get(OrbitMeshHeaderNames.PackageVersion);
        context.Items[OrbitMeshHeaderNames.IsReconnection] = string.Equals(Get(OrbitMeshHeaderNames.IsReconnection), bool.TrueString, StringComparison.OrdinalIgnoreCase);
        context.Items[OrbitMeshHeaderNames.InstanceId] = Get(OrbitMeshHeaderNames.InstanceId);
    }

    private static object? GetItem(HubCallerContext context, string key) => context.Items.TryGetValue(key, out var value) ? value : null;

    public static string? GetEdgeName(this HubCallerContext context) => GetItem(context, OrbitMeshHeaderNames.EdgeName) as string;

    public static string? GetPackageName(this HubCallerContext context) => GetItem(context, OrbitMeshHeaderNames.PackageName) as string;

    public static string? GetAccessKey(this HubCallerContext context) => GetItem(context, OrbitMeshHeaderNames.AccessKey) as string;

    public static string? GetOrbitMeshClientVersion(this HubCallerContext context) => GetItem(context, OrbitMeshHeaderNames.OrbitMeshClientVersion) as string;

    public static string? GetOrbitMeshClientType(this HubCallerContext context) => GetItem(context, OrbitMeshHeaderNames.OrbitMeshClientType) as string;

    public static string? GetPackageVersion(this HubCallerContext context) => GetItem(context, OrbitMeshHeaderNames.PackageVersion) as string;

    public static bool IsReconnection(this HubCallerContext context) => GetItem(context, OrbitMeshHeaderNames.IsReconnection) as bool? ?? false;

    public static string? GetInstanceId(this HubCallerContext context) => GetItem(context, OrbitMeshHeaderNames.InstanceId) as string;

    public static string GetPackageInstanceId(this HubCallerContext context) => $"{context.GetEdgeName()}/{context.GetPackageName()}";
}
