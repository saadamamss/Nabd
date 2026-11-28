namespace Nabd.TelemetryStore;

using System.Text.Json;
using Npgsql;
using Nabd.TelemetryStore.Contracts;

/// <summary>
/// The outbox's read side (P4 spec 13 S3): read oldest-first, delete only the ids
/// whose publish returned, prune what nobody drained. Same lane as the writer —
/// nabd_app, no RLS on the table (0033), no tenant scope: the drainer is a system
/// pump, and every row already carries the tenant the door stamped at commit.
/// No locking: S3 is a single drainer by design (spec "Risks": FOR UPDATE SKIP
/// LOCKED is the HA upgrade, not this slice).
/// </summary>
public sealed class PostgresRulesOutbox(TelemetryStoreDb db) : IRulesOutbox
{
    // The ONE wire shape the engine consumes — written by PostgresReadingsStore
    // with the same Web defaults, read back with them here.
    private static readonly JsonSerializerOptions OutboxJson = new(JsonSerializerDefaults.Web);

    public async Task<IReadOnlyList<RulesOutboxRow>> ReadAsync(int limit, CancellationToken ct = default)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            SELECT id, tenant_id, device_id, readings, created_at
              FROM telemetry.rules_outbox
             ORDER BY id
             LIMIT @limit
            """, conn);
        cmd.Parameters.AddWithValue("limit", limit);

        var rows = new List<RulesOutboxRow>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var readings = JsonSerializer.Deserialize<CommittedReading[]>(
                reader.GetString(3), OutboxJson) ?? [];
            rows.Add(new RulesOutboxRow(
                reader.GetInt64(0), reader.GetGuid(1), reader.GetGuid(2),
                readings, reader.GetFieldValue<DateTimeOffset>(4)));
        }
        return rows;
    }

    public async Task DeleteAsync(IReadOnlyList<long> ids, CancellationToken ct = default)
    {
        if (ids.Count == 0) return;   // an empty DELETE is still a round-trip

        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand(
            "DELETE FROM telemetry.rules_outbox WHERE id = ANY(@ids)", conn);
        cmd.Parameters.AddWithValue("ids", ids.ToArray());
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<int> PruneAsync(TimeSpan maxAge, CancellationToken ct = default)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            DELETE FROM telemetry.rules_outbox
             WHERE created_at < now() - make_interval(secs => @seconds)
            """, conn);
        cmd.Parameters.AddWithValue("seconds", maxAge.TotalSeconds);
        return await cmd.ExecuteNonQueryAsync(ct);
    }
}
