using System.Text.Json.Serialization;
using Nabd.Assets;
using Nabd.Assets.Contracts;
using Nabd.Identity;
using Nabd.Identity.Contracts;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Nabd.ApiHost.Auth;
using Nabd.ApiHost.Errors;
using Nabd.ApiHost.Health;
using Nabd.ApiHost.Observability;
using Nabd.Admin.Contracts;
using Nabd.Admin;
using Microsoft.AspNetCore.Authorization;
using Nabd.Ingestion.Contracts;
using Nabd.Ingestion;
using Nabd.TelemetryStore;
using Nabd.TelemetryStore.Contracts;
using Nabd.Rules;
using Nabd.Rules.Contracts;
using Nabd.Alerting;
using Nabd.Notifications;
using Nabd.Notifications.Contracts;
using Nabd.Alerting.Contracts;
using Nabd.Realtime.Contracts;
using Nabd.ApiHost.Realtime;
using Nabd.ApiHost.Signup;
using Nabd.Feedback;
using Nabd.Feedback.Contracts;
using Nabd.SharedKernel;

_ = Nabd.Identity.EnumerationArmor.BurnHash;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers().AddJsonOptions(o =>
{
    // 03 §8: minimal API surface — no camelCase surprises, enums as strings for log readability
    o.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
});
builder.Services.AddOpenApi();
// Postman's importer speaks OpenAPI 3.0 — a SECOND document pinned at 3.0 so
// the import path works (v1 stays 3.1 for tooling that wants the newest).
builder.Services.AddOpenApi("postman", o =>
    o.OpenApiVersion = Microsoft.OpenApi.OpenApiSpecVersion.OpenApi3_0);

// JWT wall (spec 04): parameters live in JwtWall — one definition, shared
// with the suite; the suite green and the host's runtime view cannot drift.
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(JwtWall.Configure);

// The walls' policy registry — from PolicyBook, one definition (spec 04):
// viewer/tenant_admin/platform_admin + FallbackPolicy deny-by-default.
builder.Services.AddAuthorization(PolicyBook.Register);

// ===== Room wiring (composition root — the ONLY place impl assemblies are touched) =====
// P0: Assets' in-memory stub. P1/P2 swap implementations behind the same contracts.
builder.Services.AddSingleton<IdentityDb>();
builder.Services.AddSingleton<ITenantRegistration, TenantRegistration>();
// P5 spec 09b S4: one instance, two contracts — the tenant doors and the audited
// platform door run the same bodies, so the two cannot drift apart.
builder.Services.AddSingleton<UserManagement>();
builder.Services.AddSingleton<IUserManagement>(sp => sp.GetRequiredService<UserManagement>());
builder.Services.AddSingleton<IPlatformUsers>(sp => sp.GetRequiredService<UserManagement>());
// P5 spec 09b S5: the staff surface. Its writes go through 0038's definer doors; the
// invite reuses the realm-aware reset lane (S2b), so a staff row can set a first password.
builder.Services.AddSingleton<IPlatformAdmins, PlatformAdmins>();
builder.Services.AddSingleton<LoginThrottle>();
// P7 spec 01 S2: the anonymous signup door's per-address window. The default is
// ten workspaces an hour; NABD_SIGNUP_LIMIT_PER_HOUR overrides it (0 disables).
builder.Services.AddSingleton(sp => new SignupRateLimiter(
    sp.GetRequiredService<IConfiguration>().GetValue("NABD_SIGNUP_LIMIT_PER_HOUR", 10)));
builder.Services.AddSingleton<IUserAuthentication, UserAuthentication>();
builder.Services.AddSingleton<IEmailSender, DevLogEmailSender>();
builder.Services.AddSingleton<AdminDb>();
builder.Services.AddSingleton<IPlatformTenantAdmin, PlatformTenantAdmin>();
builder.Services.AddSingleton<AssetsDb>();
builder.Services.AddSingleton<IAssetCatalog, AssetCatalog>();
// ===== P5 spec 03 — the live dashboard's read model + push lane =====
// The status read model (0028) serves both the door (caller lane, walled) and the
// hub's post-NOTIFY re-read (system lane, tenant from the committed row).
builder.Services.AddSingleton<IAssetStatusReader, AssetStatusReader>();
builder.Services.AddSingleton<IAssetHistoryReader, AssetHistoryReader>();   // P5 spec 04 (0029)
// SignalR: one hub, one broadcaster behind the Realtime contract.
builder.Services.AddSignalR();
builder.Services.AddSingleton<IRealtimeBroadcaster, SignalRRealtimeBroadcaster>();
// The LISTEN ear: hints from 0028's trigger, re-read through the SAME reader the door uses.
builder.Services.AddHostedService<NabdEventsListener>();
builder.Services.AddSingleton<DeviceTokenHasher>();
builder.Services.AddSingleton<IDeviceLifecycle, DeviceLifecycle>();
builder.Services.AddSingleton<ITemplateCatalog,TemplateCatalog>();
builder.Services.AddSingleton<InternalSecrets>();
builder.Services.AddSingleton<IAuthorizationHandler, InternalSecretHandler>();
builder.Services.AddSingleton<IAuthorizationMiddlewareResultHandler, InternalDenyResultHandler>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton<IConsumerAccess, ConsumerAccess>();
builder.Services.AddSingleton<RulesDb>();
builder.Services.AddSingleton<IDeviceRules, DeviceRules>();
// ===== P3 spec 05 — the HTTP ingest door's wiring (plan/05 §4, VETO ruling) =====
// The door rides the SAME pipeline + store as the MQTT path; only the transport
// differs. The pipeline instance here carries the HTTP batch cap (500 — §4);
// the MQTT consumer's instance keeps its 32-message law in ProcessingHost.
builder.Services.AddSingleton(sp =>
{
    var edges = new IngestionEdges(sp.GetRequiredService<AssetsDb>());
    return new ValidationPipeline(edges, edges, maxReadingsPerBatch: 500);
});
builder.Services.AddSingleton<TelemetryStoreDb>();
builder.Services.AddSingleton<DeviceStatusTracker>();
// the tracker's CONTRACT rides beside its concrete type: the MQTT sink marks
// via the concrete, the HTTP door via the port — ONE shared buffer either way.
builder.Services.AddSingleton<IDeviceStatusTracker>(sp => sp.GetRequiredService<DeviceStatusTracker>());
builder.Services.AddSingleton<IReadingsStore>(sp => new PostgresReadingsStore(
    sp.GetRequiredService<TelemetryStoreDb>(),
    sp.GetRequiredService<IConfiguration>().GetValue("Ingestion:BatchSize", 500)));
