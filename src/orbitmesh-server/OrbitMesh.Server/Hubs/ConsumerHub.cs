using OrbitMesh.Server.OAuth;
using OrbitMesh.Server.Services;
using Microsoft.AspNetCore.SignalR;

namespace OrbitMesh.Server.Hubs;

/// <summary>Hub for read-mostly external consumers: subscribe to messages/telemetry items, no package registration.</summary>
public sealed class ConsumerHub(
    IOrbitMeshDirectory directory,
    ConsumerGroupManager groupManager,
    PackageGroupManager packageGroupManager,
    OrbitMeshTelemetryItemManager telemetryItems,
    OrbitMeshMetrics metrics,
    IHubContext<OrbitMeshHub> orbitmeshHub,
    IHubContext<ConsumerHub> selfHub,
    SagaRegistry sagaRegistry,
    OAuthConnectionLifetime lifetime,
    ILogger<ConsumerHub> logger) : Hub
{
    // Who may connect was decided when the connection was negotiated (OrbitMeshPolicies.ConsumerHub, mapped in
    // Program.cs): a refused caller never gets here. This only keeps what the later calls read.
    public override Task OnConnectedAsync()
    {
        Context.CaptureConnectionMetadata();
        lifetime.Track(Context);
        metrics.ConsumerConnected();
        return base.OnConnectedAsync();
    }

/// <summary>Renews the access token this connection came in with, on the open connection: the client calls it at about half
    /// of the token's life with a fresh token for the same identity. Returns the new expiry (Unix seconds).</summary>
    public long Reauthenticate(string accessToken) =>
        lifetime.Renew(Context, accessToken) ?? throw new HubException("That token is not valid for this connection.");

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        lifetime.Untrack(Context.ConnectionId);
        metrics.ConsumerDisconnected();
        groupManager.Remove(Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }

    public async Task RequestTelemetryItems(string edgeName, string packageName, string name, string type)
    {
        try
        {
            var count = 0;
            foreach (var so in telemetryItems.GetTelemetryItemsWithAccessKey(directory, Context.GetAccessKey(), edgeName, packageName, name, type))
            {
                count++;
                await Clients.Caller.SendAsync(OrbitMeshClientMethodNames.UpdateTelemetryItem, so);
            }
            metrics.UpdateTelemetryItemSent(count);
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    public void SubscribeTelemetryItems(string edgeName, string packageName, string name, string type)
    {
        if (directory.CheckTelemetryItemAuthorization(Context.GetAccessKey(), edgeName, packageName, name))
        {
            groupManager.Add(Context.ConnectionId, $"SO/{edgeName}/{packageName}/{name}/{type}");
            metrics.SubscribeTelemetryItems();
        }
    }

    public void UnSubscribeTelemetryItems(string edgeName, string packageName, string name, string type) =>
        groupManager.Remove(Context.ConnectionId, $"SO/{edgeName}/{packageName}/{name}/{type}");

    public void SubscribeMessages(string group)
    {
        if (directory.CheckMessageGroupAuthorization(Context.GetAccessKey(), group))
        {
            groupManager.Add(Context.ConnectionId, $"Message/{group}");
        }
    }

    public void UnSubscribeMessages(string group) => groupManager.Remove(Context.ConnectionId, $"Message/{group}");

    // Authorizations.Messages alone isn't enough here: its DefaultAuthorization is Allow unless a
    // credential has explicit rules, so any enabled Human/Console credential - including one meant to
    // be read-only - would otherwise be able to invoke every package's message handlers. Scopes are the
    // coarse gate ("can this credential send messages at all"), Authorizations stays the fine one
    // ("to which group/package/key").
    private bool HasScope(string scope) => directory.FindCredential(Context.GetAccessKey())?.HasScope(scope) == true;

    public async Task SendMessage(MessageScope scope, string key, object? data)
    {
        if (!HasScope(OrbitMeshScope.MessagesExecute) || !directory.CheckMessageAuthorization(Context.GetAccessKey(), scope, key))
        {
            return;
        }
        var sender = new MessageSender { Type = MessageSender.SenderType.ConsumerHub, ConnectionId = Context.ConnectionId, FriendlyName = Context.GetPackageInstanceId() };
        if (scope.IsSaga && key != OrbitMeshDefaultNames.SagaResponseMessageKey)
        {
            sagaRegistry.RegisterRequest(scope.SagaId!, sender);
        }
        // Regardless of origin, message fan-out is always driven through OrbitMeshHub's package-side
        // group space first, then relayed to consumers - matching the original single funnel method.
        await OrbitMeshHub.SendMessageOnOrbitMesh(orbitmeshHub.Clients, packageGroupManager, selfHub, groupManager, metrics, sender, scope, key, data);
    }

    internal static async Task SendMessageToConsumersAsync(IHubContext<ConsumerHub> hub, ConsumerGroupManager groupManager, OrbitMeshMetrics metrics, MessageEventArgs message)
    {
        var clients = hub.Clients;
        switch (message.Scope.Scope)
        {
            case MessageScope.ScopeType.All:
                await clients.All.SendAsync(OrbitMeshClientMethodNames.ReceiveMessage, message);
                break;
            case MessageScope.ScopeType.Others:
                if (message.Sender.Type == MessageSender.SenderType.ConsumerHub)
                {
                    await clients.AllExcept(message.Sender.ConnectionId!).SendAsync(OrbitMeshClientMethodNames.ReceiveMessage, message);
                }
                else
                {
                    await clients.All.SendAsync(OrbitMeshClientMethodNames.ReceiveMessage, message);
                }
                break;
            case MessageScope.ScopeType.Group:
                if (message.Scope.Args.Count > 0)
                {
                    var groups = message.Scope.Args.Select(g => $"Message/{g}").Append("Message/*");
                    var connectionIds = groupManager.GetDistinctConnectionIdsOnGroupList(groups);
                    if (connectionIds.Count > 0)
                    {
                        await clients.Clients(connectionIds).SendAsync(OrbitMeshClientMethodNames.ReceiveMessage, message);
                    }
                }
                break;
            case MessageScope.ScopeType.Package:
            case MessageScope.ScopeType.Edge:
                // Consumers never join package/edge-name groups (only OrbitMeshHub connections
                // do), so the only thing that can match here is a saga response targeting this consumer's
                // own connection ID directly (see the matching comment in OrbitMeshHub).
                if (message.Scope.Args.Count > 0)
                {
                    await clients.Clients(message.Scope.Args).SendAsync(OrbitMeshClientMethodNames.ReceiveMessage, message);
                }
                break;
        }
    }
}
