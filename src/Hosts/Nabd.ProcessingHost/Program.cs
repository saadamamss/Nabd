using Microsoft.Extensions.Configuration;
using Nabd.Alerting;
using Nabd.Ingestion;
using Nabd.Notifications;
using Nabd.ProcessingHost;
using Nabd.ProcessingHost.Observability;
using Nabd.Rules;
using Nabd.TelemetryStore;
using Nabd.TelemetryStore.Contracts;

var builder = Host.CreateApplicationBuilder(args);

// P4 spec 10 (D10g): the ONE measured vertical — ingestion → rules → alerting
// → notifications. It lives in P4Vertical.cs so the acceptance E2E boots the
// same registration list in-process instead of copying it.
builder.Services.AddP4Vertical();

// The broker ear (MQTT) — deliberately outside the vertical: the E2E never dials EMQX.
builder.Services.AddHostedService<ProcessingWorker>();

// P4 spec 13 S3: the outbox's ear for the HTTP path — outside the vertical for the
// same reason as the broker ear. It publishes the SAME CommittedBatch into the SAME
// engine, drained only after the publish returns (D13-3).
builder.Services.AddSingleton<IRulesOutbox, PostgresRulesOutbox>();
builder.Services.AddHostedService<RulesOutboxWorker>();

// P4 spec 09: the Telegram channel — config/token, link service, bot ear, delivery lane.
builder.Services.AddSingleton<TelegramChannelConfig>();
builder.Services.AddSingleton<ITelegramTransport, HttpTelegramTransport>();
builder.Services.AddSingleton<TelegramChannels>();
builder.Services.AddSingleton<TelegramQueue>();
builder.Services.AddSingleton(TelegramRetryPolicy.Default);
builder.Services.AddSingleton<TelegramNotificationSender>();
builder.Services.AddSingleton<TelegramNotifier>();
builder.Services.AddHostedService<TelegramDispatchWorker>();
builder.Services.AddHostedService<TelegramBotWorker>();

// P6 spec 09 S3 + spec 13 S2: the loopback door — one listener, three paths
// (/metrics, /health/live, /health/ready). It reads the counters the pipeline
// already writes and never mutates them; NABD_METRICS_URL stays loopback by
// default, and no public port or container is opened.
//
// BrokerLink is built from the SAME config key the worker uses for its shard
// count, so readiness compares "subscribed" against what this process actually
// configured. A mismatch can only make readiness pessimistic.
builder.Services.AddSingleton<PipelineMetrics>();
builder.Services.AddSingleton(new BrokerLink(
    builder.Configuration.GetValue("Ingestion:ConsumerShards", 1)));
builder.Services.AddHostedService<LoopbackDoor>();

var host = builder.Build();

// P4 spec 04/05/08/09: subscribers and state exist BEFORE the first publish.
host.Services.GetRequiredService<RulesEngine>();        // spec 04: the engine is built before any worker starts
host.Services.GetRequiredService<AlertLifecycle>();     // spec 05: subscribed before the pump's first publish
host.Services.GetRequiredService<EmailNotifier>();      // spec 08: the email subscriber must exist first
host.Services.GetRequiredService<TelegramNotifier>();   // spec 09: the same boot-order law
host.Run();
