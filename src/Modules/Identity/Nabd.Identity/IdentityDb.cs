using System.Data;
using Npgsql;

namespace Nabd.Identity;

/// <summary>
/// The Identity room's only door to Postgres — and it opens as the APP, never the owner.
/// Law chain: NFR-08 (12-factor, secrets from env) · plan/04 §10 (RLS bites apps, not owners)
/// · P0 spike (owner roles SKIP row security silently — decorative walls) · NOTES fail-shut decision.
/// The scope discipline rides HERE: every scoped operation opens its transaction and sets
/// app.current_tenant (or, for the session lane and self doors, app.current_user) right after
/// BEGIN (pool-reuse discipline from the P0 lessons).
/// </summary>
public sealed class IdentityDb
{
    private readonly NpgsqlDataSource _dataSource;

    public IdentityDb()
    {
        var host = Environment.GetEnvironmentVariable("NABD_DB_HOST") ?? "localhost";
        var port = Environment.GetEnvironmentVariable("NABD_DB_PORT") ?? "5432";
        var db   = Environment.GetEnvironmentVariable("NABD_DB_NAME") ?? "nabd";

        var user = Environment.GetEnvironmentVariable("NABD_APP_DB_USER")
                   ?? throw new InvalidOperationException("NABD_APP_DB_USER must be set (least-privilege app identity, 0005).");
        var pass = Environment.GetEnvironmentVariable("NABD_APP_DB_PASSWORD")
                   ?? throw new InvalidOperationException("NABD_APP_DB_PASSWORD must be set (NFR-08: 12-factor).");

        // P6 spec 02: the pool is capped — 8 rooms × NABD_DB_MAX_POOL must fit the
        // max_connections=100 that docker-compose.dev.yml declares on postgres.
        var maxPool = Environment.GetEnvironmentVariable("NABD_DB_MAX_POOL") ?? "10";
        var builder = new NpgsqlDataSourceBuilder($"Host={host};Port={port};Database={db};Username={user};Password={pass};Maximum Pool Size={maxPool}");
        _dataSource = builder.Build();
    }

    /// <summary>
    /// Opens a tenant-scoped transaction: BEGIN → SET LOCAL app.current_tenant — the ONLY
    /// shape any tenant-scoped query may use (springing leakage via pool-reused connections).
    /// </summary>
    public async Task<(NpgsqlConnection Conn, NpgsqlTransaction Tx)> OpenTenantScopeAsync(
        Guid tenantId, CancellationToken ct = default)
    {
        var conn = await _dataSource.OpenConnectionAsync(ct);
        var tx = await conn.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        await SetSettingAsync(conn, "app.current_tenant", tenantId.ToString(), ct);
        return (conn, tx);
    }

    /// <summary>
    /// Registration shape: the tenant row does not exist yet, but the wall still guards
    /// everything inside the transaction — so we SET the would-be tenant id FIRST,
    /// then insert (the tenants policy checks id = current_setting on the NEW row).
    /// </summary>
    public async Task<(NpgsqlConnection Conn, NpgsqlTransaction Tx)> OpenRegistrationScopeAsync(
        Guid newTenantId, CancellationToken ct = default)
    {
        var conn = await _dataSource.OpenConnectionAsync(ct);
        var tx = await conn.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        await SetSettingAsync(conn, "app.current_tenant", newTenantId.ToString(), ct);
        return (conn, tx);
    }

    /// <summary>
    /// Opens a USER-scoped transaction: BEGIN → SET LOCAL app.current_user.
    /// The session lane (refresh/logout/reset) and every self-service door run here:
    /// a staff account has no tenant to scope by, and a customer's own row must be
    /// reachable without naming a tenant. Narrower than a tenant scope by design.
    /// </summary>
    public async Task<(NpgsqlConnection Conn, NpgsqlTransaction Tx)> OpenUserScopeAsync(
        Guid userId, CancellationToken ct = default)
    {
        var conn = await _dataSource.OpenConnectionAsync(ct);
        var tx = await conn.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        await SetSettingAsync(conn, "app.current_user", userId.ToString(), ct);
        return (conn, tx);
    }

    /// <summary>
    /// The LOGIN scope: one transaction that must see the tenant's own gate, the user's own
    /// role row and the user's own tokens. app.current_user always; app.current_tenant only
    /// when one exists. A user-only scope here reads is_active as 0 rows and disables every
    /// tenant login (the identity.tenants policy is tenant-walled).
    /// </summary>
    public async Task<(NpgsqlConnection Conn, NpgsqlTransaction Tx)> OpenSessionScopeAsync(
        Guid userId, Guid? tenantId, CancellationToken ct = default)
    {
        var conn = await _dataSource.OpenConnectionAsync(ct);
        var tx = await conn.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        await SetSettingAsync(conn, "app.current_user", userId.ToString(), ct);
        if (tenantId is { } tid)
            await SetSettingAsync(conn, "app.current_tenant", tid.ToString(), ct);
        return (conn, tx);
    }

    /// <summary>
    /// The one GUC writer: set_config(name, value, is_local: true) inside the open
    /// transaction, so the setting dies with it and never leaks across a pooled reuse.
    /// </summary>
    private static async Task SetSettingAsync(
        NpgsqlConnection conn, string name, string value, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            "SELECT set_config(@name, @value, true)", conn);
        cmd.Parameters.AddWithValue("name", name);
        cmd.Parameters.AddWithValue("value", value);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<NpgsqlConnection> OpenPreAuthConnectionAsync(CancellationToken ct = default)
    {
        return await _dataSource.OpenConnectionAsync(ct);
    }

    /// <summary>
    /// The PLATFORM read lane (spec 09b S4): no GUC, because there is nothing to scope by —
    /// a staff caller has no tenant, and the SECURITY DEFINER function re-derives its authority
    /// from p_actor. Ordinary app identity, ordinary RLS: only the fixed function escapes the wall.
    /// </summary>
    public async Task<NpgsqlConnection> OpenPlatformConnectionAsync(CancellationToken ct = default)
    {
        return await _dataSource.OpenConnectionAsync(ct);
    }
}
