namespace Nabd.TelemetryStore;

using System.Text.Json;
using Nabd.TelemetryStore.Contracts;

/// <summary>
/// The real batch writer (P3 spec 04, FR-23 + NFR-04; P4 spec 13 S2 adds the
/// ticket). Each chunk is ONE multi-row parameterized INSERT … SELECT FROM
/// unnest(…) with ON CONFLICT (device_id, channel_key, time, seq) DO NOTHING —
/// 0003's readings_identity_uq (NULLS NOT DISTINCT). Idempotent by construction:
/// retries and broker redeliveries are free. COPY is deliberately NOT used —
/// it cannot skip duplicates (plan/05 §6). The batch-size knob
/// (Ingestion:BatchSize, default 500 — plan/09 §4.2) chunks transparently;
/// measure later, don't tune now.
///
/// The WHOLE batch (every chunk + one telemetry.rules_outbox ticket) is ONE
/// transaction: either the readings are durable AND queued for evaluation, or
/// neither happened. The ticket means "evaluate these" — it is written even when
/// every reading was already stored (0 rows inserted); the engine drops history.
/// </summary>
public sealed class PostgresReadingsStore(TelemetryStoreDb db, int batchSize = 500) : IReadingsStore
{
    // The engine consumes CommittedReading's wire shape ({deviceId, channelKey,
    // value, timeUtc}) — one shape only, camelCase by the Web defaults.
    private static readonly JsonSerializerOptions OutboxJson = new(JsonSerializerDefaults.Web);

    public async Task StoreBatchAsync(ReadingBatchDto batch, CancellationToken ct = default)
    {
        if (batch.Readings.Count == 0) return;   // an empty batch is not a ticket

        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        foreach (var chunk in batch.Readings.Chunk(batchSize))
        {
            // ONE statement per chunk, all inside the batch's transaction. Ack
            // (the caller's job) fires only after the COMMIT below — a crash
            // between commit and ack = redelivery = no-op here.
            await using var cmd = new Npgsql.NpgsqlCommand("""
                INSERT INTO telemetry.readings
                    (time, received_at, tenant_id, device_id, channel_key, value, seq)
                SELECT * FROM unnest(
                    @times::timestamptz[], @received::timestamptz[], @tenants::uuid[],
                    @devices::uuid[], @channels::text[], @values::float8[], @seqs::bigint[])
                ON CONFLICT (device_id, channel_key, time, seq) DO NOTHING
                """, conn, tx);

            cmd.Parameters.AddWithValue("times", chunk.Select(r => r.TimeUtc).ToArray());
            cmd.Parameters.AddWithValue("received", chunk.Select(r => r.ReceivedAtUtc).ToArray());
            cmd.Parameters.AddWithValue("tenants", chunk.Select(_ => batch.TenantId).ToArray());
            cmd.Parameters.AddWithValue("devices", chunk.Select(_ => batch.DeviceId).ToArray());
            cmd.Parameters.AddWithValue("channels", chunk.Select(r => r.ChannelKey).ToArray());
            cmd.Parameters.AddWithValue("values", chunk.Select(r => r.Value).ToArray());
            cmd.Parameters.AddWithValue("seqs", chunk.Select(r => r.Seq).ToArray());

            await cmd.ExecuteNonQueryAsync(ct);
        }

        // The ticket: same transaction as the readings, so "stored" and "queued
        // for evaluation" are one fact. S3's drainer publishes it as CommittedBatch.
        await using (var ticket = new Npgsql.NpgsqlCommand("""
            INSERT INTO telemetry.rules_outbox (tenant_id, device_id, readings)
            VALUES (@tenant, @device, @readings::jsonb)
            """, conn, tx))
        {
            ticket.Parameters.AddWithValue("tenant", batch.TenantId);
            ticket.Parameters.AddWithValue("device", batch.DeviceId);
            ticket.Parameters.AddWithValue("readings", JsonSerializer.Serialize(
                batch.Readings
                    .Select(r => new CommittedReading(batch.DeviceId, r.ChannelKey, r.Value, r.TimeUtc))
                    .ToArray(),
                OutboxJson));
            await ticket.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
    }

    public async Task StoreFlushAsync(IReadOnlyList<FlushReadingDto> readings, CancellationToken ct = default)
    {
        if (readings.Count == 0) return;

        try
        {
            // The open is INSIDE the classification scope too: a dead port /
            // unreachable host throws from HERE (the driver's NpgsqlException),
            // and the wall law says Ingestion never sees an Npgsql type — so
            // connection failures wrap exactly like statement failures (R10).
            await using var conn = await db.OpenConnectionAsync(ct);
            foreach (var chunk in readings.Chunk(batchSize))
            {
                // ONE statement per chunk = its own atomic commit — the SAME
                // unnest pattern StoreBatchAsync proved (spec 04), widened to
                // per-row tenants/devices (a flush spans both). DO NOTHING
                // keeps it idempotent: retries and redeliveries are free.
                await using var cmd = new Npgsql.NpgsqlCommand("""
                    INSERT INTO telemetry.readings
                        (time, received_at, tenant_id, device_id, channel_key, value, seq)
                    SELECT * FROM unnest(
                        @times::timestamptz[], @received::timestamptz[], @tenants::uuid[],
                        @devices::uuid[], @channels::text[], @values::float8[], @seqs::bigint[])
                    ON CONFLICT (device_id, channel_key, time, seq) DO NOTHING
                    """, conn);

                cmd.Parameters.AddWithValue("times", chunk.Select(r => r.TimeUtc).ToArray());
                cmd.Parameters.AddWithValue("received", chunk.Select(r => r.ReceivedAtUtc).ToArray());
                cmd.Parameters.AddWithValue("tenants", chunk.Select(r => r.TenantId).ToArray());
                cmd.Parameters.AddWithValue("devices", chunk.Select(r => r.DeviceId).ToArray());
                cmd.Parameters.AddWithValue("channels", chunk.Select(r => r.ChannelKey).ToArray());
                cmd.Parameters.AddWithValue("values", chunk.Select(r => r.Value).ToArray());
                cmd.Parameters.AddWithValue("seqs", chunk.Select(r => r.Seq).ToArray());

                await cmd.ExecuteNonQueryAsync(ct);
            }
        }
        catch (OperationCanceledException)
        {
            throw;   // cooperative shutdown — NEVER wrapped, NEVER a verdict:
                     // the pump's shutdown path must tell cancel apart from fail
        }
        catch (Npgsql.PostgresException pge)
        {
            // THE one classification point (R10): class 22 data exceptions +
            // 23514 check violations are the only deterministic row-content
            // failures; everything else is transient (abort-all, re-buffer).
            throw new StoreFlushException(pge.SqlState, IsDeterministicSqlState(pge.SqlState), pge);
        }
        catch (Npgsql.NpgsqlException e)
        {
            // driver/connection failure — no SQLSTATE exists; transient by
            // definition (an unknown error is transient, never a receipt)
            throw new StoreFlushException(string.Empty, isDeterministic: false, e);
        }
    }

    /// <summary>
    /// R10's deterministic set: class 22 (data exceptions — 22003 overflow,
    /// 22008, 22P02, …) + 23514 (check violation). NOT deterministic: 23503
    /// (missing device — the NEXT flush re-resolves it away, R3), 40001,
    /// 53100, and everything unknown.
    /// </summary>
    internal static bool IsDeterministicSqlState(string sqlState) =>
        sqlState.StartsWith("22", StringComparison.Ordinal) || sqlState == "23514";
}
