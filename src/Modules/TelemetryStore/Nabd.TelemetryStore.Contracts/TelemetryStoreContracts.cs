namespace Nabd.TelemetryStore.Contracts;

public sealed record ReadingBatchDto(Guid TenantId, Guid DeviceId, IReadOnlyList<ReadingDto> Readings);

/// <summary>ReceivedAtUtc rides per reading: the store's received_at column is NOT NULL (0003), and the pipeline's stage 5 stamps it on every normalized reading.</summary>
public sealed record ReadingDto(string ChannelKey, DateTimeOffset TimeUtc, double Value, long Seq, DateTimeOffset ReceivedAtUtc);

/// <summary>
/// The TelemetryStore room's inbound port (03 §3 "offers to others"):
/// deterministic writes only (FR-23, NFR-04). History reads left in P5 spec 04:
/// they live in the Assets room over 0029's aggregates, never over a bare cagg.
/// </summary>
public interface IReadingsStore
{
    /// <summary>Idempotent store: INSERT ... ON CONFLICT DO NOTHING on (device_id, channel_key, time, seq) (FR-23); ack only after commit (NFR-04).</summary>
    Task StoreBatchAsync(ReadingBatchDto batch, CancellationToken ct = default);

    /// <summary>
    /// The flush path's store port (P4 spec 01, Move C): ONE multi-row INSERT
    /// per chunk across ALL devices and tenants of a flush (parallel unnest
    /// arrays — 0003's identity key is conflict-safe cross-tenant). Idempotent
    /// by the same law as StoreBatchAsync (DO NOTHING — retries and broker
    /// redeliveries are free). NEVER throws Npgsql types: driver failures
    /// surface as StoreFlushException (R10 classification inside);
    /// OperationCanceledException passes UNWRAPPED.
    /// </summary>
    Task StoreFlushAsync(IReadOnlyList<FlushReadingDto> readings, CancellationToken ct = default);
}

/// <summary>
/// The TelemetryStore room's device-presence port (plan/05 §9): marks are buffered
/// in memory and flushed as ONE bulk upsert per window — never one UPDATE per
/// reading. The flush CADENCE is hosted in ProcessingHost; the buffer and the
/// write belong to this room.
/// </summary>
public interface IDeviceStatusTracker
{
    /// <summary>Buffer a device's latest presence. O(1), in-memory; the oldest flush window pays the DB, nobody else.</summary>
    Task MarkSeenAsync(Guid deviceId, Guid tenantId, DateTimeOffset lastSeenUtc, DateTimeOffset lastEventTimeUtc, CancellationToken ct = default);

    /// <summary>
    /// The newest mark THIS process has seen for the device (P4 spec 07, plan/04 §6).
    /// Never cleared by a flush — the watchdog overlays it on device_status so the
    /// flush cadence cannot count against the detection budget. null = not seen in
    /// this process (fall back to the durable baseline).
    /// </summary>
    DateTimeOffset? LastSeen(Guid deviceId);
}

/// <summary>
/// One MQTT-path rejection as it lands in telemetry.raw_rejects (migration 0019,
/// P3 spec 06): the RAW bytes verbatim + the catalog reason — recovery first,
/// forensics always (plan/05 §7: nothing silently dropped). Identity may be
/// partial: tenant/device NULLABLE by design (a rejection can precede identity
/// resolution). NOT a hypertable — forensics, not a time series.
/// </summary>
public sealed record RawRejectDto(
    DateTimeOffset TimeUtc,
    DateTimeOffset ReceivedAtUtc,
    Guid? TenantId,
    Guid? DeviceId,
    string Reason,
    byte[] Payload);

/// <summary>
/// The TelemetryStore room's rejection-forensics port (P3 spec 06): append-only
/// INSERTs (0019 gives nabd_app no UPDATE/DELETE on raw forensics).
/// </summary>
public interface IRawRejectStore
{
    Task StoreAsync(RawRejectDto reject, CancellationToken ct = default);
}


