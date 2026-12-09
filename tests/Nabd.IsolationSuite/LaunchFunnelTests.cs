namespace Nabd.IsolationSuite;

using System.Text.RegularExpressions;
using Npgsql;
using Xunit;

// P7 spec 06 S6 — the funnel proof behind the launch gate's two database signals.
//
// The file under test is the shipped `scripts/launch-funnel.sql`, read from the repo and run
// byte for byte on the owner lane (RLS off), exactly as `scripts/launch-funnel.sh` runs it.
// The demo uuid arrives as a session setting rather than a psql variable, for the same reason
// the erasure script does (F1): the suite must run the shipped text, not a rewritten copy.
//
// Every fact seeds inside a transaction and rolls back, so the fixture's database is empty
// for the next fact — fact 4 depends on that.
public sealed class LaunchFunnelTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private sealed record ActivationRow(
        string Scope, long Signups, long Activated, double ActivatedPct, long Within60, double Within60Pct);

    private sealed record LatencyRow(string Scope, long N, double P50, double P95, double Max);

    private sealed record WeekRow(DateTime WeekStart, long Real, long Demo);

    private sealed record NoteRow(string DemoText, string DemoState, string Note);

    private async Task<NpgsqlConnection> BeginAsync()
    {
        var conn = await pg.Owner.OpenConnectionAsync();
        await ExecAsync(conn, "BEGIN");
        return conn;
    }

    private static async Task ExecAsync(NpgsqlConnection conn, string sql,
        params (string Name, object Value)[] args)
    {
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value);
        await cmd.ExecuteNonQueryAsync();
    }

    /// <summary>One template, then a tenant + asset per entry, plus an alert when ActivatedAt is set.</summary>
    private static async Task SeedAsync(NpgsqlConnection conn,
        params (Guid Id, DateTimeOffset Created, DateTimeOffset? Activated)[] tenants)
    {
        var template = Guid.NewGuid();
        await ExecAsync(conn, """
            INSERT INTO assets.asset_type_templates (id, key, name_ar, name_en)
            VALUES (@t, @k, 'قالب', 'Funnel Template')
            """, ("t", template), ("k", $"funnel-{template:N}"));

        foreach (var (id, created, activated) in tenants)
        {
            var asset = Guid.NewGuid();
            await ExecAsync(conn, """
                INSERT INTO identity.tenants (id, name, locale, created_at)
                VALUES (@t, @n, 'en', @c)
                """, ("t", id), ("n", $"funnel-{id:N}"), ("c", created));

            await ExecAsync(conn, """
                INSERT INTO assets.assets (id, tenant_id, template_id, name, is_active)
                VALUES (@a, @t, @tpl, 'Fridge', true)
                """, ("a", asset), ("t", id), ("tpl", template));

            if (activated is { } at)
            {
                await ExecAsync(conn, """
                    INSERT INTO alerting.alerts
                        (tenant_id, asset_id, rule_id, type, severity, status, opened_at, title, detail)
                    VALUES (@t, @a, @r, 'threshold', 'warn', 'open', @o, '{}'::jsonb, '{}'::jsonb)
                    """, ("t", id), ("a", asset), ("r", Guid.NewGuid()), ("o", at));
            }
        }
    }

    private async Task<NpgsqlDataReader> RunAsync(NpgsqlConnection conn, Guid? demo)
    {
        if (demo is { } d)
            await ExecAsync(conn, "SELECT set_config('nabd.demo_tenant', @d, true)", ("d", d.ToString()));

        var sql = await File.ReadAllTextAsync(Path.Combine(RepoPaths.Scripts(), "launch-funnel.sql"));
        var cmd = new NpgsqlCommand(sql, conn);
        return await cmd.ExecuteReaderAsync();
    }

    private static async Task<List<WeekRow>> WeeksAsync(NpgsqlDataReader r)
    {
        var rows = new List<WeekRow>();
        while (await r.ReadAsync())
            rows.Add(new WeekRow(r.GetDateTime(0), r.GetInt64(1), r.GetInt64(2)));
        return rows;
    }

    private static async Task<Dictionary<string, ActivationRow>> ActivationAsync(NpgsqlDataReader r)
    {
        var rows = new Dictionary<string, ActivationRow>();
        while (await r.ReadAsync())
            rows.Add(r.GetString(0), new ActivationRow(
                r.GetString(0), r.GetInt64(1), r.GetInt64(2), r.GetDouble(3), r.GetInt64(4), r.GetDouble(5)));
        return rows;
    }

    private static async Task<Dictionary<string, LatencyRow>> LatencyAsync(NpgsqlDataReader r)
    {
        var rows = new Dictionary<string, LatencyRow>();
        while (await r.ReadAsync())
            rows.Add(r.GetString(0), new LatencyRow(
                r.GetString(0), r.GetInt64(1), r.GetDouble(2), r.GetDouble(3), r.GetDouble(4)));
        return rows;
    }

    private static async Task<NoteRow> NoteAsync(NpgsqlDataReader r)
    {
        Assert.True(await r.ReadAsync(), "the notes result set always has one row");
        return new NoteRow(r.GetString(0), r.GetString(1), r.GetString(2));
    }

    [Fact]
    public async Task Activation_is_counted_per_scope_with_the_60_minute_bar()
    {
        await using var conn = await BeginAsync();
        try
        {
            var at = new DateTimeOffset(2026, 1, 5, 10, 0, 0, TimeSpan.Zero);
            var realA = Guid.NewGuid();
            var realB = Guid.NewGuid();
            var demo = Guid.NewGuid();
            await SeedAsync(conn,
                (realA, at, at.AddMinutes(30)),
                (realB, at.AddDays(1), null),
                (demo, at.AddDays(2), at.AddDays(2).AddMinutes(90)));

            await using var r = await RunAsync(conn, demo);
            await WeeksAsync(r);
            await r.NextResultAsync();
            var act = await ActivationAsync(r);

            Assert.Equal(new ActivationRow("real", 2, 1, 50.0, 1, 50.0), act["real"]);
            Assert.Equal(new ActivationRow("demo", 1, 1, 100.0, 0, 0.0), act["demo"]);
            Assert.Equal(new ActivationRow("all", 3, 2, 66.7, 1, 33.3), act["all"]);
        }
        finally { await ExecAsync(conn, "ROLLBACK"); }
    }

    [Fact]
    public async Task Signups_are_bucketed_into_iso_weeks_with_the_right_split()
    {
        await using var conn = await BeginAsync();
        try
        {
            var at = new DateTimeOffset(2026, 1, 5, 10, 0, 0, TimeSpan.Zero);
            var realA = Guid.NewGuid();
            var realB = Guid.NewGuid();
            var demo = Guid.NewGuid();
            // Mon 5 Jan, Tue 13 Jan (week of 12 Jan), Wed 21 Jan (week of 19 Jan).
            await SeedAsync(conn,
                (realA, at, null),
                (realB, at.AddDays(8), null),
                (demo, at.AddDays(16), at.AddDays(16)));

            await using var r = await RunAsync(conn, demo);
            var weeks = await WeeksAsync(r);

            Assert.Equal(3, weeks.Count);
            Assert.Equal(new WeekRow(new DateTime(2026, 1, 5), 1, 0), weeks[0]);
            Assert.Equal(new WeekRow(new DateTime(2026, 1, 12), 1, 0), weeks[1]);
            Assert.Equal(new WeekRow(new DateTime(2026, 1, 19), 0, 1), weeks[2]);
        }
        finally { await ExecAsync(conn, "ROLLBACK"); }
    }

    [Fact]
    public async Task First_alert_latency_has_the_seeded_median_per_scope()
    {
        await using var conn = await BeginAsync();
        try
        {
            var at = new DateTimeOffset(2026, 1, 5, 10, 0, 0, TimeSpan.Zero);
            var realA = Guid.NewGuid();
            var demo = Guid.NewGuid();
            await SeedAsync(conn,
                (realA, at, at.AddMinutes(30)),
                (demo, at.AddDays(1), at.AddDays(1).AddMinutes(90)));

            await using var r = await RunAsync(conn, demo);
            await WeeksAsync(r);
            await r.NextResultAsync();
            await ActivationAsync(r);
            await r.NextResultAsync();
            var latency = await LatencyAsync(r);

            Assert.Equal(30.0, latency["real"].P50);
            Assert.Equal(90.0, latency["demo"].P50);
            Assert.Equal(1L, latency["real"].N);
            Assert.Equal(1L, latency["demo"].N);
        }
        finally { await ExecAsync(conn, "ROLLBACK"); }
    }

    [Fact]
    public async Task An_empty_database_returns_zero_weeks_and_zeroed_activation_rows()
    {
        await using var conn = await BeginAsync();
        try
        {
            await using var r = await RunAsync(conn, null);
            Assert.Empty(await WeeksAsync(r));

            await r.NextResultAsync();
            var act = await ActivationAsync(r);

            Assert.Equal(3, act.Count);
            foreach (var scope in new[] { "real", "demo", "all" })
            {
                Assert.Equal(new ActivationRow(scope, 0, 0, 0.0, 0, 0.0), act[scope]);
            }

            await r.NextResultAsync();
            await LatencyAsync(r);
            await r.NextResultAsync();
            var note = await NoteAsync(r);
            Assert.Equal("unset", note.DemoText);
            Assert.Contains("unset", note.DemoState);
        }
        finally { await ExecAsync(conn, "ROLLBACK"); }
    }

    [Fact]
    public async Task A_stale_demo_uuid_is_named_and_every_tenant_counts_as_real()
    {
        await using var conn = await BeginAsync();
        try
        {
            var at = new DateTimeOffset(2026, 1, 5, 10, 0, 0, TimeSpan.Zero);
            var real = Guid.NewGuid();
            await SeedAsync(conn, (real, at, at.AddMinutes(10)));

            var stale = Guid.NewGuid();
            await using var r = await RunAsync(conn, stale);
            await WeeksAsync(r);
            await r.NextResultAsync();
            var act = await ActivationAsync(r);
            Assert.Equal(1L, act["real"].Signups);
            Assert.Equal(0L, act["demo"].Signups);

            await r.NextResultAsync();
            await LatencyAsync(r);
            await r.NextResultAsync();
            var note = await NoteAsync(r);
            Assert.Equal(stale.ToString(), note.DemoText);
            Assert.Contains("stale", note.DemoState);
        }
        finally { await ExecAsync(conn, "ROLLBACK"); }
    }

    [Fact]
    public async Task The_shipped_sql_names_two_tables_and_no_person_columns()
    {
        var sql = await File.ReadAllTextAsync(Path.Combine(RepoPaths.Scripts(), "launch-funnel.sql"));
        var stripped = Regex.Replace(sql, @"--[^\n]*", string.Empty);

        var tables = Regex.Matches(stripped, @"\b(identity|alerting|assets|rules|telemetry|notifications|feedback)\.[a-z_]+")
            .Select(m => m.Value)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(v => v, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(["alerting.alerts", "identity.tenants"], tables);
        Assert.DoesNotMatch(new Regex(@"\b(email|name)\b", RegexOptions.IgnoreCase), stripped);
    }
}
