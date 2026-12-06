namespace Nabd.ApiHost.Health;

using System.Reflection;
using Nabd.TelemetryStore;

/// <summary>
/// P6 spec 13 S1 — the ApiHost's readiness verdict (plan/08 §6: readiness means the
/// process can do its job; plan/08 §5: <c>/health</c> carries the version + commit sha).
///
/// The API's only infrastructure dependency is Postgres, so the probe checks exactly
/// that and nothing else — an invented queue or broker check would be the old lie in a
/// new sentence. The probe is BOUNDED: a hung database answers "down" inside the
/// deadline instead of holding a deploy's probe open. A cancelled request (the client
/// went away) still propagates, because that is not a verdict about the database.
/// </summary>
public static class Readiness
{
    /// <summary>How long a probe may wait before the dependency counts as down.</summary>
    public static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(2);

    /// <summary>
    /// The informational version the SDK bakes from git — <c>"1.0.0+&lt;commit sha&gt;"</c>.
    /// Never a literal: a hardcoded version cannot tell anyone which commit is running.
    /// </summary>
    public static string Version { get; } = ResolveVersion();

    /// <summary>One bounded round trip: open a connection, ask <c>SELECT 1</c>, close it.</summary>
    public static async Task<bool> DatabaseAnswersAsync(TelemetryStoreDb db, CancellationToken cancellationToken)
    {
        using var bound = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        bound.CancelAfter(ProbeTimeout);
        try
        {
            await using var connection = await db.OpenConnectionAsync(bound.Token);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT 1";
            await command.ExecuteScalarAsync(bound.Token);
            return true;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // the dependency failed or the deadline fired — a verdict, not a crash.
            return false;
        }
    }

    /// <summary>The JSON body, identical in shape whether the answer is 200 or 503.</summary>
    public static ReadinessReport Report(bool databaseUp, IReadOnlyDictionary<string, long> rejected) =>
        new(
            Status: databaseUp ? "ok" : "degraded",
            Db: databaseUp ? "ok" : "down",
            Version: Version,
            Rejected: rejected);

    private static string ResolveVersion()
    {
        var assembly = typeof(Readiness).Assembly;
        var informational = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational)) return informational;
        return assembly.GetName().Version?.ToString() ?? "unknown";
    }
}

/// <summary>The readiness body: a verdict, its reason, the running version, and the
/// per-reason rejection counters that P3 spec 06 put on this door.</summary>
public sealed record ReadinessReport(
    string Status,
    string Db,
    string Version,
    IReadOnlyDictionary<string, long> Rejected);
