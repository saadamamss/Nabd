namespace Nabd.IsolationSuite;

using Npgsql;
using Nabd.Identity;
using Nabd.Identity.Contracts;
using Xunit;

// P7 spec 04 S3 — the erasure proof behind "delete on request" (NFR-13, plan/07 §12).
//
// The file under test is the shipped `scripts/erase-tenant.sql`, read from the repo and
// run byte for byte on the owner lane (RLS off), exactly as `scripts/erase-tenant.sh`
// runs it on the rig. The tenant id and the mode arrive as session settings rather than
// psql variables on purpose: a psql-only `:'tenant'` would force this test to rewrite the
// shipped text before running it, which proves a copy instead of the file.
//
// S3a pins the two walls: an unlisted tenant-bearing table aborts the run and names
// itself, and a dry run prints counts without changing a row. S3b adds execute.
public sealed class TenantErasureTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static string Uid() => Guid.NewGuid().ToString("N")[..12].ToLowerInvariant();

    private async Task<string> ScriptAsync() =>
        await File.ReadAllTextAsync(Path.Combine(RepoPaths.Scripts(), "erase-tenant.sql"));

    private async Task RunAsync(string mode, Guid tenant)
    {
        var sql = await ScriptAsync();
        await using var conn = await pg.Owner.OpenConnectionAsync();
        await using (var setting = new NpgsqlCommand("SELECT set_config('nabd.tenant', @t, false)", conn))
        {
            setting.Parameters.AddWithValue("t", tenant.ToString());
            await setting.ExecuteNonQueryAsync();
        }
        await using (var setting = new NpgsqlCommand("SELECT set_config('nabd.mode', @m, false)", conn))
        {
            setting.Parameters.AddWithValue("m", mode);
            await setting.ExecuteNonQueryAsync();
        }
        await using var cmd = new NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync();
    }

    private async Task<long> CountAsync(string sql, params (string Name, object Value)[] args)
    {
        await using var conn = await pg.Owner.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value);
        return (long)(await cmd.ExecuteScalarAsync())!;
    }

    private async Task ExecAsync(string sql, params (string Name, object Value)[] args)
    {
        await using var conn = await pg.Owner.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value);
        await cmd.ExecuteNonQueryAsync();
    }

    /// <summary>Rows for one seeded tenant in every tenant-bearing table, so a delete that
    /// misses one shows up as a non-zero leftover instead of passing on an empty table.</summary>
    private sealed record Seeded(Guid Tenant, Guid User, Guid Asset, Guid Device, Guid Rule, Guid Alert);

    private async Task<Seeded> SeedAsync()
    {
        var uid = Uid();
        var registration = new TenantRegistration(pg.Db);
        var result = await registration.RegisterTenantAsync(new RegisterTenantRequest(
            Name: $"Erase {uid}",
            Slug: $"erase-{uid}",
            AdminEmail: $"erase-{uid}@erasure.test",
            AdminDisplayName: "Erase Admin",
            AdminPassword: "CorrectHorse1",
            AdminLocale: "en"));
        Assert.True(result.IsSuccess, $"SETUP failed (registration): {result.Error}");

        var tenant = result.Value.Tenant.TenantId;
        var user = result.Value.AdminUser.UserId;
        var template = Guid.NewGuid();
        var asset = Guid.NewGuid();
        var device = Guid.NewGuid();
        var rule = Guid.NewGuid();
        var alert = Guid.NewGuid();

        await using var conn = await pg.Owner.OpenConnectionAsync();

        async Task Run(string sql, params (string Name, object Value)[] args)
        {
            await using var cmd = new NpgsqlCommand(sql, conn);
            for (var i = 0; i < args.Length; i++) cmd.Parameters.Add(new NpgsqlParameter(args[i].Name, args[i].Value));
            await cmd.ExecuteNonQueryAsync();
        }

        await Run("""
            INSERT INTO assets.asset_type_templates (id, key, name_ar, name_en)
            VALUES (@tpl, @k, 'قالب حذف', 'Erasure Template')
            """, ("tpl", template), ("k", $"erase-{uid}"));

        await Run("""
            INSERT INTO assets.channel_definitions
                (template_id, key, name_ar, name_en, unit, data_type, lower_limit, upper_limit)
            VALUES (@tpl, 'temperature', 'حرارة', 'Temperature', '°C', 'number', 0.0, 100.0)
            """, ("tpl", template));

        await Run("""
            INSERT INTO assets.assets (id, tenant_id, template_id, name, is_active)
            VALUES (@a, @t, @tpl, 'Erase Asset', true)
            """, ("a", asset), ("t", tenant), ("tpl", template));

        await Run("""
            INSERT INTO assets.devices (id, tenant_id, asset_id, template_id, name, token_hash)
            VALUES (@d, @t, @a, @tpl, 'Erase Probe', @h)
            """, ("d", device), ("t", tenant), ("a", asset), ("tpl", template),
            ("h", $"hash-{device:N}"));

        await Run("""
            INSERT INTO assets.device_credentials_log (device_id, tenant_id, action, actor)
            VALUES (@d, @t, 'issued', 'erase-test')
            """, ("d", device), ("t", tenant));

        await Run("""
            INSERT INTO rules.rules
                (id, tenant_id, device_id, rule_type, channel_key, threshold_high,
                 severity, duration_seconds, cooldown_minutes)
            VALUES (@r, @t, @d, 'above', 'temperature', 8.5, 'warn', 1, 0)
            """, ("r", rule), ("t", tenant), ("d", device));

        await Run("""
            INSERT INTO rules.mute_windows (tenant_id, rule_id, day_of_week, start_minute, end_minute)
            VALUES (@t, @r, 1, 60, 120)
            """, ("t", tenant), ("r", rule));

        await Run("""
            INSERT INTO alerting.alerts
                (id, tenant_id, asset_id, rule_id, type, severity, status, opened_at, title, detail)
            VALUES (@al, @t, @a, @r, 'threshold', 'warn', 'open', now(), '{}'::jsonb, '{}'::jsonb)
            """, ("al", alert), ("t", tenant), ("a", asset), ("r", rule));

        await Run("""
            INSERT INTO alerting.alert_events (tenant_id, alert_id, event, at)
            VALUES (@t, @al, 'opened', now())
            """, ("t", tenant), ("al", alert));

        await Run("""
            INSERT INTO alerting.notification_log (tenant_id, alert_id, channel, status)
            VALUES (@t, @al, 'dashboard', 'sent')
            """, ("t", tenant), ("al", alert));

        await Run("""
            INSERT INTO notifications.user_channels (user_id, tenant_id, channel)
            VALUES (@u, @t, 'telegram')
            """, ("u", user), ("t", tenant));

        await Run("""
            INSERT INTO feedback.messages (tenant_id, user_id, author_email, page, locale, message)
            VALUES (@t, @u, @e, '/alerts', 'en', 'erase this message')
            """, ("t", tenant), ("u", user), ("e", $"erase-{uid}@erasure.test"));

        await Run("""
            INSERT INTO telemetry.device_status (device_id, tenant_id, last_seen_at, last_event_time)
            VALUES (@d, @t, now(), now())
            """, ("d", device), ("t", tenant));

        await Run("""
            INSERT INTO telemetry.raw_rejects (time, received_at, reason, payload, tenant_id, device_id)
            VALUES (now(), now(), 'erase-test', 'x'::bytea, @t, @d)
            """, ("t", tenant), ("d", device));

        await Run("""
            INSERT INTO telemetry.rules_outbox (tenant_id, device_id, readings)
            VALUES (@t, @d, '[{"channel_key":"temperature","value":8.6}]'::jsonb)
            """, ("t", tenant), ("d", device));

        await Run("""
            INSERT INTO telemetry.readings
                (time, received_at, tenant_id, device_id, channel_key, value, seq)
            VALUES (now(), now(), @t, @d, 'temperature', 8.6, 1)
            """, ("t", tenant), ("d", device));

        return new Seeded(tenant, user, asset, device, rule, alert);
    }

    /// <summary>The 16 base tables that carry tenant_id today (cagg storage is separate).</summary>
    private static readonly string[] Tables =
    [
        "alerting.alert_events", "alerting.alerts", "alerting.notification_log",
        "assets.assets", "assets.device_credentials_log", "assets.devices",
        "feedback.messages", "identity.user_roles", "identity.users",
        "notifications.user_channels", "rules.mute_windows", "rules.rules",
        "telemetry.device_status", "telemetry.raw_rejects", "telemetry.readings",
        "telemetry.rules_outbox",
    ];

    private async Task<long> RemainingRowsAsync(Guid tenant)
    {
        var total = 0L;
        foreach (var table in Tables)
            total += await CountAsync($"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", tenant));
        return total;
    }

    /// <summary>The cagg's materialized storage, looked up the same way the script does.</summary>
    private async Task<string> CaggStorageAsync(string view)
    {
        await using var conn = await pg.Owner.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand("""
            SELECT materialization_hypertable_schema || '.' || materialization_hypertable_name
              FROM timescaledb_information.continuous_aggregates
             WHERE view_schema || '.' || view_name = @v
            """, conn);
        cmd.Parameters.AddWithValue("v", view);
        return (string)(await cmd.ExecuteScalarAsync())!;
    }

    [Fact]
    public async Task an_unlisted_tenant_bearing_table_aborts_the_run_and_is_named()
    {
        var probe = $"erase_probe_{Uid()}";

        try
        {
            await ExecAsync($"""CREATE TABLE public.{probe} (tenant_id uuid NOT NULL)""");

            var failure = await Assert.ThrowsAsync<PostgresException>(
                () => RunAsync("dry-run", Guid.NewGuid()));

            Assert.Contains(probe, failure.MessageText);
            Assert.Contains("not in this script", failure.MessageText);
        }
        finally
        {
            await ExecAsync($"""DROP TABLE IF EXISTS public.{probe}""");
        }
    }

    /// <summary>Rows across the tables this slice checks before/after a dry run.</summary>
    private Task<long> SumAsync(Guid tenant) => CountAsync("""
        SELECT sum(n)::bigint FROM (
            SELECT count(*) n FROM alerting.alerts WHERE tenant_id = @t
            UNION ALL SELECT count(*) FROM assets.assets WHERE tenant_id = @t
            UNION ALL SELECT count(*) FROM assets.devices WHERE tenant_id = @t
            UNION ALL SELECT count(*) FROM telemetry.readings WHERE tenant_id = @t
            UNION ALL SELECT count(*) FROM feedback.messages WHERE tenant_id = @t
        ) counts
        """, ("t", tenant));

    [Fact]
    public async Task a_dry_run_prints_the_counts_and_changes_nothing()
    {
        var seeded = await SeedAsync();

        var before = await SumAsync(seeded.Tenant);
        Assert.True(before >= 5, $"SETUP seeded only {before} rows");

        await RunAsync("dry-run", seeded.Tenant);

        Assert.Equal(before, await SumAsync(seeded.Tenant));
        Assert.Equal(1L, await CountAsync(
            "SELECT count(*) FROM identity.tenants WHERE id = @t", ("t", seeded.Tenant)));
    }

    [Fact]
    public async Task execute_leaves_zero_rows_in_every_tenant_table_and_no_tenant_row()
    {
        var (seeded, other) = (await SeedAsync(), await SeedAsync());

        var seededRows = await RemainingRowsAsync(seeded.Tenant);
        Assert.True(seededRows >= Tables.Length,
            $"SETUP: the seed must put a row in every listed table, found {seededRows}");

        await RunAsync("execute", seeded.Tenant);

        foreach (var table in Tables)
            Assert.Equal(0L, await CountAsync(
                $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", seeded.Tenant)));

        Assert.Equal(0L, await CountAsync(
            "SELECT count(*) FROM identity.tenants WHERE id = @t", ("t", seeded.Tenant)));

        // the other tenant is untouched, in every table
        Assert.Equal(1L, await CountAsync(
            "SELECT count(*) FROM identity.tenants WHERE id = @t", ("t", other.Tenant)));
        Assert.True(await RemainingRowsAsync(other.Tenant) >= Tables.Length);

        // a second run refuses: a gone tenant must never look like a finished erase
        var again = await Assert.ThrowsAsync<PostgresException>(
            () => RunAsync("execute", seeded.Tenant));
        Assert.Contains("no tenant", again.MessageText);
    }

    [Fact]
    public async Task the_cagg_stores_lose_the_tenant_too()
    {
        var seeded = await SeedAsync();
        var hourly = await CaggStorageAsync("telemetry.readings_hourly");
        var daily = await CaggStorageAsync("telemetry.readings_daily");

        // the daily cagg refuses a window narrower than its bucket, so both get four days
        var windowEnd = DateTime.UtcNow.AddDays(1);
        var windowStart = windowEnd.AddDays(-4);

        await ExecAsync("CALL refresh_continuous_aggregate('telemetry.readings_hourly', @a, @b)",
            ("a", windowStart), ("b", windowEnd));
        await ExecAsync("CALL refresh_continuous_aggregate('telemetry.readings_daily', @a, @b)",
            ("a", windowStart), ("b", windowEnd));

        Assert.True(await CountAsync(
            $"SELECT count(*) FROM {hourly} WHERE tenant_id = @t", ("t", seeded.Tenant)) > 0,
            "SETUP: nothing materialized into the hourly cagg");
        Assert.True(await CountAsync(
            $"SELECT count(*) FROM {daily} WHERE tenant_id = @t", ("t", seeded.Tenant)) > 0,
            "SETUP: nothing materialized into the daily cagg");

        await RunAsync("execute", seeded.Tenant);

        Assert.Equal(0L, await CountAsync(
            $"SELECT count(*) FROM {hourly} WHERE tenant_id = @t", ("t", seeded.Tenant)));
        Assert.Equal(0L, await CountAsync(
            $"SELECT count(*) FROM {daily} WHERE tenant_id = @t", ("t", seeded.Tenant)));
    }
}
