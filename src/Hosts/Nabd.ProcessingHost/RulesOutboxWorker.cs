using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Nabd.SharedKernel;
using Nabd.TelemetryStore.Contracts;

namespace Nabd.ProcessingHost;

/// <summary>
/// P4 spec 13 S3 — the drainer: ProcessingHost's ear for the HTTP path, the
/// counterpart of the broker ear (ProcessingWorker). Every
/// `RulesOutbox:PollIntervalMs` (default 250) it reads up to
/// `RulesOutbox:BatchSize` (default 100) tickets in id order and publishes each
/// as the SAME `CommittedBatch` the MQTT pump publishes — so the engine cannot
/// tell the two transports apart.
///
/// DELETE ONLY AFTER THE PUBLISHES. A bus that throws leaves every row where it
/// was and the next tick retries: at-least-once, never at-most-once (a ticket
/// deleted without publishing is a reading that never gets evaluated). Redelivery
/// is safe — the engine's `last_evaluated_at` + 60 s window drop what it saw.
///
/// Prune is the one LOSS path (a backlog older than `RulesOutbox:MaxAgeHours`,
/// default 24, is deleted), so it is LOUD: the warning names the count.
/// </summary>
public sealed class RulesOutboxWorker(
    IRulesOutbox outbox,
    IEventBus bus,
    IConfiguration configuration,
    ILogger<RulesOutboxWorker> logger) : BackgroundService
{
    private static readonly TimeSpan PruneInterval = TimeSpan.FromMinutes(1);

    private DateTimeOffset _nextPruneAt = DateTimeOffset.MinValue;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var pollMs = Math.Max(10, configuration.GetValue("RulesOutbox:PollIntervalMs", 250));
        logger.LogInformation(
            "rules outbox drain: every {PollMs}ms, batch {BatchSize}, prune {MaxAgeHours}h",
            pollMs,
            configuration.GetValue("RulesOutbox:BatchSize", 100),
            configuration.GetValue("RulesOutbox:MaxAgeHours", 24));

        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(pollMs));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await DrainOnceAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception e)
                {
                    // A drain failure is NOT a reason to stop ingesting — the rows
                    // are still committed; the next tick retries them.
                    logger.LogWarning(e, "rules outbox drain failed — tickets stay for the next tick");
                }

                if (DateTimeOffset.UtcNow >= _nextPruneAt)
                {
                    try
                    {
                        await PruneAsync(stoppingToken);
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                    {
                        break;
                    }
                    catch (Exception e)
                    {
                        logger.LogWarning(e, "rules outbox prune failed — retried next minute");
                        _nextPruneAt = DateTimeOffset.UtcNow.Add(PruneInterval);
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // shutdown — the timer's normal death, not an error
        }
    }

    /// <summary>
    /// One drain tick — also the test seam (the timer calls exactly this). Returns
    /// how many tickets were published and deleted. Throws if the bus throws,
    /// BEFORE deleting anything: the caller (the timer) logs and retries.
    /// </summary>
    public async Task<int> DrainOnceAsync(CancellationToken ct = default)
    {
        var rows = await outbox.ReadAsync(
            configuration.GetValue("RulesOutbox:BatchSize", 100), ct);
        if (rows.Count == 0) return 0;

        var published = new List<long>(rows.Count);
        foreach (var row in rows)
        {
            // 0033's CHECK forbids an empty array; a row this process did not write
            // must still never wedge the loop — drop it without publishing.
            if (row.Readings.Count > 0)
                await bus.PublishAsync(
                    new CommittedBatch(row.TenantId, row.DeviceId, row.Readings), ct);
            published.Add(row.Id);
        }

        await outbox.DeleteAsync(published, ct);
        return published.Count;
    }

    /// <summary>Delete tickets past `RulesOutbox:MaxAgeHours` and SAY how many.</summary>
    public async Task<int> PruneAsync(CancellationToken ct = default)
    {
        var hours = configuration.GetValue("RulesOutbox:MaxAgeHours", 24);
        var pruned = await outbox.PruneAsync(TimeSpan.FromHours(hours), ct);
        _nextPruneAt = DateTimeOffset.UtcNow.Add(PruneInterval);

        if (pruned > 0)
            logger.LogWarning(
                "rules outbox pruned {Count} ticket(s) older than {MaxAgeHours}h — those readings were never evaluated",
                pruned, hours);

        return pruned;
    }
}