/// <summary>
/// ONE reading as the flush carries it (P4 spec 01, Move C): tenant and device
/// ride PER ROW — a flush spans many devices and tenants, and the single
/// INSERT is cross-tenant by law (R4: tenant_id is a plain column — 0003/0018;
/// the identity key (device_id, channel_key, time, seq) is conflict-safe).
/// </summary>
public sealed record FlushReadingDto(
    Guid TenantId, Guid DeviceId, string ChannelKey,
    DateTimeOffset TimeUtc, double Value, long Seq, DateTimeOffset ReceivedAtUtc);

/// <summary>
/// The ONLY durable-write failure surface the flush path ever sees besides
/// OperationCanceledException (P4 spec 01, R10): the room wall law says
/// Ingestion NEVER references Npgsql — so the store classifies the driver's
/// exception ONCE, here, carrying the SQLSTATE and the R10 verdict: SQLSTATE
/// class 22 (data exceptions) + 23514 (check violation) are the ONLY
/// deterministic row-content failures (the poison ladder's world); everything
/// else — known or unknown — is transient (abort-all, re-buffer, zero acks).
/// An EMPTY SqlState = a driver/connection failure (no SQLSTATE exists) —
/// transient by definition. OperationCanceledException is NEVER wrapped
/// (cooperative shutdown is not a verdict).
/// </summary>
public sealed class StoreFlushException(string sqlState, bool isDeterministic, Exception innerException)
    : Exception($"readings flush failed (SQLSTATE '{sqlState}', deterministic={isDeterministic})", innerException)
{
    public string SqlState { get; } = sqlState;
    public bool IsDeterministic { get; } = isDeterministic;
}

/// <summary>
/// P4 spec 04: the COMMITTED fact — published by the flush pump only after its
/// INSERT returned. The threshold engine consumes exactly this type, so a
/// reading that is not durable can never raise an alert (R-law). It also rides
/// inside CrossingDetected/ConditionRestored so Alerting gets the observed value.
/// </summary>
public sealed record CommittedReading(
    Guid DeviceId, string ChannelKey, double Value, DateTimeOffset TimeUtc);

public sealed record CommittedBatch(
    Guid TenantId, Guid DeviceId, IReadOnlyList<CommittedReading> Readings);

/// <summary>
/// ONE telemetry.rules_outbox row as the drainer reads it (P4 spec 13 S3): the
/// committed batch plus the id the drainer deletes ONCE ITS PUBLISH RETURNED.
/// </summary>
public sealed record RulesOutboxRow(
    long Id, Guid TenantId, Guid DeviceId,
    IReadOnlyList<CommittedReading> Readings, DateTimeOffset CreatedAt);

/// <summary>
/// The outbox's read side (P4 spec 13 S3, D13-3): the transactional outbox that
/// closes gap (a) — an HTTP batch's evaluation survives a ProcessingHost outage
/// instead of being lost to a broker blip. The drainer publishes each row as a
/// <see cref="CommittedBatch"/> and deletes it only after the publish returned;
/// redelivery is harmless because the engine's 60 s window drops what it already
/// evaluated. One drainer, no locking (a second host would double-publish, which
/// the engine absorbs — noted, not designed for).
/// </summary>
public interface IRulesOutbox
{
    /// <summary>Oldest-first (id order), at most <paramref name="limit"/> tickets.</summary>
    Task<IReadOnlyList<RulesOutboxRow>> ReadAsync(int limit, CancellationToken ct = default);

    /// <summary>Delete the tickets whose publish succeeded. Never called before the publish.</summary>
    Task DeleteAsync(IReadOnlyList<long> ids, CancellationToken ct = default);

    /// <summary>Delete tickets older than <paramref name="maxAge"/>; returns the count the warning names.</summary>
    Task<int> PruneAsync(TimeSpan maxAge, CancellationToken ct = default);
}
