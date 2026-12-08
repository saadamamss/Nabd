namespace Nabd.IsolationSuite;

using Npgsql;
using Xunit;

// P7 spec 04 S4 — the export proof behind "full export on request" (NFR-13, plan/04 §Exit, plan/07 §12).
//
// The file under test is the shipped `scripts/export-tenant.sql`, read from the repo and run byte for byte
// on the owner lane, exactly as `scripts/export-tenant.sh` runs it on the rig. The tenant and the output
// directory arrive as session settings for the same reason S3 chose them (D12/D13): a psql variable is not
// SQL, so a test that used one would have to rewrite the shipped text and would prove a copy.
//
// The files are written by the database process (server-side COPY), so the test reads them back with
// pg_read_file — the bytes the customer would receive, not a re-run of the query.
//
// S4a pins the wall and the module list. S4b adds cross-tenant absence, the unknown tenant, and the
// month-split of the readings.
public sealed class TenantExportTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    /// <summary>The test container's /tmp always exists; the wrapper creates its own directory instead.</summary>
    private const string Dir = "/tmp";

    private static string Uid() => TenantSeed.NewUid();

    private async Task<string> ScriptAsync() =>
        await File.ReadAllTextAsync(Path.Combine(RepoPaths.Scripts(), "export-tenant.sql"));

    private sealed record ExportRun(IReadOnlyList<string> Notices);

    private async Task<ExportRun> RunAsync(Guid tenant, string dir = Dir)
    {
        var sql = await ScriptAsync();
        var notices = new List<string>();

        await using var conn = await pg.Owner.OpenConnectionAsync();
        conn.Notice += (_, e) => notices.Add(e.Notice.MessageText);

        await SettingAsync(conn, "nabd.tenant", tenant.ToString());
        await SettingAsync(conn, "nabd.export_dir", dir);

        await using var cmd = new NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync();

        return new ExportRun(notices);
    }

    private static async Task SettingAsync(NpgsqlConnection conn, string key, string value)
    {
        // SET takes no parameters; set_config does (MEMORY 120).
        await using var cmd = new NpgsqlCommand("SELECT set_config(@k, @v, false)", conn);
        cmd.Parameters.AddWithValue("k", key);
        cmd.Parameters.AddWithValue("v", value);
        await cmd.ExecuteNonQueryAsync();
    }

    private async Task ExecAsync(string sql)
    {
        await using var conn = await pg.Owner.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync();
    }

    /// <summary>Reads a file the database wrote. Null when it does not exist.</summary>
    private async Task<string?> FileAsync(string path)
    {
        await using var conn = await pg.Owner.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand("SELECT pg_read_file(@p)", conn);
        cmd.Parameters.AddWithValue("p", path);
        try
        {
            return (string?)await cmd.ExecuteScalarAsync();
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UndefinedFile)
        {
            return null;
        }
    }

    private sealed record ManifestRow(string Module, string File, string Rows, string Note);

    /// <summary>The manifest is the run's own statement of what it wrote — and of what it deliberately did not.</summary>
    private async Task<IReadOnlyList<ManifestRow>> ManifestAsync(Guid tenant)
    {
        var stamp = DateTime.UtcNow.ToString("yyyy-MM-dd");
        var path = $"{Dir}/nabd-{tenant}-{stamp}-manifest.csv";
        var text = await FileAsync(path);
        Assert.False(text is null, $"the manifest is missing: {path}");

        var lines = text!.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.TrimEnd('\r'))
            .ToArray();
        Assert.Equal("module,file,rows,note", lines[0]);

        return lines.Skip(1).Select(line =>
        {
            var parts = line.Split(',', 4);
            return new ManifestRow(parts[0], parts[1], parts[2], parts.Length > 3 ? parts[3] : "");
        }).ToArray();
    }

    /// <summary>Rows in a CSV file the database wrote, header excluded. The manifest names files
    /// by basename, so an export stays self-describing wherever it is copied.</summary>
    private async Task<long> RowsAsync(string name)
    {
        var text = await FileAsync($"{Dir}/{name}");
        Assert.False(text is null, $"file is missing: {name}");
        var lines = text!.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        return lines.Length - 1; // the header
    }

    private async Task<string> HeaderAsync(string name)
    {
        var text = await FileAsync($"{Dir}/{name}");
        Assert.False(text is null, $"file is missing: {name}");
        return text!.Split('\n')[0].TrimEnd('\r');
    }

    [Fact]
    public async Task an_unexported_tenant_table_aborts_the_run_and_is_named()
    {
        var probe = $"export_probe_{Uid()}";

        try
        {
            await ExecAsync($"CREATE TABLE public.{probe} (tenant_id uuid NOT NULL)");

            var failure = await Assert.ThrowsAsync<PostgresException>(() => RunAsync(Guid.NewGuid()));

            Assert.Contains(probe, failure.MessageText);
            Assert.Contains("neither exported nor excluded", failure.MessageText);
        }
        finally
        {
            await ExecAsync($"DROP TABLE IF EXISTS public.{probe}");
        }
    }

    [Fact]
    public async Task a_seeded_tenant_exports_the_eight_modules_with_exact_counts()
    {
        var seeded = await TenantSeed.RunAsync(pg);

        await RunAsync(seeded.Tenant);

        var manifest = await ManifestAsync(seeded.Tenant);

        // the tenant is found, and the manifest says so
        var tenantRow = Assert.Single(manifest, m => m.Module == "tenant-found");
        Assert.Equal("1", tenantRow.Rows);

        // eight modules, one of them the readings (whose name carries its month)
        var modules = manifest.Where(m => m.Module != "tenant-found" && !m.Module.StartsWith("excluded:"))
            .ToArray();
        Assert.Equal(8, modules.Length);
        Assert.Contains(modules, m => m.Module.StartsWith("05-readings-"));

        // exact counts, each one the seeded row, and each file really holds that many rows
        var expected = new Dictionary<string, long>
        {
            ["01-tenant-users"] = 2,   // the tenant row + its one user
            ["02-assets"] = 1,
            ["03-devices"] = 1,
            ["04-rules"] = 1,
            ["06-alerts"] = 1,
            ["07-feedback"] = 1,
            ["08-channels"] = 1,
        };

        foreach (var (module, rows) in expected)
        {
            var row = Assert.Single(manifest, m => m.Module == module);
            Assert.Equal(rows.ToString(), row.Rows);
            Assert.Equal(rows, await RowsAsync(row.File));
        }

        var readings = Assert.Single(modules, m => m.Module.StartsWith("05-readings-"));
        Assert.Equal("1", readings.Rows);
        Assert.Equal(1L, await RowsAsync(readings.File));

        // the files describe themselves
        Assert.StartsWith("record_type,id,name,slug,email,display_name,locale,roles,created_at",
            await HeaderAsync(Assert.Single(manifest, m => m.Module == "01-tenant-users").File));
        Assert.StartsWith("time,device_id,channel_key,value,seq,received_at",
            await HeaderAsync(readings.File));

        // the three exclusions are decisions written down, not silent omissions
        var excluded = manifest.Where(m => m.Module.StartsWith("excluded:")).ToArray();
        Assert.Equal(
            ["excluded:assets.device_credentials_log", "excluded:telemetry.raw_rejects",
             "excluded:telemetry.rules_outbox"],
            excluded.Select(m => m.Module).Order().ToArray());
        Assert.All(excluded, m => Assert.False(string.IsNullOrWhiteSpace(m.Note),
            $"{m.Module} must carry its reason"));

        // no secret leaves the building: the hashes are ours, not the tenant's
        foreach (var row in modules)
        {
            var text = await FileAsync($"{Dir}/{row.File}");
            Assert.DoesNotContain("password_hash", text);
            Assert.DoesNotContain("token_hash", text);
            Assert.DoesNotContain("link_code_hash", text);
        }
    }

    [Fact]
    public async Task another_tenants_rows_appear_in_no_file()
    {
        var mine = await TenantSeed.RunAsync(pg);
        var other = await TenantSeed.RunAsync(pg);

        await RunAsync(mine.Tenant);

        var manifest = await ManifestAsync(mine.Tenant);
        var modules = manifest.Where(m => m.Module != "tenant-found" && !m.Module.StartsWith("excluded:"))
            .ToArray();

        foreach (var row in modules)
        {
            var text = await FileAsync($"{Dir}/{row.File}");
            Assert.DoesNotContain(other.Uid, text);
            Assert.DoesNotContain(other.Tenant.ToString(), text);
        }

        // and the tenant's own rows really are there, module by module — an absence proves nothing alone
        foreach (var module in new[] { "01-tenant-users", "02-assets", "03-devices", "07-feedback" })
        {
            var row = Assert.Single(manifest, m => m.Module == module);
            Assert.Contains(mine.Uid, await FileAsync($"{Dir}/{row.File}"));
        }
    }

    [Fact]
    public async Task an_unknown_tenant_writes_headers_and_says_so()
    {
        var ghost = Guid.NewGuid();

        var run = await RunAsync(ghost);

        // unlike erasure, this is not a refusal — but it must never be silent
        Assert.Contains(run.Notices, n => n.Contains("no tenant") && n.Contains(ghost.ToString()));

        var manifest = await ManifestAsync(ghost);
        Assert.Equal("0", Assert.Single(manifest, m => m.Module == "tenant-found").Rows);

        var modules = manifest.Where(m => m.Module != "tenant-found" && !m.Module.StartsWith("excluded:"))
            .ToArray();
        Assert.Equal(8, modules.Length); // the readings file has no month to name: headers only
        Assert.All(modules, m => Assert.Equal("0", m.Rows));

        foreach (var module in modules)
        {
            var text = await FileAsync($"{Dir}/{module.File}");
            Assert.False(text is null, $"{module.Module} was not written at all");
            Assert.Single(text!.Split('\n', StringSplitOptions.RemoveEmptyEntries)); // the header, nothing else
        }
    }

    [Fact]
    public async Task readings_are_written_one_file_per_month()
    {
        var lastMonth = DateTimeOffset.UtcNow.AddMonths(-1);
        var seeded = await TenantSeed.RunAsync(pg, secondReadingAt: lastMonth);

        await RunAsync(seeded.Tenant);

        var manifest = await ManifestAsync(seeded.Tenant);
        var readings = manifest.Where(m => m.Module.StartsWith("05-readings-")).ToArray();

        Assert.Equal(2, readings.Length);
        Assert.Equal(2, readings.Select(r => r.Module).Distinct().Count());
        Assert.All(readings, r => Assert.Equal("1", r.Rows));

        var total = 0L;
        foreach (var reading in readings) total += await RowsAsync(reading.File);
        Assert.Equal(2L, total); // both readings are in the export, split across the two months
    }
}
