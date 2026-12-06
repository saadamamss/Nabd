namespace Nabd.IsolationSuite;

using Nabd.Ingestion;
using Xunit;

// P6 spec 13 S2 — the consumer's link state, the question nothing could ask before.
//
// The transition that matters is spec 09's official-run finding: a client that stays
// CONNECTED but loses its subscription looks healthy while the broker drops every
// delivery as unroutable. Readiness must therefore require "subscribed", not "connected",
// and a reconnect must clear the subscription until the grant is given again.

public sealed class BrokerLinkTests
{
    [Fact]
    public void a_shard_that_reconnects_without_resubscribing_is_not_ready()
    {
        var link = new BrokerLink(1);

        Assert.False(link.AllSubscribed);

        link.Connected(1);
        Assert.False(link.AllSubscribed);   // connected is not subscribed — the whole point

        link.Subscribed(1);
        Assert.True(link.AllSubscribed);

        link.Down(1);
        Assert.False(link.AllSubscribed);
        Assert.Equal(0, link.ConnectedShards);
        Assert.Equal(0, link.SubscribedShards);

        link.Connected(1);                  // reconnected, grant not yet re-asked
        Assert.False(link.AllSubscribed);
        Assert.Equal(1, link.ConnectedShards);
        Assert.Equal(0, link.SubscribedShards);

        link.Subscribed(1);
        Assert.True(link.AllSubscribed);
    }

    [Fact]
    public void every_configured_shard_must_subscribe()
    {
        var link = new BrokerLink(2);
        Assert.Equal(2, link.ConfiguredShards);

        link.Subscribed(1);
        Assert.False(link.AllSubscribed);

        link.Subscribed(2);
        Assert.True(link.AllSubscribed);
        Assert.Equal(2, link.ConnectedShards);
        Assert.Equal(2, link.SubscribedShards);
    }

    [Fact]
    public void a_nonsense_shard_count_refuses_to_construct()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new BrokerLink(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BrokerLink(FlushOptions.MaxConsumerShards + 1));
    }
}
