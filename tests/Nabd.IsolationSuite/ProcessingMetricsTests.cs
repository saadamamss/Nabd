namespace Nabd.IsolationSuite;

using System.Globalization;
using Microsoft.Extensions.Logging.Abstractions;
using Nabd.Alerting;
using Nabd.Ingestion;
using Nabd.Notifications;
using Nabd.ProcessingHost.Observability;
using Nabd.Rules;
using Nabd.SharedKernel;
using Xunit;

// P6 spec 09 S3a — the ProcessingHost's metric snapshot.
//
// The pipeline counters already existed and were already written by the real path
// (plan/06 §11 / NFR-10); this slice moves them into DI and projects them through
// the S1 renderer. The facts are container-free and DB-free by construction: the
// counter owners are the real classes, but the snapshot only READS their public
// counters, so the unused dependencies stay null.
//
// Deliberately NOT here: the loopback listener (S3b owns the socket fact) and the
// renderer bytes (S1 owns them).

public sealed class ProcessingMetricsTests
{
    [Fact]
    public void the_snapshot_emits_the_catalog_with_the_counters_values()
    {
        var (metrics, scope) = Fresh((reconcile, rejections, flushes) =>
        {
            reconcile.Delivered(8);
            flushes.FlushCompleted(5);
            flushes.LadderDescent();
            flushes.PoisonReceipt();
            flushes.TransientAbort();
            rejections.Increment("E422_RANGE", 2);   // one event; the 2 is the deficit's reading count
            reconcile.HandedBack(1);
            reconcile.Alarm(4);
        });

        using (scope)
        {
            var body = metrics.Render();

            // rules / alerting / watchdog — real counters, zero in a fresh process.
            Assert.Contains("rules_evaluated_total 0", body);
            Assert.Contains("rules_crossing_detected_total 0", body);
            Assert.Contains("rules_state_writes_total 0", body);
            Assert.Contains("alerting_opened_total 0", body);
            Assert.Contains("alerting_deduplicated_total 0", body);
            Assert.Contains("alerting_suppressed_total 0", body);
            Assert.Contains("alerting_resolved_total 0", body);
            Assert.Contains("alerting_muted_total 0", body);
            Assert.Contains("watchdog_device_offline_total 0", body);
            Assert.Contains("watchdog_device_online_restored_total 0", body);
            Assert.Contains("notifications_dispatched_total{channel=\"email\"} 0", body);
            Assert.Contains("notifications_dispatched_total{channel=\"telegram\"} 0", body);

            // ingestion — the values driven above.
            Assert.Contains("ingestion_delivered_total 8", body);
            Assert.Contains("ingestion_flushes_total 1", body);
            Assert.Contains("ingestion_rows_stored_total 5", body);
            Assert.Contains("ingestion_ladder_descended_total 1", body);
            Assert.Contains("ingestion_poison_receipts_total 1", body);
            Assert.Contains("ingestion_transient_aborts_total 1", body);
            Assert.Contains("ingestion_consecutive_aborts 1", body);
            Assert.Contains("ingestion_rejected_total{code=\"E422_RANGE\"} 1", body);
            Assert.Contains("ingestion_reconcile_deficit 0", body);
            Assert.Contains("ingestion_reconcile_alarms_total 1", body);
            Assert.Contains("ingestion_reconcile_last_alarm_delta 4", body);

            // the process gauges are always there (the S2 shape, same names).
            Assert.Contains("process_uptime_seconds ", body);
            Assert.Contains("process_start_time_seconds ", body);

            // P6 spec 13 S3: the gap is CLOSED — the gauge is present at 0 on a quiet buffer
            // (a gauge may be zero; only a missing source would be a lie). The ApiHost's
            // series still stay off this host.
            Assert.Contains("processing_batch_lag_seconds 0", body);
            Assert.DoesNotContain("http_requests_total", body);
        }
    }

    [Fact]
    public void a_fresh_process_shows_zeros_and_no_invented_series()
    {
        var (metrics, scope) = Fresh();

        using (scope)
        {
            var body = metrics.Render();

            Assert.Contains("ingestion_delivered_total 0", body);
            Assert.Contains("ingestion_flushes_total 0", body);
            Assert.Contains("ingestion_rows_stored_total 0", body);
            Assert.Contains("ingestion_consecutive_aborts 0", body);
            Assert.Contains("ingestion_reconcile_deficit 0", body);
            Assert.Contains("ingestion_reconcile_alarms_total 0", body);
            Assert.Contains("ingestion_reconcile_last_alarm_delta 0", body);
            Assert.Contains("rules_evaluated_total 0", body);
            Assert.Contains("alerting_opened_total 0", body);
            Assert.Contains("watchdog_device_offline_total 0", body);

            // no rejection happened, so there is no code series to invent.
            Assert.DoesNotContain("ingestion_rejected_total", body);

            // the lag gauge is a real source now: 0 on a quiet buffer, never absent.
            Assert.Contains("processing_batch_lag_seconds 0", body);
        }
    }

    [Fact]
    public void the_batch_lag_is_the_age_of_the_oldest_waiting_delivery()
    {
        var lag = new BatchLagGauge();
        var (metrics, scope) = Fresh(lag: lag);

        using (scope)
        {
            lag.Arrived(DateTimeOffset.UtcNow.AddSeconds(-3));

            var body = metrics.Render();
            var line = body
                .Split('\n')
                .Single(l => l.StartsWith("processing_batch_lag_seconds ", StringComparison.Ordinal));
            var value = double.Parse(line.Split(' ')[1], CultureInfo.InvariantCulture);

            Assert.InRange(value, 2.5, 4.0);
        }
    }

    // ---- the pure source: real counters, null unused dependencies ------------

    internal static (PipelineMetrics Metrics, IDisposable Scope) Fresh(
        Action<ReconcileCounters, RejectionCounters, FlushCounters>? seed = null,
        BatchLagGauge? lag = null)
    {
        var bus = new InProcessEventBus();
        var reconcile = new ReconcileCounters();
        var rejections = new RejectionCounters(reconcile);
        var flushes = new FlushCounters(reconcile);

        seed?.Invoke(reconcile, rejections, flushes);

        var rules = new RulesEngine(null!, bus, NullLogger<RulesEngine>.Instance);
        var alerts = new AlertLifecycle(null!, bus, NullLogger<AlertLifecycle>.Instance);
        var watchdog = new OfflineWatchdog(null!, bus, null!, NullLogger<OfflineWatchdog>.Instance);
        var email = new EmailNotifier(bus, null!, null!, null!, NullLogger<EmailNotifier>.Instance);
        var telegram = new TelegramNotifier(
            bus, null!, null!, null!, null!, NullLogger<TelegramNotifier>.Instance);

        var metrics = new PipelineMetrics(
            rules, alerts, watchdog, email, telegram, rejections, flushes, reconcile,
            lag ?? new BatchLagGauge());

        return (metrics, new Scope(rules, alerts, email, telegram));
    }

    internal sealed class Scope(
        RulesEngine rules, AlertLifecycle alerts, EmailNotifier email, TelegramNotifier telegram)
        : IDisposable
    {
        public void Dispose()
        {
            rules.Dispose();
            alerts.Dispose();
            email.Dispose();
            telegram.Dispose();
        }
    }
}
