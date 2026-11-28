namespace Nabd.IsolationSuite;

using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Nabd.Alerting;
using Nabd.Assets;
using Nabd.Assets.Contracts;
using Nabd.Identity;
using Nabd.Identity.Contracts;
using Nabd.ProcessingHost;
using Nabd.Rules;
using Nabd.SharedKernel;
using Nabd.TelemetryStore;
using Nabd.TelemetryStore.Contracts;
using Xunit;

// P4 spec 13 S3 — the outbox's read side at the REAL seams: the app lane, the
// real engine/alerting rooms, the real /ingest/v1 door, and a real Timescale
// container. Nothing here fakes the DB or the door; the only stand-ins are a
// recording bus (for the order/rollback laws) and a throwing bus (the
// at-least-once law).
//
// Facts 15–20 (spec: "the drainer"):
//   15  id order, publish-then-delete, a throwing bus leaves every row
//   16  redelivery is safe — the engine's window drops the duplicate
//   17  HTTP closes gap (a): door → store → ticket → drainer → engine → alert,
//       both directions (raise and condition_restored), no MQTT anywhere
//   18  the MQTT write path is untouched: StoreFlushAsync writes ZERO tickets
//   19  prune is LOUD: the warning names the count it deleted
//   20  the wall holds: worker in the host, port in the room, contracts only

