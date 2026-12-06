namespace Nabd.ProcessingHost.Observability;

using System.Diagnostics;
using Nabd.Alerting;
using Nabd.Ingestion;
using Nabd.Notifications;
using Nabd.Rules;
using Nabd.SharedKernel;

/// <summary>
/// P6 spec 09 S3 — the ProcessingHost's metric snapshot.
///
/// The host has no HTTP surface, so the values are read here and handed to the S1
/// renderer by <see cref="MetricsListener"/>. Every source is a counter that already
/// existed and was already written by the real path (plan/06 §11 / NFR-10); this class
/// invents no measurement. Per-process by nature: a restart resets every counter, which
/// is exactly what a Prometheus counter is for.
///
/// <c>processing_batch_lag_seconds</c> (P6 spec 13 S3) is the age of the oldest delivery
/// still waiting in the flush buffer, from the broker's own stamp — the batch queue's
/// share of NFR-02, not the whole alert-latency number. No histograms (no consumer until
/// a scraper exists) and no cross-process aggregation.
/// </summary>
public sealed class PipelineMetrics
{
    private readonly RulesEngine _rules;
    private readonly AlertLifecycle _alerts;
    private readonly OfflineWatchdog _watchdog;
    private readonly EmailNotifier _email;
    private readonly TelegramNotifier _telegram;
    private readonly RejectionCounters _rejections;
    private readonly FlushCounters _flushes;
    private readonly ReconcileCounters _reconcile;
    private readonly BatchLagGauge _lag;
    private readonly long _startTimestamp = Stopwatch.GetTimestamp();
    private readonly DateTimeOffset _startedAt = DateTimeOffset.UtcNow;

    public PipelineMetrics(
        RulesEngine rules,
        AlertLifecycle alerts,
        OfflineWatchdog watchdog,
        EmailNotifier email,
        TelegramNotifier telegram,
        RejectionCounters rejections,
        FlushCounters flushes,
        ReconcileCounters reconcile,
        BatchLagGauge lag)
    {
        _rules = rules;
        _alerts = alerts;
        _watchdog = watchdog;
        _email = email;
        _telegram = telegram;
        _rejections = rejections;
        _flushes = flushes;
        _reconcile = reconcile;
        _lag = lag;
    }

    /// <summary>The scrape body — the S1 renderer over one frozen read.</summary>
    public string Render() => PrometheusText.Render(Snapshot());

    /// <summary>One frozen read of every counter this process owns.</summary>
    public IReadOnlyList<MetricSample> Snapshot()
    {
        var samples = new List<MetricSample>();

        // ===== rules (plan/06 §11) ==========================================
        Add(samples, "rules_evaluated_total", MetricKind.Counter,
            "Readings evaluated against a rule in this process.", _rules.Evaluated);
        Add(samples, "rules_crossing_detected_total", MetricKind.Counter,
            "Rule crossings detected in this process.", _rules.Crossings);
        Add(samples, "rules_state_writes_total", MetricKind.Counter,
            "Rule-state rows written by this process (transitions + checkpoints).", _rules.StateWrites);

        // ===== alerting (plan/06 §5, §11) ===================================
        Add(samples, "alerting_opened_total", MetricKind.Counter,
            "Alerts opened by this process.", _alerts.Opened);
        Add(samples, "alerting_deduplicated_total", MetricKind.Counter,
            "Crossings deduplicated against an open alert in this process.", _alerts.Deduplicated);
        Add(samples, "alerting_suppressed_total", MetricKind.Counter,
            "Crossings suppressed by the cooldown in this process.", _alerts.Suppressed);
        Add(samples, "alerting_resolved_total", MetricKind.Counter,
            "Alerts resolved by this process.", _alerts.Resolved);
        Add(samples, "alerting_muted_total", MetricKind.Counter,
            "Crossings recorded but muted by quiet hours in this process.", _alerts.Muted);

        // ===== watchdog (plan/06 §4, §11) ===================================
        Add(samples, "watchdog_device_offline_total", MetricKind.Counter,
            "Devices detected offline in this process.", _watchdog.OfflineDetections);
        Add(samples, "watchdog_device_online_restored_total", MetricKind.Counter,
            "Devices restored online in this process.", _watchdog.OnlineRestorations);

        // ===== notifications (plan/06 §11) ==================================
        Add(samples, "notifications_dispatched_total", MetricKind.Counter,
            "Notifications handed to a delivery channel in this process.", _email.Dispatched,
            new Dictionary<string, string> { ["channel"] = "email" });
        Add(samples, "notifications_dispatched_total", MetricKind.Counter,
            "Notifications handed to a delivery channel in this process.", _telegram.Dispatched,
            new Dictionary<string, string> { ["channel"] = "telegram" });

        // ===== ingestion (NFR-10 ingress/error rate; plan/06 §11) ===========
        Add(samples, "ingestion_delivered_total", MetricKind.Counter,
            "Readings delivered to the pipeline in this process.", _reconcile.Snapshot().Delivered);
        Add(samples, "ingestion_flushes_total", MetricKind.Counter,
            "Flush attempts that reached a durable outcome in this process.", _flushes.Flushes);
        Add(samples, "ingestion_rows_stored_total", MetricKind.Counter,
            "Readings stored by this process.", _flushes.RowsStored);
        Add(samples, "ingestion_ladder_descended_total", MetricKind.Counter,
            "Poison-ladder descents in this process.", _flushes.LadderDescents);
        Add(samples, "ingestion_poison_receipts_total", MetricKind.Counter,
            "DLQ poison receipts written by this process.", _flushes.PoisonReceipts);
        Add(samples, "ingestion_transient_aborts_total", MetricKind.Counter,
            "Transient flush aborts in this process.", _flushes.TransientAborts);
        Add(samples, "ingestion_consecutive_aborts", MetricKind.Gauge,
            "The current consecutive-abort streak (resets on a successful flush).", _flushes.ConsecutiveAborts);

        foreach (var (code, count) in _rejections.Snapshot().OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            Add(samples, "ingestion_rejected_total", MetricKind.Counter,
                "Ingestion rejections by reason code in this process.", count,
                new Dictionary<string, string> { ["code"] = code });
        }

        Add(samples, "processing_batch_lag_seconds", MetricKind.Gauge,
            "Age of the oldest delivery still waiting to be flushed, from its broker arrival stamp.",
            _lag.AgeSeconds(DateTimeOffset.UtcNow));

        var ledger = _reconcile.Snapshot();
        Add(samples, "ingestion_reconcile_deficit", MetricKind.Gauge,
            "Accepted-but-unaccounted readings right now.", ledger.Deficit);
        Add(samples, "ingestion_reconcile_alarms_total", MetricKind.Counter,
            "Reconcile watchdog alarms raised in this process.", ledger.Alarms);
        Add(samples, "ingestion_reconcile_last_alarm_delta", MetricKind.Gauge,
            "The delta pinned by the most recent reconcile alarm.", ledger.LastAlarmDelta);

        // ===== the process itself ===========================================
        Add(samples, "process_uptime_seconds", MetricKind.Gauge,
            "Seconds since this process started.", Stopwatch.GetElapsedTime(_startTimestamp).TotalSeconds);
        Add(samples, "process_start_time_seconds", MetricKind.Gauge,
            "Unix time when this process started.", _startedAt.ToUnixTimeMilliseconds() / 1000.0);

        return samples;
    }

    private static void Add(
        List<MetricSample> samples,
        string name,
        MetricKind kind,
        string help,
        double value,
        IReadOnlyDictionary<string, string>? labels = null) =>
        samples.Add(new MetricSample(name, kind, help, value, labels));
}
