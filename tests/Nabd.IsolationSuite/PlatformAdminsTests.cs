namespace Nabd.IsolationSuite;

using Microsoft.Extensions.Logging;
using Nabd.Identity;
using Nabd.Identity.Contracts;
using Npgsql;
using Xunit;

// P5 spec 09b S5a — the staff surface, first two verbs (list + invite).
//
// T5.1 speaks through the service; T5.2/T5.3 also assert the ROW on the owner lane
// (NULL password hash, one reset token) rather than trusting the service's own echo.
// T5.7 exercises the reset lane directly: the invite's whole point is that the email
// can only reach the staff row with that address, never the customer who shares it.

public sealed class PlatformAdminsTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static string Uid() => Guid.NewGuid().ToString("N")[..12].ToLowerInvariant();

    private sealed record Reg(TenantRegistrationResult Value, string Email)
    {
        public Guid TenantId => Value.Tenant.TenantId;
        public Guid AdminUserId => Value.AdminUser.UserId;
    }

    private sealed record Staff(Guid UserId, string Email, PlatformCaller Caller);

    private async Task<Reg> RegisterAsync(string label)
    {
        var email = $"{Uid()}-{label}@wall.test";
        var registration = new TenantRegistration(pg.Db);
        var result = await registration.RegisterTenantAsync(new RegisterTenantRequest(
            Name: $"Admins {label}",
            Slug: $"pa-{label}-{Uid()}",
            AdminEmail: email,
            AdminDisplayName: $"{label} Admin",
            AdminPassword: "CorrectHorse1!",
            AdminLocale: "en"));
        Assert.True(result.IsSuccess, $"SETUP failed (registration): {result.Error}");
        return new Reg(result.Value, email);
    }

    private async Task<Staff> StaffAsync()
    {
        var email = $"staff-{Uid()}@wall.test";
        var userId = await pg.CreatePlatformAdminAsync(email, password: null);
        return new Staff(userId, email, new PlatformCaller(userId, ["platform_admin"]));
    }

    // A fresh throttle per service: the reset lane records a failure per call, and a shared
    // one would turn the second invite of a fact into `login_backoff` (a test artifact).
    private PlatformAdmins NewService(ILogger<PlatformAdmins>? log = null, CapturingSender? sender = null) =>
        new(pg.Db, new UserAuthentication(pg.Db, new LoginThrottle(), sender ?? new CapturingSender()), log);

    private async Task<long> OwnerCountAsync(string sql, params (string Name, object Value)[] args)
    {
        await using var conn = await pg.Owner.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value);
        return (long)(await cmd.ExecuteScalarAsync())!;
    }

    private async Task<object?> OwnerScalarAsync(string sql, params (string Name, object Value)[] args)
    {
        await using var conn = await pg.Owner.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value);
        return await cmd.ExecuteScalarAsync();
    }

    private sealed class CapturingLog : ILogger<PlatformAdmins>
    {
        public List<string> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state,
            Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Add(formatter(state, exception));
    }

    private sealed class CapturingSender : IEmailSender
    {
        public List<EmailMessage> Sent { get; } = [];
        public Task SendAsync(EmailMessage message, CancellationToken ct = default)
        {
            Sent.Add(message);
            return Task.CompletedTask;
        }
    }

    // ---- T5.1: the staff list is tenant-less rows only --------------------------------

    [Fact]
    public async Task the_staff_list_returns_only_tenant_less_rows()
    {
        var customer = await RegisterAsync("list");      // a customer admin must NOT appear
        var staff = await StaffAsync();

        var listed = await NewService().ListAsync(staff.Caller);

        Assert.True(listed.IsSuccess, listed.Error);
        Assert.NotEmpty(listed.Value);
        Assert.Contains(staff.Email, listed.Value.Select(r => r.Email));
        Assert.DoesNotContain(customer.Email, listed.Value.Select(r => r.Email));

        var staffTotal = await OwnerCountAsync(
            "SELECT count(*) FROM identity.users WHERE tenant_id IS NULL");
        Assert.Equal(staffTotal, (long)listed.Value.Count);
        Assert.Equal(listed.Value.Count, listed.Value.Select(r => r.UserId).Distinct().Count());
    }

    // ---- T5.8: the list says who never activated, from the hash itself (S7c) ----------

    [Fact]
    public async Task the_staff_list_reports_activation_from_the_password_hash()
    {
        var active = await pg.CreatePlatformAdminAsync(
            $"active-{Uid()}@wall.test", password: "CorrectHorse1!");
        var invited = await pg.CreatePlatformAdminAsync(
            $"pending-{Uid()}@wall.test", password: null);
        var caller = new PlatformCaller(active, ["platform_admin"]);

        var listed = await NewService().ListAsync(caller);

        Assert.True(listed.IsSuccess, listed.Error);
        var byId = listed.Value.ToDictionary(row => row.UserId);
        Assert.True(byId[active].Activated);
        Assert.False(byId[invited].Activated);   // password_hash IS NULL: resend is offered
    }

    // ---- T5.2: an invite is a NULL-hash row + exactly one reset token + one audit line --

    [Fact]
    public async Task an_invite_creates_a_passwordless_row_with_one_reset_token()
    {
        var staff = await StaffAsync();
        var log = new CapturingLog();
        var sender = new CapturingSender();
        var svc = NewService(log, sender);
        var email = $"invite-{Uid()}@wall.test";

        var invited = await svc.InviteAsync(staff.Caller,
            new PlatformNewAdminRequest(email, "Invited One", "ar"));

        Assert.True(invited.IsSuccess, invited.Error);
        Assert.Equal("ar", invited.Value.Locale);
        Assert.Equal(email, invited.Value.Email);

        // the row is real, has NO usable password, and is staff
        Assert.Equal(1L, await OwnerCountAsync("""
            SELECT count(*) FROM identity.users
             WHERE id = @u AND tenant_id IS NULL AND password_hash IS NULL
            """, ("u", invited.Value.UserId)));

        // exactly ONE reset token, bound to THAT row
        Assert.Equal(1L, await OwnerCountAsync(
            "SELECT count(*) FROM identity.password_reset_tokens WHERE user_id = @u",
            ("u", invited.Value.UserId)));
        Assert.Single(sender.Sent);
        Assert.Contains(email, sender.Sent[0].To);

        Assert.Single(log.Lines);
        Assert.Contains("action=platform_admin.create", log.Lines[0]);
        Assert.Contains($"target_user={invited.Value.UserId}", log.Lines[0]);
        Assert.Contains("outcome=created+invited", log.Lines[0]);
    }

    // ---- T5.3: an existing staff email is refused ------------------------------------

    [Fact]
    public async Task an_invite_with_an_existing_staff_email_is_email_taken()
    {
        var staff = await StaffAsync();
        var log = new CapturingLog();
        var svc = NewService(log);

        var refused = await svc.InviteAsync(staff.Caller,
            new PlatformNewAdminRequest(staff.Email, "Duplicate Staff"));

        Assert.False(refused.IsSuccess);
        Assert.Equal(IdentityErrors.EmailTaken, refused.Error);
        Assert.Equal(1L, await OwnerCountAsync(
            "SELECT count(*) FROM identity.users WHERE email = @e AND tenant_id IS NULL",
            ("e", staff.Email)));

        Assert.Single(log.Lines);
        Assert.Contains("outcome=denied", log.Lines[0]);
    }

    // ---- T5.4: update is name + locale, and ONLY those -------------------------------

    [Fact]
    public async Task update_changes_name_and_locale_and_leaves_email_and_hash_alone()
    {
        var staff = await StaffAsync();
        var targetEmail = $"upd-{Uid()}@wall.test";
        var targetId = await pg.CreatePlatformAdminAsync(targetEmail, "CorrectHorse1!");
        var log = new CapturingLog();

        var beforeHash = await OwnerScalarAsync(
            "SELECT password_hash FROM identity.users WHERE id = @u", ("u", targetId));
        Assert.NotNull(beforeHash);

        var updated = await NewService(log).UpdateAsync(staff.Caller, targetId, "Renamed Staff", "ar");

        Assert.True(updated.IsSuccess, updated.Error);
        Assert.Equal("Renamed Staff", updated.Value.DisplayName);
        Assert.Equal("ar", updated.Value.Locale);
        Assert.Equal(targetEmail, updated.Value.Email);

        Assert.Equal("Renamed Staff", await OwnerScalarAsync(
            "SELECT display_name FROM identity.users WHERE id = @u", ("u", targetId)));
        Assert.Equal("ar", await OwnerScalarAsync(
            "SELECT locale FROM identity.users WHERE id = @u", ("u", targetId)));
        // email is CITEXT: read it cast, or Npgsql cannot map the column's type at all
        Assert.Equal(targetEmail, await OwnerScalarAsync(
            "SELECT email::text FROM identity.users WHERE id = @u", ("u", targetId)));
        Assert.Equal(beforeHash, await OwnerScalarAsync(
            "SELECT password_hash FROM identity.users WHERE id = @u", ("u", targetId)));

        Assert.Single(log.Lines);
        Assert.Contains("action=platform_admin.update", log.Lines[0]);
        Assert.Contains($"target_user={targetId}", log.Lines[0]);
        Assert.Contains("outcome=updated", log.Lines[0]);
    }

    // ---- T5.6: the database refuses a CUSTOMER actor with no C# in the path -----------

    [Fact]
    public async Task a_customer_actor_is_refused_by_the_functions_themselves()
    {
        var customer = await RegisterAsync("db-guard");
        var target = Guid.NewGuid();

        await using var conn = await pg.Db.OpenPlatformConnectionAsync();

        async Task<string?> CallAsync(string sql, params (string Name, object Value)[] args)
        {
            await using var cmd = new NpgsqlCommand(sql, conn);
            foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value);
            var raw = await cmd.ExecuteScalarAsync();
            return raw is null or DBNull ? null : (string)raw;
        }

        Assert.Equal(IdentityErrors.Forbidden, await CallAsync(
            "SELECT identity.platform_create_admin(@actor, @user, @email, @name, @locale, NULL::text)",
            ("actor", customer.AdminUserId), ("user", target),
            ("email", $"dbguard-{Uid()}@wall.test"), ("name", "Nope"), ("locale", "en")));
        Assert.Equal(IdentityErrors.Forbidden, await CallAsync(
            "SELECT identity.platform_update_admin(@actor, @user, @name, @locale)",
            ("actor", customer.AdminUserId), ("user", target), ("name", "Nope"), ("locale", "en")));
        Assert.Equal(IdentityErrors.Forbidden, await CallAsync(
            "SELECT identity.platform_delete_admin(@actor, @user)",
            ("actor", customer.AdminUserId), ("user", target)));

        // a refusal that still wrote would be the worst of both worlds
        Assert.Equal(0L, await OwnerCountAsync(
            "SELECT count(*) FROM identity.users WHERE id = @u", ("u", target)));
    }

    // ---- T5.7: the platform reset mail cannot reach a customer of the same address ----

    [Fact]
    public async Task a_staff_address_cannot_also_be_a_customer_address()
    {
        var email = $"same-{Uid()}@wall.test";
        var staffId = await pg.CreatePlatformAdminAsync(email, password: null);

        // One address, one account (0034's global unique index): a registration for the same
        // address is refused, so the shared reset lane has exactly one row it could ever touch.
        var registration = new TenantRegistration(pg.Db);
        var customer = await registration.RegisterTenantAsync(new RegisterTenantRequest(
            Name: "Same Address", Slug: $"same-{Uid()}", AdminEmail: email,
            AdminDisplayName: "Same Address", AdminPassword: "CorrectHorse1!", AdminLocale: "en"));
        Assert.False(customer.IsSuccess);
        Assert.Equal(IdentityErrors.EmailTaken, customer.Error);

        Assert.Equal(1L, await OwnerCountAsync(
            "SELECT count(*) FROM identity.users WHERE id = @u", ("u", staffId)));

        var auth = new UserAuthentication(pg.Db, new LoginThrottle(), new CapturingSender());
        var sent = await auth.RequestPasswordResetAsync(new ResetPasswordRequest(email));
        Assert.True(sent.IsSuccess, sent.Error);

        Assert.Equal(1L, await OwnerCountAsync(
            "SELECT count(*) FROM identity.password_reset_tokens WHERE user_id = @u", ("u", staffId)));
    }
}
