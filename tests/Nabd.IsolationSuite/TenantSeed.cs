namespace Nabd.IsolationSuite;

using Npgsql;
using Nabd.Identity;
using Nabd.Identity.Contracts;
using Xunit;

/// <summary>
/// One tenant with a row in every tenant-bearing table, shared by the erasure proof (spec 04 S3) and the
/// export proof (S4). Both need the same thing — a tenant whose absence from a table would be a *real*
/// absence, not an empty table hiding a bug — so the seed lives here once instead of being copied into a
/// second test file. <see cref="Uid"/> is stamped into the tenant name, slug, admin email and device name,
/// which is what lets the export proof search every exported file for the *other* tenant's marker.
/// </summary>
internal sealed record SeededTenant(
    string Uid, Guid Tenant, Guid User, Guid Asset, Guid Device, Guid Rule, Guid Alert)
{
    public string Email => $"seed-{Uid}@isolation.test";
    public string DeviceName => $"Seed Probe {Uid}";
}

internal static class TenantSeed
{
    public static string NewUid() => Guid.NewGuid().ToString("N")[..12].ToLowerInvariant();

    /// <summary>Registers a tenant through the real registration path, then writes one row in every
    /// tenant-bearing table. <paramref name="secondReadingAt"/> adds one extra reading at that instant,
    /// which is how the export proof gets two months of history.</summary>
    public static async Task<SeededTenant> RunAsync(
        PostgresFixture pg, DateTimeOffset? secondReadingAt = null)
    {
        var uid = NewUid();
        var registration = new TenantRegistration(pg.Db);
        var result = await registration.RegisterTenantAsync(new RegisterTenantRequest(
            Name: $"Seed {uid}",
            Slug: $"seed-{uid}",
            AdminEmail: $"seed-{uid}@isolation.test",
            AdminDisplayName: $"Seed Admin {uid}",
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
            VALUES (@tpl, @k, 'قالب', 'Seed Template')
            """, ("tpl", template), ("k", $"seed-{uid}"));

        await Run("""
            INSERT INTO assets.channel_definitions
                (template_id, key, name_ar, name_en, unit, data_type, lower_limit, upper_limit)
            VALUES (@tpl, 'temperature', 'حرارة', 'Temperature', '°C', 'number', 0.0, 100.0)
            """, ("tpl", template));

        await Run("""
            INSERT INTO assets.assets (id, tenant_id, template_id, name, location, is_active)
            VALUES (@a, @t, @tpl, @n, 'Seed Room', true)
            """, ("a", asset), ("t", tenant), ("tpl", template), ("n", $"Seed Asset {uid}"));

        await Run("""
            INSERT INTO assets.devices (id, tenant_id, asset_id, template_id, name, token_hash)
            VALUES (@d, @t, @a, @tpl, @n, @h)
            """, ("d", device), ("t", tenant), ("a", asset), ("tpl", template),
            ("n", $"Seed Probe {uid}"), ("h", $"hash-{device:N}"));

        await Run("""
            INSERT INTO assets.device_credentials_log (device_id, tenant_id, action, actor)
            VALUES (@d, @t, 'issued', 'seed-test')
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
            VALUES (@t, @u, @e, '/alerts', 'en', @m)
            """, ("t", tenant), ("u", user), ("e", $"seed-{uid}@isolation.test"), ("m", $"seed message {uid}"));

        await Run("""
            INSERT INTO telemetry.device_status (device_id, tenant_id, last_seen_at, last_event_time)
            VALUES (@d, @t, now(), now())
            """, ("d", device), ("t", tenant));

        await Run("""
            INSERT INTO telemetry.raw_rejects (time, received_at, reason, payload, tenant_id, device_id)
            VALUES (now(), now(), 'seed-test', 'x'::bytea, @t, @d)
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

        if (secondReadingAt is { } at)
        {
            await Run("""
                INSERT INTO telemetry.readings
                    (time, received_at, tenant_id, device_id, channel_key, value, seq)
                VALUES (@at, @at, @t, @d, 'temperature', 9.1, 2)
                """, ("at", at.UtcDateTime), ("t", tenant), ("d", device));
        }

        return new SeededTenant(uid, tenant, user, asset, device, rule, alert);
    }
}
