namespace Nabd.IsolationSuite;

using Nabd.Ingestion;
using Xunit;

// P6 spec 13 S3 — the batch-lag gauge.
//
// What it measures is deliberately narrow and honest: how long the OLDEST delivery
// still waiting in the buffer has waited, counted from the broker's own ReceivedAtUtc
// stamp (never a device clock). Zero when nothing waits. It is the batch queue's share
// of NFR-02's 5 s alert latency — not the whole number.

public sealed class BatchLagGaugeTests
{
    [Fact]
    public void a_quiet_gauge_reports_zero_and_no_stamp()
    {
        var gauge = new BatchLagGauge();
        var now = DateTimeOffset.UtcNow;

        Assert.Null(gauge.WaitingSince);
        Assert.Equal(0, gauge.AgeSeconds(now));

        gauge.Arrived(now.AddSeconds(-2));
        gauge.Quiet();

        Assert.Null(gauge.WaitingSince);
        Assert.Equal(0, gauge.AgeSeconds(now));
    }

    [Fact]
    public void the_oldest_delivery_stamps_and_later_ones_never_move_it()
    {
        var gauge = new BatchLagGauge();
        var oldest = DateTimeOffset.UtcNow.AddSeconds(-5);

        gauge.Arrived(oldest);
        gauge.Arrived(oldest.AddSeconds(3));   // newer — must not reset the lag
        gauge.Arrived(oldest.AddSeconds(4));

        Assert.Equal(oldest, gauge.WaitingSince);
        Assert.InRange(gauge.AgeSeconds(DateTimeOffset.UtcNow), 4.5, 6.5);
    }

    [Fact]
    public void a_broker_stamp_in_the_future_is_not_negative_lag()
    {
        var gauge = new BatchLagGauge();
        gauge.Arrived(DateTimeOffset.UtcNow.AddSeconds(10));

        // clock skew is a real thing; a negative gauge would be a lie dressed as a number.
        Assert.Equal(0, gauge.AgeSeconds(DateTimeOffset.UtcNow));
    }
}
