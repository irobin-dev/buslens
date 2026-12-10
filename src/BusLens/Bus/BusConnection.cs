using Azure.Messaging.ServiceBus;
using Azure.Messaging.ServiceBus.Administration;
using Microsoft.Extensions.Options;

namespace BusLens.Bus;

/// <summary>
/// One AMQP connection and one management client for the whole app. The emulator caps connections at 10,
/// so every receiver and sender is created from this client and disposed after use.
/// </summary>
public sealed class BusConnection : IAsyncDisposable
{
    public BusConnection(string messagingConnectionString, string managementConnectionString)
    {
        EmulatorGuard.EnsureEmulator(messagingConnectionString, "messaging");
        EmulatorGuard.EnsureEmulator(managementConnectionString, "management");
        // Local tool: fail fast so an emulator that is down shows up in seconds, not after the SDK's 60 s defaults.
        Client = new ServiceBusClient(messagingConnectionString, new ServiceBusClientOptions
        {
            RetryOptions = new ServiceBusRetryOptions
            {
                MaxRetries = 2,
                Delay = TimeSpan.FromMilliseconds(300),
                MaxDelay = TimeSpan.FromSeconds(2),
                TryTimeout = TimeSpan.FromSeconds(10),
            },
        });
        var adminOptions = new ServiceBusAdministrationClientOptions();
        adminOptions.Retry.MaxRetries = 1;
        adminOptions.Retry.Delay = TimeSpan.FromMilliseconds(300);
        adminOptions.Retry.NetworkTimeout = TimeSpan.FromSeconds(10);
        Admin = new ServiceBusAdministrationClient(managementConnectionString, adminOptions);
        ManagementEndpoint = DescribeEndpoint(managementConnectionString);
    }

    /// <summary>"host:port" of the management endpoint, for messages shown to people.</summary>
    public string ManagementEndpoint { get; }

    private static string DescribeEndpoint(string connectionString)
    {
        var endpoint = ServiceBusConnectionStringProperties.Parse(connectionString).Endpoint;
        return endpoint.IsDefaultPort ? endpoint.Host : $"{endpoint.Host}:{endpoint.Port}";
    }

    public BusConnection(IOptions<ExplorerOptions> options)
        : this(options.Value.MessagingConnectionString, options.Value.ManagementConnectionString) { }

    public ServiceBusClient Client { get; }

    public ServiceBusAdministrationClient Admin { get; }

    public ServiceBusReceiver CreateReceiver(EntityRef entity, SubQueueKind sub)
    {
        var options = new ServiceBusReceiverOptions
        {
            SubQueue = sub == SubQueueKind.DeadLetter ? SubQueue.DeadLetter : SubQueue.None,
            ReceiveMode = ServiceBusReceiveMode.PeekLock,
        };
        return entity.Kind switch
        {
            EntityKind.Queue => Client.CreateReceiver(entity.Name, options),
            EntityKind.Subscription => Client.CreateReceiver(entity.TopicName!, entity.Name, options),
            _ => throw new ArgumentException($"A topic has no messages of its own: {entity.Path}", nameof(entity)),
        };
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<(string Path, SubQueueKind Sub), ServiceBusReceiver> _peekReceivers = new();

    /// <summary>
    /// A long-lived receiver used only for peeking (peeks are stateless, so one per sub-queue is safe to share).
    /// Opening an AMQP link costs ~100–200 ms on the emulator; reusing it keeps the background refresh fast.
    /// </summary>
    public ServiceBusReceiver GetPeekReceiver(EntityRef entity, SubQueueKind sub)
    {
        var key = (entity.Path, sub);
        var receiver = _peekReceivers.GetOrAdd(key, _ => CreateReceiver(entity, sub));
        if (!receiver.IsClosed) return receiver;
        _peekReceivers.TryRemove(new KeyValuePair<(string, SubQueueKind), ServiceBusReceiver>(key, receiver));
        return _peekReceivers.GetOrAdd(key, _ => CreateReceiver(entity, sub));
    }

    /// <summary>Drops this cached peek receiver (only if it is still the cached one), e.g. after its entity was deleted.</summary>
    public async Task ForgetPeekReceiverAsync(EntityRef entity, SubQueueKind sub, ServiceBusReceiver receiver)
    {
        if (_peekReceivers.TryRemove(new KeyValuePair<(string, SubQueueKind), ServiceBusReceiver>((entity.Path, sub), receiver)))
            await receiver.DisposeAsync();
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var r in _peekReceivers.Values)
            await r.DisposeAsync();
        await Client.DisposeAsync();
    }
}
