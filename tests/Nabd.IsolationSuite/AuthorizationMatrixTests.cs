namespace Nabd.IsolationSuite;

using System.Reflection;
using Nabd.Identity.Contracts;
using Xunit;

// Isolation-suite piece 5 (P1 spec 04): the authorization matrix — ONE source
// of truth for role→operation (plan/02 §5, plan/07 §5; overview box 5).
// Failing-first: written before Nabd.Identity.Contracts.Authorization exists.
// These are the VALVE seats: each row pins a verdict the removal drills will
// deliberately knock out later.
//
// P5 spec 09b S3 made the ladders disjoint. The old platform "superset" row and
// the "platform may cross tenants" assert were the dual role in test form; they
// are replaced by T3.5–T3.8 below, not reworded.

public sealed class AuthorizationMatrixTests
{
    // Every public Operations constant — the sweep unit for the row facts.
    private static string[] EveryOperation() =>
        typeof(Operations)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetValue(null)!)
            .ToArray();

    // ---- viewer = read-only everywhere ---------------------------------------

    [Theory]
    [InlineData(Operations.TenantRead)]
    [InlineData(Operations.UserRead)]
    public void viewer_may_read(string op) =>
        Assert.True(AuthorizationMatrix.Allows("viewer", op), $"viewer must read: {op}");

    [Theory]
    [InlineData(Operations.UserCreate)]
    [InlineData(Operations.UserDelete)]
    [InlineData(Operations.UserRoleSet)]
    public void viewer_may_not_write_others(string op) =>
        Assert.False(AuthorizationMatrix.Allows("viewer", op), $"viewers are read-only: {op}");

    // ---- tenant_admin = the tenant's management role -------------------------

    [Theory]
    [InlineData(Operations.TenantRead)]
    [InlineData(Operations.UserRead)]
    [InlineData(Operations.UserCreate)]
    [InlineData(Operations.UserDelete)]
    [InlineData(Operations.UserRoleSet)]
    [InlineData(Operations.UserLocaleSetOthers)]
    public void tenant_admin_reaches_the_management_ops(string op) =>
        Assert.True(AuthorizationMatrix.Allows("tenant_admin", op), op);

    // ---- T3.5: the rows are DISJOINT — no role can hold two realms -----------

    [Fact]
    public void the_tenant_rows_and_the_platform_row_are_disjoint()
    {
        foreach (var op in EveryOperation())
        {
            Assert.False(
                AuthorizationMatrix.Allows("viewer", op) && AuthorizationMatrix.Allows("platform_admin", op),
                $"viewer ∩ platform_admin must be empty, but both hold '{op}'");
            Assert.False(
                AuthorizationMatrix.Allows("tenant_admin", op) && AuthorizationMatrix.Allows("platform_admin", op),
                $"tenant_admin ∩ platform_admin must be empty, but both hold '{op}'");
        }
    }

    // ---- T3.8: the platform row is EXACTLY the audited lane's declared family --
    // Nothing tenant-shaped remains, so the crossing cannot be inherited by
    // holding the platform role. The set is a pin, so it grows ONE slice at a
    // time, spell it out: S4a's two `.all` ops, S4b's three, S5a's four admins'
    // ops (declared together, bodies split S5a/S5b) — an op that appears without a
    // slice touching this line is drift, not progress.

    [Fact]
    public void the_platform_row_is_exactly_the_audited_lane()
    {
        HashSet<string> audited =
        [
            Operations.TenantList, Operations.TenantDisable,
            Operations.TenantEnable, Operations.FeedbackRead,
            Operations.UserListAll, Operations.UserCreateAll,   // S4a
            Operations.UserRoleSetAll, Operations.UserLocaleSetAll, Operations.UserDeleteAll, // S4b
            Operations.PlatformAdminList, Operations.PlatformAdminCreate,
            Operations.PlatformAdminUpdate, Operations.PlatformAdminDelete,   // S5a
        ];

        foreach (var op in EveryOperation())
            Assert.Equal(audited.Contains(op), AuthorizationMatrix.Allows("platform_admin", op));
    }

    // ---- unknown roles deny hard (fail-shut by default, like the walls) ------

    [Theory]
    [InlineData("guest")]
    [InlineData("")]
    [InlineData("admin")]           // not a real role code; the right code is impersonator bait
    public void unknown_roles_deny_everything(string role) =>
        Assert.False(AuthorizationMatrix.Allows(role, Operations.TenantRead));

    // ---- the ONE helper: PermissionMatrix.Assert (07 §5 layer 2) -------------

    private static CallerContext Acting(string role, Guid tenantId) =>
        new(Guid.NewGuid(), tenantId, [role]);

    private static PlatformCaller Staff(params string[] roles) =>
        new(Guid.NewGuid(), roles);

    [Fact]
    public void assert_passes_when_role_and_tenant_align()
    {
        var tenantId = Guid.NewGuid();
        string? error = PermissionMatrix.Assert(Acting("tenant_admin", tenantId),
            Operations.UserDelete, targetTenantId: tenantId);
        Assert.Null(error);
    }

    [Fact]
    public void assert_denies_the_role_gap_before_the_tenant_gap()
    {
        var tenantId = Guid.NewGuid();
        // verb check BEFORE anything else (spec-02 law): wrong role → Forbidden
        string? error = PermissionMatrix.Assert(Acting("viewer", tenantId),
            Operations.UserDelete, targetTenantId: tenantId);
        Assert.Equal(IdentityErrors.Forbidden, error);
    }

    [Fact]
    public void assert_denies_cross_tenant_target()
    {
        string? error = PermissionMatrix.Assert(Acting("tenant_admin", Guid.NewGuid()),
            Operations.UserDelete, targetTenantId: Guid.NewGuid());
        Assert.Equal(IdentityErrors.CrossTenantTarget, error);
    }

    // ---- T3.6: one account, one role — a two-role caller is refused ----------

    [Fact]
    public void assert_refuses_a_caller_with_two_roles()
    {
        var tenantId = Guid.NewGuid();
        var two = new CallerContext(Guid.NewGuid(), tenantId, ["tenant_admin", "viewer"]);

        // even an op BOTH roles hold is refused: the refusal is the shape, not the verb
        Assert.Equal(IdentityErrors.Forbidden,
            PermissionMatrix.Assert(two, Operations.UserRead, tenantId));
    }

    // ---- T3.7: AssertPlatform has no tenant comparison and no exemptions -----

    [Fact]
    public void assert_platform_refuses_a_tenant_role_and_an_op_outside_the_row()
    {
        Assert.Equal(IdentityErrors.Forbidden,
            PermissionMatrix.AssertPlatform(Staff("tenant_admin"), Operations.TenantList));

        Assert.Equal(IdentityErrors.Forbidden,
            PermissionMatrix.AssertPlatform(Staff("platform_admin"), Operations.UserRead));

        Assert.Null(PermissionMatrix.AssertPlatform(
            Staff("platform_admin"), Operations.TenantList));
    }
}