public sealed class RulesOutboxDrainerTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);
    private static readonly JsonSerializerOptions JsonWeb = new(JsonSerializerDefaults.Web);

    private static string Uid() => Guid.NewGuid().ToString("N")[..12].ToLowerInvariant();

    private static CallerContext Admin(TenantRegistrationResult t) =>
        new(t.AdminUser.UserId, t.Tenant.TenantId, ["tenant_admin"]);

    // ---- the rig: real doors for tenant/asset/device, owner lane for seeds ------

    private async Task<TenantRegistrationResult> RegisterAsync(string label)
    {
        var registration = new TenantRegistration(pg.Db);
        var result = await registration.RegisterTenantAsync(new RegisterTenantRequest(
            Name: $"Drain {label}",
            Slug: $"dr-{label}-{Uid()}",
            AdminEmail: $"{Uid()}-{label}@dr.test",
            AdminDisplayName: $"{label} Admin",
            AdminPassword: "CorrectHorse1",
            AdminLocale: "en"));
        Assert.True(result.IsSuccess, $"SETUP failed (registration): {result.Error}");
        return result.Value;
    }

    /// <summary>The fridge shape: temperature 2–8 (so the mint seeds an
    /// outside_range rule with a 60 s window) + a non-threshold door channel.</summary>
    private async Task<Guid> EnsureTemplateAsync(string label)
    {
        var key = $"dr-{label}-{Uid()}";
        await using (var conn = await pg.Owner.OpenConnectionAsync())
        {
            await using var ins = new NpgsqlCommand("""
                INSERT INTO assets.asset_type_templates (key, name_ar, name_en)
                VALUES (@k, 'قالب', 'Drain Template');
                INSERT INTO assets.channel_definitions
                    (template_id, key, name_ar, name_en, unit, data_type, lower_limit, upper_limit)
                SELECT t.id, c.key, 'قناة', 'Channel', c.unit, 'number', c.lo, c.hi
                FROM (VALUES
                    ('temperature', '°C', 2.0::double precision, 8.0::double precision),
                    ('door',        'state', NULL::double precision, NULL::double precision)
                ) AS c(key, unit, lo, hi)
                JOIN assets.asset_type_templates t ON t.key = @k;
                """, conn);
            ins.Parameters.AddWithValue("k", key);
            await ins.ExecuteNonQueryAsync();
        }
        return (Guid)(await ScalarAsync(
            "SELECT id FROM assets.asset_type_templates WHERE key = @k", ("k", key)))!;
    }

    private async Task<Seed> SeedAsync(string label)
    {
        var tenant = await RegisterAsync(label);
        var template = await EnsureTemplateAsync(label);

        var assets = new AssetCatalog(pg.Assets);
        var created = await assets.CreateAssetAsync(Admin(tenant),
            new CreateAssetRequest(tenant.Tenant.TenantId, template, $"Anchor {Uid()}", null, null));
        Assert.True(created.IsSuccess, $"SETUP failed (asset): {created.Error}");

        var devices = new DeviceLifecycle(pg.Assets, new DeviceTokenHasher());
        var minted = await devices.CreateDeviceAsync(Admin(tenant),
            new DeviceCreateRequest(tenant.Tenant.TenantId, created.Value.AssetId, $"Dev {label}"));
        Assert.True(minted.IsSuccess, $"SETUP failed (mint): {minted.Error}");

        return new Seed(tenant, created.Value.AssetId, minted.Value.Device.DeviceId, minted.Value.Token);
    }

    private sealed record Seed(
        TenantRegistrationResult Tenant, Guid AssetId, Guid DeviceId, string DeviceToken);

    /// <summary>A ticket as the writer would leave it — owner lane: test bookkeeping.</summary>
    private async Task InsertTicketAsync(
        Guid tenantId, Guid deviceId, DateTimeOffset? createdAt, params CommittedReading[] readings)
    {
        await using var conn = await pg.Owner.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO telemetry.rules_outbox (tenant_id, device_id, readings, created_at)
            VALUES (@t, @d, @r::jsonb, COALESCE(@c::timestamptz, now()))
            """, conn);
        cmd.Parameters.AddWithValue("t", tenantId);
        cmd.Parameters.AddWithValue("d", deviceId);
        cmd.Parameters.AddWithValue("r", JsonSerializer.Serialize(readings, JsonWeb));
        cmd.Parameters.AddWithValue("c", (object?)createdAt ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync();
    }

    private static PostgresRulesOutbox Outbox(PostgresFixture p) => new(p.Telemetry);

    private static IConfiguration Config(params (string Key, string Value)[] pairs) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(pairs.ToDictionary(p => p.Key, p => (string?)p.Value))
            .Build();

    private async Task<object?> ScalarAsync(string sql, params (string Name, object Value)[] args)
    {
        await using var conn = await pg.Owner.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value);
        return await cmd.ExecuteScalarAsync();
    }

    private async Task<long> ScalarLongAsync(string sql, params (string Name, object Value)[] args)
        => (long)(await ScalarAsync(sql, args))!;

    private Task<long> OutboxCountAsync(Guid device) => ScalarLongAsync(
        "SELECT count(*) FROM telemetry.rules_outbox WHERE device_id = @d", ("d", device));

    private Task<long> AlertCountAsync(Guid assetId) => ScalarLongAsync(
        "SELECT count(*) FROM alerting.alerts WHERE asset_id = @a", ("a", assetId));

    private Task<long> EventCountAsync(Guid alertId, string evt) => ScalarLongAsync(
        "SELECT count(*) FROM alerting.alert_events WHERE alert_id = @a AND event = @e",
        ("a", alertId), ("e", evt));

    // ---- fact 15: id order, publish THEN delete, a throwing bus deletes nothing --

    [Fact]
    public async Task the_drainer_publishes_in_id_order_and_deletes_only_after_publishing()
    {
        var seed = await SeedAsync("order");
        var reading = (int i) => new CommittedReading(seed.DeviceId, "temperature", 5.0 + i, T0.AddSeconds(i));
        for (var i = 0; i < 3; i++)
            await InsertTicketAsync(seed.Tenant.Tenant.TenantId, seed.DeviceId, null, reading(i));

        var bus = new RecordingBus();
        var worker = new RulesOutboxWorker(
            Outbox(pg), bus, Config(("RulesOutbox:BatchSize", "100")), new RecordingLogger());

        Assert.True(await worker.DrainOnceAsync() >= 3);   // the table is shared by the class

        // three CommittedBatch events, ids ascending = the values 0,1,2 in that order,
        // each carrying the row's own tenant/device/readings verbatim. The drainer is
        // global by design, so the fact reads ITS OWN device out of the stream.
        var mine = bus.Published.Where(b => b.DeviceId == seed.DeviceId).ToList();
        Assert.Equal(3, mine.Count);
        Assert.Equal(new[] { 5.0, 6.0, 7.0 }, mine.Select(b => b.Readings.Single().Value));
        Assert.All(mine, b => Assert.Equal(seed.Tenant.Tenant.TenantId, b.TenantId));
        Assert.Equal(0, await OutboxCountAsync(seed.DeviceId));   // deleted, but only after

        // a bus that throws must leave EVERY row where it was (at-least-once)
        for (var i = 0; i < 3; i++)
            await InsertTicketAsync(seed.Tenant.Tenant.TenantId, seed.DeviceId, null, reading(i));

        var broken = new RulesOutboxWorker(
            Outbox(pg), new ThrowingBus(), Config(), new RecordingLogger());

        await Assert.ThrowsAsync<InvalidOperationException>(() => broken.DrainOnceAsync());
        Assert.Equal(3, await OutboxCountAsync(seed.DeviceId));
    }

    // ---- fact 16: redelivery is safe — the engine's window drops the duplicate ---

    [Fact]
    public async Task the_same_ticket_delivered_twice_opens_exactly_one_alert()
    {
        var seed = await SeedAsync("redelivery");
        var tenantId = seed.Tenant.Tenant.TenantId;

        var bus = new InProcessEventBus();
        var engine = new RulesEngine(pg.Rules, bus, NullLogger<RulesEngine>.Instance);
        var service = new AlertService(pg.Alerts);
        using var lifecycle = new AlertLifecycle(service, bus, NullLogger<AlertLifecycle>.Instance);

        var worker = new RulesOutboxWorker(Outbox(pg), bus, Config(), new RecordingLogger());

        // A crossing spans TWO batches: the engine's watermark drops a reading older
        // than the batch max − 60 s, so this is also the honest shape of a live feed.
        // Ticket 1 opens the episode, ticket 2 (61 s later) crosses.
        var first = new CommittedReading(seed.DeviceId, "temperature", 12.0, T0);
        var crossing = new CommittedReading(seed.DeviceId, "temperature", 12.0, T0.AddSeconds(61));

        await InsertTicketAsync(tenantId, seed.DeviceId, null, first);
        Assert.True(await worker.DrainOnceAsync() >= 1);
        await InsertTicketAsync(tenantId, seed.DeviceId, null, crossing);
        Assert.True(await worker.DrainOnceAsync() >= 1);

        var alertId = (Guid?)(await ScalarAsync(
            "SELECT id FROM alerting.alerts WHERE asset_id = @a", ("a", seed.AssetId)));
        Assert.NotNull(alertId);
        Assert.Equal(1, await EventCountAsync(alertId!.Value, "opened"));

        // the SAME crossing batch again — a host restart mid-drain, or a producer replay
        await InsertTicketAsync(tenantId, seed.DeviceId, null, crossing);
        Assert.True(await worker.DrainOnceAsync() >= 1);

        Assert.Equal(1, await AlertCountAsync(seed.AssetId));               // not a second alert
        Assert.Equal(1, await EventCountAsync(alertId.Value, "opened"));    // not a second event
        Assert.Equal(0, await OutboxCountAsync(seed.DeviceId));             // both tickets drained
    }

    // ---- fact 17: HTTP closes gap (a) — raise AND resolve, no MQTT ---------------

    [Fact]
    public async Task an_http_batch_opens_its_threshold_alert_and_a_normal_reading_resolves_it()
    {
        var seed = await SeedAsync("http");

        // The REAL ApiHost boots in-process: /ingest/v1 → validation → store → ticket.
        using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(b => b.UseEnvironment("Development"));
        using var client = factory.CreateClient();

        // The REAL vertical half: engine + alerting + the REAL drainer on a 50 ms poll.
        var builder = Host.CreateApplicationBuilder(
            new HostApplicationBuilderSettings { EnvironmentName = "Development" });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["RulesOutbox:PollIntervalMs"] = "50",
            ["RulesOutbox:BatchSize"] = "100",
        });
        builder.Services.AddSingleton<IEventBus, InProcessEventBus>();
        builder.Services.AddSingleton(pg.Rules);
        builder.Services.AddSingleton<RulesEngine>();
        builder.Services.AddSingleton(pg.Alerts);
        builder.Services.AddSingleton<AlertService>();
        builder.Services.AddSingleton<AlertLifecycle>();
        builder.Services.AddSingleton<IRulesOutbox>(Outbox(pg));
        builder.Services.AddHostedService<RulesOutboxWorker>();

        using var host = builder.Build();
        // boot order: subscribers exist BEFORE the first drain (the D4 law)
        host.Services.GetRequiredService<RulesEngine>();
        host.Services.GetRequiredService<AlertLifecycle>();
        await host.StartAsync();

        // an out-of-range reading (12 °C, rule 2–8) — 70 s back, so two posts can
        // span the rule's 60 s window without the test ever sleeping.
        var start = DateTimeOffset.UtcNow.AddSeconds(-70);
        Assert.Equal(200, await PostAsync(client, seed.DeviceToken, start, 12.0));          // the episode opens
        Assert.Equal(200, await PostAsync(client, seed.DeviceToken, start.AddSeconds(61), 12.0));   // 61 s later: crosses
        var found = await WaitAsync(
            () => ScalarAsync("SELECT id FROM alerting.alerts WHERE asset_id = @a",
                ("a", seed.AssetId)), TimeSpan.FromSeconds(15));
        Assert.True(found is Guid, "the HTTP batch never reached the engine");
        var alertId = (Guid)found!;

        Assert.Equal(1, await ScalarLongAsync(
            "SELECT count(*) FROM alerting.alerts WHERE asset_id = @a AND type = 'threshold'",
            ("a", seed.AssetId)));
        Assert.Equal(1, await EventCountAsync(alertId, "opened"));
        Assert.Equal(0, await OutboxCountAsync(seed.DeviceId));   // the drainer deleted it

        // a later normal reading (5 °C, inside range) restores the same episode
        Assert.Equal(200, await PostAsync(client, seed.DeviceToken, start.AddSeconds(70), 5.0));
        var status = await WaitAsync(
            async () => await ScalarAsync("SELECT status FROM alerting.alerts WHERE id = @a",
                ("a", alertId)) is "resolved" ? "resolved" : null, TimeSpan.FromSeconds(15));
        Assert.Equal("resolved", status);

        Assert.Equal(1, await ScalarLongAsync(
            "SELECT count(*) FROM alerting.alert_events WHERE alert_id = @a AND event = 'resolved' AND reason = 'condition_restored'",
            ("a", alertId)));
        Assert.Equal(0, await OutboxCountAsync(seed.DeviceId));
    }

    private static async Task<int> PostAsync(
        HttpClient client, string deviceToken, DateTimeOffset ts, double value)
    {
        var body = string.Create(CultureInfo.InvariantCulture,
            $"{{\"v\":1,\"ts\":\"{ts:O}\",\"seq\":0,\"rr\":[{{\"c\":\"temperature\",\"t\":{value}}}]}}");
        using var request = new HttpRequestMessage(HttpMethod.Post, "/ingest/v1")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", deviceToken);
        using var response = await client.SendAsync(request);
        return (int)response.StatusCode;
    }

    private static async Task<object?> WaitAsync(Func<Task<object?>> probe, TimeSpan budget)
    {
        var deadline = DateTimeOffset.UtcNow + budget;
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (await probe() is { } hit) return hit;
            await Task.Delay(50);
        }
        return null;
    }

    // ---- fact 18: the MQTT write path is untouched — no ticket, ever ------------

    [Fact]
    public async Task the_flush_path_writes_readings_and_never_a_ticket()
    {
        var seed = await SeedAsync("flush");
        var store = new PostgresReadingsStore(pg.Telemetry);

        await store.StoreFlushAsync([
            new FlushReadingDto(seed.Tenant.Tenant.TenantId, seed.DeviceId,
                "temperature", T0, 5.0, 1, T0),
        ]);

        Assert.Equal(1, await ScalarLongAsync(
            "SELECT count(*) FROM telemetry.readings WHERE device_id = @d", ("d", seed.DeviceId)));
        Assert.Equal(0, await OutboxCountAsync(seed.DeviceId));   // MQTT queues nothing
    }

    // ---- fact 19: prune is loud — the warning names the count it deleted --------

    [Fact]
    public async Task prune_deletes_only_the_expired_rows_and_says_how_many()
    {
        var seed = await SeedAsync("prune");
        var tenantId = seed.Tenant.Tenant.TenantId;

        await InsertTicketAsync(tenantId, seed.DeviceId,
            DateTimeOffset.UtcNow.AddHours(-48),
            new CommittedReading(seed.DeviceId, "temperature", 12.0, T0));
        await InsertTicketAsync(tenantId, seed.DeviceId, null,
            new CommittedReading(seed.DeviceId, "temperature", 12.0, T0.AddSeconds(1)));

        var logger = new RecordingLogger();
        var worker = new RulesOutboxWorker(Outbox(pg),
            new RecordingBus(), Config(("RulesOutbox:MaxAgeHours", "24")), logger);

        Assert.Equal(1, await worker.PruneAsync());
        Assert.Equal(1, await OutboxCountAsync(seed.DeviceId));   // the fresh one survives
        Assert.Contains(logger.Messages, m =>
            m.Contains("pruned 1 ticket") && m.Contains("24h") && m.StartsWith("Warning:"));
    }

    // ---- fact 20: the wall holds — worker in the host, port in the room ---------

    [Fact]
    public void the_drainer_is_host_wiring_and_the_port_lives_in_the_room()
    {
        Assert.Equal("Nabd.ProcessingHost", typeof(RulesOutboxWorker).Assembly.GetName().Name);
        Assert.Equal("Nabd.TelemetryStore", typeof(PostgresRulesOutbox).Assembly.GetName().Name);
        Assert.Equal("Nabd.TelemetryStore.Contracts", typeof(IRulesOutbox).Assembly.GetName().Name);
        Assert.True(typeof(RulesOutboxWorker).IsSubclassOf(typeof(BackgroundService)));
        Assert.True(typeof(IRulesOutbox).IsInterface);
    }

    // ---- fakes: the two bus verdicts and a logger the fact can read -------------

    private sealed class RecordingBus : IEventBus
    {
        public List<CommittedBatch> Published { get; } = [];

        public Task PublishAsync<T>(T evt, CancellationToken ct = default) where T : class
        {
            if (evt is CommittedBatch batch) Published.Add(batch);
            return Task.CompletedTask;
        }

        public IDisposable Subscribe<T>(Func<T, CancellationToken, Task> handler) where T : class
            => new None();
    }

    private sealed class ThrowingBus : IEventBus
    {
        public Task PublishAsync<T>(T evt, CancellationToken ct = default) where T : class
            => throw new InvalidOperationException("bus down");

        public IDisposable Subscribe<T>(Func<T, CancellationToken, Task> handler) where T : class
            => new None();
    }

    private sealed class None : IDisposable
    {
        public void Dispose() { }
    }

    private sealed class RecordingLogger : ILogger<RulesOutboxWorker>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
            => Messages.Add($"{logLevel}: {formatter(state, exception)}");
    }
}