builder.Services.AddHostedService<Nabd.TelemetryStore.DeviceStatusFlushWorker>();
builder.Services.AddSingleton<DeviceRateLimiter>();
builder.Services.AddSingleton<RejectionCounters>();
builder.Services.AddSingleton<HttpIngestDoor>();
// ===== P4 spec 05 — the Alerting room's doors (the lifecycle lives in the PH) =====
builder.Services.AddSingleton<AlertingDb>();

// ===== P4 spec 09 — the Telegram channel's self-service doors =====
// NotificationsDb is the room's own door (tenant lane + platform read); the same
// class the ProcessingHost uses, so the wall laws cannot drift between hosts.
builder.Services.AddSingleton<NotificationsDb>();
builder.Services.AddSingleton<TelegramChannels>();
builder.Services.AddSingleton<ITelegramChannels>(sp => sp.GetRequiredService<TelegramChannels>());
builder.Services.AddSingleton<IAlerting, AlertService>();
// ===== P5 spec 06 — the feedback door (writes only; the owner's read is S3) =====
builder.Services.AddSingleton<FeedbackDb>();
builder.Services.AddSingleton<IFeedback, FeedbackService>();
// Health endpoints (ADR-010; 08 §6): liveness = process up.
// Readiness expands in P1+ to probe DB, queue and broker session (08 §6 readiness list).
// P6 spec 09 S2: the in-process metrics registry behind the scrape door.
builder.Services.AddHealthChecks();
builder.Services.AddSingleton<HttpMetrics>();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    // Dev metadata (OpenAPI doc for Postman import) — anonymous like the health
    // doors: it describes the API, it never calls the rooms. Also a FallbackPolicy
    // 401 victim until pinned (2026-11-09: Postman import could not read it).
    app.MapOpenApi().AllowAnonymous();
}

app.MapControllers();
// P5 spec 03: /hubs/dashboard — [Authorize] on the hub; the token rides ?access_token=
// on this path only (JwtWall's OnMessageReceived).
app.MapHub<DashboardHub>("/hubs/dashboard");

// P6 spec 09 S2: count every handled request (except the scrape and the probes) before
// authentication, so a 401/403 is counted too; the scrape is the Prometheus text format.
app.UseMiddleware<RequestMetricsMiddleware>();
app.UseAuthentication();
app.UseAuthorization();

// P6 spec 12 S2: a dependency timeout (the history read under load) answers 503 +
// `server:timeout` + Retry-After instead of an untyped 500. Everything else keeps the
// default path — a real bug is still a 500, never disguised as a slow dependency.
app.UseMiddleware<TimeoutMiddleware>();

// Health doors are PRE-auth by design (liveness/readiness probes are unauthenticated
// infrastructure calls). FallbackPolicy deny-by-default would 401 them — exempt here.
// (RouteWallTests reflect controllers only; these two stay outside that net by shape.)
app.MapHealthChecks("/health/live").AllowAnonymous();

// P3 spec 06: readiness JSON now carries the per-reason rejection counters —
// the honest metrics floor (plan/09 §8 spirit). The counters are THIS
// process's rejections (HTTP path); the MQTT path's authoritative count rides
// telemetry.raw_rejects (0019) — DB-backed, no process can lose it.
//
// P6 spec 13 S1: the verdict is real. Postgres is the API's only infrastructure
// dependency, so readiness means exactly "the database answers" (plan/08 §6),
// bounded at 2 s; a dead database is 503, never a quiet "degraded" that a deploy
// probe cannot tell from a healthy host. The version is the SDK's
// informational string (commit sha included), not a literal.
app.MapGet("/health/ready", async (TelemetryStoreDb db, RejectionCounters counters, CancellationToken ct) =>
{
    var databaseUp = await Readiness.DatabaseAnswersAsync(db, ct);
    return Results.Json(
        Readiness.Report(databaseUp, counters.Snapshot()),
        statusCode: databaseUp ? StatusCodes.Status200OK : StatusCodes.Status503ServiceUnavailable);
}).AllowAnonymous();

// P6 spec 09 S2: the scrape door. Anonymous like the health probes (a scraper has no
// user); the loopback deployment is the boundary. RequestMetricsMiddleware excludes this
// path, so a scrape can never feed its own counter.
app.MapGet("/metrics", (HttpMetrics metrics, RejectionCounters rejections) =>
        Results.Text(metrics.Render(rejections), PrometheusText.ContentType))
    .AllowAnonymous();

app.Run();

// Test-visible Program (spec 07): the HTTP deny-matrix suite bootstraps the
// REAL host in-process (WebApplicationFactory). A top-level Program compiles
// to an internal class the test assembly cannot name — the partial makes it
// public for tests only, and adds zero runtime surface (NFR-06).
public partial class Program { }
