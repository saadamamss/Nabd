namespace Nabd.Ingestion;

/// <summary>
/// P6 spec 13 S3 — the batch-lag gauge's source, the one plan/06 §11 metric that had
/// no measurement behind it.
///
/// It records ONE thing: the broker stamp (<see cref="Ingestion.Contracts.IngestEnvelope.ReceivedAtUtc"/>)
/// of the OLDEST delivery still waiting to be flushed. The age is computed at read time,
/// so a scrape sees the queue's current wait without the gauge ticking anything.
///
/// Why the broker stamp and not the device clock: device skew and an idle device must
/// never look like lag. Why "oldest, stamped once": the lag is how long the head of the
/// queue has waited — a newer arrival must not reset it.
///
/// Honesty: this is the batch queue's contribution to NFR-02's 5 s alert-latency target,
/// not the whole number (rules evaluation and notification time are outside it). Zero
/// means "nothing is waiting", not "measured nothing".
///
/// The clear is sampled, not transactional: <see cref="FlushPump"/> clears when it sees
/// the buffer quiet, so a delivery landing in that instant can make the next scrape read
/// a younger age than the truth. A gauge tolerates that; a ledger would not.
/// </summary>
public sealed class BatchLagGauge
{
    private const long NoWait = long.MinValue;

    private long _waitingSinceTicks = NoWait;

    /// <summary>
    /// A delivery entered the buffer. The FIRST waiting delivery stamps; later ones
    /// leave the stamp alone — the lag is the oldest wait, never the newest arrival.
    /// </summary>
    public void Arrived(DateTimeOffset receivedAtUtc) =>
        Interlocked.CompareExchange(ref _waitingSinceTicks, receivedAtUtc.UtcTicks, NoWait);

    /// <summary>The buffer is quiet again — nothing is waiting.</summary>
    public void Quiet() => Interlocked.Exchange(ref _waitingSinceTicks, NoWait);

    /// <summary>The oldest waiting delivery's broker stamp, or null when nothing waits.</summary>
    public DateTimeOffset? WaitingSince
    {
        get
        {
            var ticks = Interlocked.Read(ref _waitingSinceTicks);
            return ticks == NoWait ? null : new DateTimeOffset(ticks, TimeSpan.Zero);
        }
    }

    /// <summary>
    /// Seconds the oldest waiting delivery has waited. Zero when quiet, and zero when the
    /// broker's clock is ahead of ours — a negative lag would be a lie dressed as a number.
    /// </summary>
    public double AgeSeconds(DateTimeOffset now)
    {
        if (WaitingSince is not { } since) return 0;
        var age = (now - since).TotalSeconds;
        return age > 0 ? age : 0;
    }
}
