using Npgsql;
using Testcontainers.PostgreSql;
using Xunit;
using Nabd.Identity;
using Nabd.Admin;
using Nabd.Assets;
using Nabd.Rules;
using Nabd.Alerting;
using Nabd.Notifications;
using Nabd.TelemetryStore;

namespace Nabd.IsolationSuite;

/// <summary>
/// Shared "real database" for the isolation suite: fresh Timescale container per test class,
/// REAL migration files applied (never a paraphrase — the suite must see the true schema).
/// TODO(spec 07 honesty): the suite applies files directly today; one day CI should call the
/// real runner (_apply.sh) instead. Recorded in NOTES.
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder(
            image: "timescale/timescaledb:2.17.2-pg16")      // same image docker-compose.dev.yml pins
        .Build();

    /// Owner lane — owner SKIPs RLS, so only tests and humans use it (house law).
    public NpgsqlDataSource Owner { get; private set; } = null!;

    /// App lane — the exact door the API uses (env-configured, least-privilege nabd_app).
    public IdentityDb Db { get; private set; } = null!;

    /// <summary>
    /// Admin lane — THE audited BYPASSRLS login (0011), built the same fail-shut
    /// way as the app lane. Tests speak through it to prove the audited exception
    /// really differs from the app lane (spec 06's contrast).
    /// </summary>
    public AdminDb Admin { get; private set; } = null!;

    /// <summary>Assets lane — the room's own DB door (P2 spec 02), same app identity.</summary>
    public AssetsDb Assets { get; private set; } = null!;

    /// <summary>Rules lane — the room's own DB door (P4 spec 03), same app identity.</summary>
    public RulesDb Rules { get; private set; } = null!;

    /// <summary>Alerting lane — the room's own DB door (P4 spec 05), same app identity.</summary>
    public AlertingDb Alerts { get; private set; } = null!;

    /// <summary>TelemetryStore lane — the presence tracker's door (P4 spec 07 needs it:
    /// the watchdog reads in-memory last-seen and the device_status baseline).</summary>
    public TelemetryStoreDb Telemetry { get; private set; } = null!;

    /// <summary>Notifications lane — the room's own door (P4 spec 08): the send log's
    /// tenant-scope lane and the platform-read lane for config/templates.</summary>
    public NotificationsDb Notifications { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        // 1) boot the container (throws loudly if Docker is off — that's our reminder too)
        await _container.StartAsync();

        // 2) create the "nabd" database — a fresh container only HAS its default db,
        //    and IdentityDb expects NABD_DB_NAME=nabd (same as dev .env)
        await using (var bootstrap = new NpgsqlConnection(_container.GetConnectionString()))
        {
            await bootstrap.OpenAsync();
            await using var create = new NpgsqlCommand("CREATE DATABASE nabd;", bootstrap);
            await create.ExecuteNonQueryAsync();
        }

        // 3) owner door, pointed at the fresh nabd database
        var ownerCs = new NpgsqlConnectionStringBuilder(_container.GetConnectionString())
        {
            Database = "nabd",
        };
        Owner = new NpgsqlDataSourceBuilder(ownerCs.ConnectionString).Build();

        // 4) apply the real migration files, mirroring _apply.sh exactly:
        //    bootstrap the ledger → per file: skip-if-applied → apply file + ledger
        //    insert as ONE implicit transaction (the runner's psql -1 equivalent),
        //    so a broken file leaves nothing half-applied — not even a fake ledger row.
        var migrations = FindMigrationsDirectory();
        await using var ownerConn = await Owner.OpenConnectionAsync();

        await using (var ledger = new NpgsqlCommand("""
            CREATE SCHEMA IF NOT EXISTS platform;
            CREATE TABLE IF NOT EXISTS platform.migrations_applied (
                name       text PRIMARY KEY,
                applied_at timestamptz NOT NULL DEFAULT now());
            """, ownerConn))
        {
            await ledger.ExecuteNonQueryAsync();
        }

        // mirror of _apply.sh's '[0-9]*.sql' — done in C# because the glob class [0-9]
        // proved unreliable through EnumerateFiles on this platform (matched NOTHING).
        var enumerated = Directory.EnumerateFiles(migrations, "*.sql")
            .Where(f => char.IsDigit(Path.GetFileName(f)[0]))
            .OrderBy(f => f, StringComparer.Ordinal).ToList();
        var applied = new List<string>();

        foreach (var file in enumerated)
        {
            var fileName = Path.GetFileName(file); // the ledger knows files by NAME only

            await using (var check = new NpgsqlCommand(
                "SELECT count(*) FROM platform.migrations_applied WHERE name = @name", ownerConn))
            {
                check.Parameters.AddWithValue("name", fileName);
                if ((long)(await check.ExecuteScalarAsync())! == 1L)
                    continue; // skip — exactly as the runner does
            }

            var batch = "BEGIN;\n" + await File.ReadAllTextAsync(file)
                + $"\nINSERT INTO platform.migrations_applied(name) VALUES ('{fileName}');"
                + "\nCOMMIT;";
            await using var cmd = new NpgsqlCommand(batch, ownerConn);
            await cmd.ExecuteNonQueryAsync();
            applied.Add(fileName);
        }

        // self-diagnosis: the ledger now applied 0005, so nabd_app MUST exist as a role
        await using (var probe = new NpgsqlCommand(
            "SELECT string_agg(rolname, ', ') FROM pg_roles WHERE rolname IN ('nabd_app','nabd_admin','nabd')", ownerConn))
        {
            var roles = await probe.ExecuteScalarAsync() as string;
            if (roles is null || !roles.Contains("nabd_app") || !roles.Contains("nabd_admin"))
                throw new InvalidOperationException(
                    $"DB diagnosis: dir={migrations} enumerated=[{string.Join(", ", enumerated.Select(Path.GetFileName))}] "
                    + $"applied=[{string.Join(", ", applied)}] roles=[{roles}]");
        }

        // 5) the app role's password — migrations NEVER carry secrets (0005's law, NFR-08);
        //    here the password is a throwaway that exists only inside this container.
        await using (var pw = new NpgsqlCommand(
            "ALTER ROLE nabd_app PASSWORD 'suite-local-password';", ownerConn))
        {
            await pw.ExecuteNonQueryAsync();
        }

        // 5b) the admin role's password — SAME secret-free law (0011): the ledger
        //     carries the role, the container-local throwaway lives here only.
        await using (var pw = new NpgsqlCommand(
            "ALTER ROLE nabd_admin PASSWORD 'suite-local-admin-password';", ownerConn))
        {
            await pw.ExecuteNonQueryAsync();
        }

        // 6) the env vars IdentityDb reads — set BEFORE building it (it fails fast otherwise)
        Environment.SetEnvironmentVariable("NABD_DB_HOST", _container.Hostname);
        Environment.SetEnvironmentVariable("NABD_DB_PORT", _container.GetMappedPublicPort(5432).ToString());
        Environment.SetEnvironmentVariable("NABD_DB_NAME", "nabd");
        Environment.SetEnvironmentVariable("NABD_APP_DB_USER", "nabd_app");
        Environment.SetEnvironmentVariable("NABD_APP_DB_PASSWORD", "suite-local-password");
        // the admin lane's env — AdminDb fails fast without them (0011)
        Environment.SetEnvironmentVariable("NABD_ADMIN_DB_USER", "nabd_admin");
        Environment.SetEnvironmentVariable("NABD_ADMIN_DB_PASSWORD", "suite-local-admin-password");
        Environment.SetEnvironmentVariable("NABD_TOKEN_PEPPER", "suite-local-pepper");
        // the device tokens' own pepper (P2 spec 03, NFR-07) — DeviceTokenHasher fails
        // shut at construction without it, same 12-factor law as the identity pepper
        Environment.SetEnvironmentVariable("NABD_DEVICE_TOKEN_PEPPER", "suite-local-device-pepper");
        // the internal doors' shared secret (P2 spec 05) — InternalSecrets is
        // fail-shut at construction; the in-process HTTP host needs it too
        Environment.SetEnvironmentVariable("NABD_INTERNAL_SHARED_SECRET", "suite-local-internal-secret");
        // the MQTT consumer identity (P3 spec 02) — ConsumerAccess is fail-shut at
        // construction and the doors now REQUIRE it (the controller's dispatch asks
        // the consumer question first); every suite app needs the identity, so it
        // lives with the other suite secrets, not per-test-class
        Environment.SetEnvironmentVariable("NABD_MQTT_CONSUMER_USER", "nabd-consumer");
        Environment.SetEnvironmentVariable("NABD_MQTT_CONSUMER_SECRET", "suite-local-consumer-secret");
        Environment.SetEnvironmentVariable("NABD_JWT_SECRET", "000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f");
        // 7) the app lane — same constructor the API uses, now pointed at the container
        Db = new IdentityDb();
        Admin = new AdminDb();
        // the Assets room's DB door — same env vars, same fail-shut shape (P2 spec 02)
        Assets = new AssetsDb();
        // the Rules room's DB door — same env vars, same fail-shut shape (P4 spec 03)
        Rules = new RulesDb();
        // the Alerting room's DB door — same env vars, same fail-shut shape (P4 spec 05)
        Alerts = new AlertingDb();
        // the TelemetryStore room's DB door — the presence tracker/baseline (P4 spec 07)
        Telemetry = new TelemetryStoreDb();
        // the Notifications room's DB door — send log + platform config (P4 spec 08)
        Environment.SetEnvironmentVariable(
            "NABD_SECRET_KEY", Convert.ToBase64String(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray()));
        Notifications = new NotificationsDb();
    }

    public async Task DisposeAsync()
    {
        Telemetry.Dispose();
        await Owner.DisposeAsync();
        await _container.DisposeAsync();
    }

    /// <summary>
    /// Spec 09b S1: one staff row (tenant_id NULL), created on the OWNER lane — RLS is the thing
    /// the facts test, not a thing to bypass in setup. Every S1–S6 staff fact reuses this shape
    /// rather than inventing its own; building a staff row five ways is how rigs drift.
    /// <paramref name="password"/> null = the invited-but-unactivated shape (S5): the row exists,
    /// the hash does not, so login must refuse until the platform reset sets one (T2.5).
    /// </summary>
    public async Task<Guid> CreatePlatformAdminAsync(string email, string? password)
    {
        var id = Guid.NewGuid();
        await using var conn = await Owner.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO identity.users (id, tenant_id, email, display_name, locale, password_hash)
            VALUES (@id, NULL, @email, 'Platform Staff', 'en', @hash)
            """, conn);
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("email", email);
        cmd.Parameters.AddWithValue("hash", password is null ? (object)DBNull.Value : PasswordHasher.Hash(password));
        await cmd.ExecuteNonQueryAsync();
        return id;
    }

    /// The real repo root (walk parents until db/migrations exists — never a copied schema).
    private static string FindMigrationsDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "db", "migrations")))
            dir = dir.Parent!;
        if (dir is null)
            throw new InvalidOperationException("db/migrations not found above the test output directory.");
        return Path.Combine(dir.FullName, "db", "migrations");
    }
}