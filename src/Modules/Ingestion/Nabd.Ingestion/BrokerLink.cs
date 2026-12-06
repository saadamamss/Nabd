namespace Nabd.Ingestion;

using System.Collections.Concurrent;

/// <summary>
/// P6 spec 13 S2 — the consumer's link state, shared so a health probe can ask the
/// question spec 09's official run proved nobody could ask: is every shard actually
/// SUBSCRIBED? A connected-but-unsubscribed client stays "up" while the broker drops
/// every delivery as unroutable.
///
/// Written by <see cref="EmqxIngestConsumer"/> at the three moments that matter —
/// connected, grant given, gone — and read by the ProcessingHost's readiness door.
/// No ingestion behaviour depends on it: a wrong link state can only make readiness
/// pessimistic, never change what the pipeline does.
///
/// Shard numbers are the consumer's own (1..N, the same numbers its log lines use).
/// </summary>
public sealed class BrokerLink
{
    private readonly int _configuredShards;
    private readonly ConcurrentDictionary<int, bool> _connected = new();
    private readonly ConcurrentDictionary<int, bool> _subscribed = new();

    public BrokerLink(int configuredShards)
    {
        if (configuredShards < 1 || configuredShards > FlushOptions.MaxConsumerShards)
            throw new ArgumentOutOfRangeException(
                nameof(configuredShards),
                $"a broker link needs [1, {FlushOptions.MaxConsumerShards}] shards — got {configuredShards}.");

        _configuredShards = configuredShards;
    }

    /// <summary>How many shards this process was configured to run.</summary>
    public int ConfiguredShards => _configuredShards;

    /// <summary>Shards whose MQTT connection is up right now.</summary>
    public int ConnectedShards => _connected.Count(pair => pair.Value);

    /// <summary>Shards that hold a granted subscription right now.</summary>
    public int SubscribedShards => _subscribed.Count(pair => pair.Value);

    /// <summary>Ready only when every configured shard is connected AND subscribed.</summary>
    public bool AllSubscribed => ConnectedShards == _configuredShards && SubscribedShards == _configuredShards;

    /// <summary>The TCP/TLS connection came up (before any grant is asked).</summary>
    public void Connected(int shard) => _connected[shard] = true;

    /// <summary>The broker granted the subscription — the only state that means "deliveries arrive".</summary>
    public void Subscribed(int shard)
    {
        _connected[shard] = true;   // a grant cannot exist without a live connection
        _subscribed[shard] = true;
    }

    /// <summary>The connection is gone (drop, keepalive death, or shutdown): clear both.</summary>
    public void Down(int shard)
    {
        _connected[shard] = false;
        _subscribed[shard] = false;
    }
}
