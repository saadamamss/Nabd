namespace Nabd.IsolationSuite;

using Npgsql;
using Nabd.Identity;
using Nabd.Identity.Contracts;
using Xunit;

// P7 spec 04 S2 — the retention proof behind the privacy page's "raw readings are kept
// 180 days" (NFR-11). One container per class; the schema comes from the shipped
// migration, so these facts read the same timescaledb_information rows the scheduler
// acts on — not a paraphrase of them.
//
// The shape the spec (D5) assumed — one add_retention_policy per table — cannot hold:
// raw_rejects (0019) and rules_outbox (0033) are plain tables on purpose, and
// add_retention_policy refuses them ("is not a hypertable or a continuous aggregate",
// measured on 2.17.2-pg16). Those two are pruned by one house function on one daily
// job. Both paths are pinned here; the deviation is recorded in phases/P7/04.
public sealed class RetentionPolicyTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static string Uid() => Guid.NewGuid().ToString("N")[..10].ToLowerInvariant();

    private Task<long> CountAsync(string sql, params (string Name, object Value)[] args)
        => ScalarAsync<long>(sql, args);

    private async Task<T> ScalarAsync<T>(string sql, params (string Name, object Value)[] args)
    {
        await using var conn = await pg.Owner.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value);
        return (T)(await cmd.ExecuteScalarAsync())!;
    }

    private async Task ExecAsync(string sql, params (string Name, object Value)[] args)
    {
        await using var conn = await pg.Owner.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value);
        await cmd.ExecuteNonQueryAsync();
    }

    /// <summary>
    /// A real tenant, asset and device — readings carry an FK to the device. Registered
    /// through the product's own door so the seed cannot drift from what a pilot sees.
    /// </summary>
    private async Task<(Guid Tenant, Guid Device)> SeedDeviceAsync()
    {
        var registration = new TenantRegistration(pg.Db);
        var uid = Uid();
        var result = await registration.RegisterTenantAsync(new RegisterTenantRequest(
            Name: $"Retention {uid}",
            Slug: $"ret-{uid}",
            AdminEmail: $"ret-{uid}@retention.test",
            AdminDisplayName: "Retention Admin",
            AdminPassword: "CorrectHorse1",
            AdminLocale: "en"));
        Assert.True(result.IsSuccess, $"SETUP failed (registration): {result.Error}");
        var tenant = result.Value.Tenant.TenantId;

        Guid template, asset, device = Guid.NewGuid();
        await using var conn = await pg.Owner.OpenConnectionAsync();

        await using (var tpl = new NpgsqlCommand("""
            INSERT INTO assets.asset_type_templates (key, name_ar, name_en)
            VALUES (@k, 'قالب احتفاظ', 'Retention Template')
            RETURNING id
            """, conn))
        {
            tpl.Parameters.AddWithValue("k", $"ret-{uid}");
            template = (Guid)(await tpl.ExecuteScalarAsync())!;
        }

        await using (var ch = new NpgsqlCommand("""
            INSERT INTO assets.channel_definitions
                (template_id, key, name_ar, name_en, unit, data_type, lower_limit, upper_limit)
            VALUES (@t, 'temperature', 'حرارة', 'Temperature', '°C', 'number', 0.0, 100.0)
            """, conn))
        {
            ch.Parameters.AddWithValue("t", template);
            await ch.ExecuteNonQueryAsync();
        }

        await using (var a = new NpgsqlCommand("""
            INSERT INTO assets.assets (id, tenant_id, template_id, name, is_active)
            VALUES (@id, @tenant, @template, 'Retention Asset', true)
            """, conn))
        {
            asset = Guid.NewGuid();
            a.Parameters.AddWithValue("id", asset);
            a.Parameters.AddWithValue("tenant", tenant);
            a.Parameters.AddWithValue("template", template);
            await a.ExecuteNonQueryAsync();
        }

        await using (var d = new NpgsqlCommand("""
            INSERT INTO assets.devices (id, tenant_id, asset_id, template_id, name, token_hash)
            VALUES (@id, @tenant, @asset, @template, 'Retention Probe', @hash)
            """, conn))
        {
            d.Parameters.AddWithValue("id", device);
            d.Parameters.AddWithValue("tenant", tenant);
            d.Parameters.AddWithValue("asset", asset);
            d.Parameters.AddWithValue("template", template);
            d.Parameters.AddWithValue("hash", $"hash-{device:N}");
            await d.ExecuteNonQueryAsync();
        }

        return (tenant, device);
    }

    private Task SeedReadingAsync(
        Guid tenant, Guid device, int daysOld, string channel, double value)
        => ExecAsync("""
            INSERT INTO telemetry.readings
                (time, received_at, tenant_id, device_id, channel_key, value, seq)
            VALUES (now() - make_interval(days => @days), now(), @tenant, @device, @channel, @value, 1)
            """,
            ("days", daysOld), ("tenant", tenant), ("device", device),
            ("channel", channel), ("value", value));

    [Fact]
    public async Task readings_carry_exactly_one_180_day_retention_policy()
    {
        var count = await CountAsync("""
            SELECT count(*)
              FROM timescaledb_information.jobs
             WHERE proc_name = 'policy_retention'
               AND hypertable_schema = 'telemetry'
               AND hypertable_name   = 'readings'
            """);
        Assert.Equal(1L, count);

        var dropAfter = await ScalarAsync<string>("""
            SELECT config->>'drop_after'
              FROM timescaledb_information.jobs
             WHERE proc_name = 'policy_retention'
               AND hypertable_schema = 'telemetry'
               AND hypertable_name   = 'readings'
            """);
        Assert.Equal("180 days", dropAfter);
    }

    [Fact]
    public async Task the_180_day_cutoff_drops_a_200_day_chunk_and_keeps_179_days()
    {
        var (tenant, device) = await SeedDeviceAsync();
        var channel = $"retention-{Uid()}";

        await SeedReadingAsync(tenant, device, daysOld: 200, channel, value: 200);
        await SeedReadingAsync(tenant, device, daysOld: 179, channel, value: 179);

        Assert.Equal(2L, await CountAsync(
            "SELECT count(*) FROM telemetry.readings WHERE channel_key = @c", ("c", channel)));

        // The window comes from the policy itself, so this fact proves the shipped number's
        // meaning (200 gone, 179 kept) instead of repeating the number it was written with.
        var window = await ScalarAsync<string>("""
            SELECT config->>'drop_after'
              FROM timescaledb_information.jobs
             WHERE proc_name = 'policy_retention'
               AND hypertable_schema = 'telemetry'
               AND hypertable_name   = 'readings'
            """);
        Assert.False(string.IsNullOrEmpty(window), "no retention policy on telemetry.readings");

        // The policy job's own mechanism, run forward: Timescale 2.17.2 has no dry_run,
        // so the cutoff is proven by the drop itself (the container is disposable).
        await ExecAsync(
            "SELECT drop_chunks('telemetry.readings', older_than => now() - @w::interval)",
            ("w", window));

        Assert.Equal(1L, await CountAsync(
            "SELECT count(*) FROM telemetry.readings WHERE channel_key = @c", ("c", channel)));
        Assert.Equal(179d, await ScalarAsync<double>(
            "SELECT max(value) FROM telemetry.readings WHERE channel_key = @c", ("c", channel)));
    }

    [Fact]
    public async Task the_short_lived_tables_carry_one_scheduled_prune_job()
    {
        var count = await CountAsync("""
            SELECT count(*)
              FROM timescaledb_information.jobs
             WHERE proc_schema = 'telemetry'
               AND proc_name   = 'prune_short_lived'
            """);
        Assert.Equal(1L, count);

        var shape = await ScalarAsync<string>("""
            SELECT schedule_interval::text || '|' || scheduled::text
              FROM timescaledb_information.jobs
             WHERE proc_schema = 'telemetry'
               AND proc_name   = 'prune_short_lived'
            """);
        var parts = shape.Split('|');

        Assert.Equal("1 day", parts[0]);
        Assert.Equal("true", parts[1]);
    }

    [Fact]
    public async Task the_prune_function_deletes_past_30_and_7_days_only()
    {
        // No FK on tenant_id in either table by design (0003/0033): a deleted device must
        // not block a write that already passed the door. Here the id is only a marker.
        var marker = Guid.NewGuid();
        var reason = $"retention-{Uid()}";

        await ExecAsync("""
            INSERT INTO telemetry.raw_rejects (time, received_at, tenant_id, reason, payload)
            VALUES (now() - interval '31 days', now(), @t, @r || '-old', decode('00', 'hex')),
                   (now() - interval '29 days', now(), @t, @r || '-new', decode('00', 'hex'))
            """, ("t", marker), ("r", reason));

        await ExecAsync("""
            INSERT INTO telemetry.rules_outbox (tenant_id, device_id, readings, created_at)
            VALUES (@t, gen_random_uuid(), '[1]'::jsonb, now() - interval '8 days'),
                   (@t, gen_random_uuid(), '[1]'::jsonb, now() - interval '6 days')
            """, ("t", marker));

        await ExecAsync("SELECT telemetry.prune_short_lived()");

        Assert.Equal(1L, await CountAsync(
            "SELECT count(*) FROM telemetry.raw_rejects WHERE tenant_id = @t", ("t", marker)));
        Assert.Equal(1L, await CountAsync(
            "SELECT count(*) FROM telemetry.raw_rejects WHERE reason = @r || '-new'", ("r", reason)));
        Assert.Equal(1L, await CountAsync(
            "SELECT count(*) FROM telemetry.rules_outbox WHERE tenant_id = @t", ("t", marker)));
    }

    [Fact]
    public async Task no_retention_policy_exists_on_device_status_or_the_aggregates()
    {
        // device_status is current state (one row per device, removed with its tenant);
        // a raw drop policy must never reach a continuous aggregate's materialization.
        Assert.Equal(0L, await CountAsync("""
            SELECT count(*)
              FROM timescaledb_information.jobs
             WHERE proc_name = 'policy_retention'
               AND hypertable_name IN ('device_status', 'readings_hourly', 'readings_daily')
            """));

        Assert.Equal(1L, await CountAsync(
            "SELECT count(*) FROM timescaledb_information.jobs WHERE proc_name = 'policy_retention'"));
    }

    [Fact]
    public async Task re_applying_the_migration_is_a_no_op()
    {
        var sql = await File.ReadAllTextAsync(
            Path.Combine(RepoPaths.Migrations(), "0047__retention.sql"));
        await ExecAsync(sql);

        Assert.Equal(1L, await CountAsync(
            "SELECT count(*) FROM timescaledb_information.jobs WHERE proc_name = 'policy_retention'"));
        Assert.Equal(1L, await CountAsync("""
            SELECT count(*)
              FROM timescaledb_information.jobs
             WHERE proc_schema = 'telemetry' AND proc_name = 'prune_short_lived'
            """));
    }
}
