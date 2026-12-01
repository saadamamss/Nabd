namespace Nabd.Identity.Contracts;

public static class Operations
{
    public const string TenantRead = "tenant.read";
    public const string UserRead = "user.read";
    public const string UserCreate = "user.create";
    public const string UserDelete = "user.delete";
    public const string UserRoleSet = "user.role.set";
    public const string UserLocaleSetOthers = "user.locale.set.others";
    public const string DeviceRegister = "device.register";
    public const string DeviceRead = "device.read";
    // Spec 06 (FR-61): the fleet page — the ONLY new ops this spec adds,
    // and the matrix grants them to platform_admin alone.
    public const string TenantList = "tenant.list";
    public const string TenantDisable = "tenant.disable";
    public const string TenantEnable = "tenant.enable";
    // P2 spec 02 (FR-10): assets — viewer reads; tenant_admin manages. asset.read
    // goes into ALL THREE rows: the [Viewer] door admits every role, and
    // RouteWallTests fact 3 refuses an op the matrix doesn't cover for each admitted role.
    public const string AssetRead = "asset.read";
    public const string AssetCreate = "asset.create";
    public const string AssetUpdate = "asset.update";
    public const string AssetArchive = "asset.archive";
    // P2 spec 03: the credential lifecycle beyond registration (FR-12).
    public const string DeviceTokenReissue = "device.token.reissue";
    public const string DeviceRevoke = "device.revoke";
    public const string TemplateRead = "template.read";
    public const string RuleRead = "rule.read";       // P4 spec 03 (FR-30): viewer reads
    public const string RuleCreate = "rule.create";   // tenant_admin manages
    public const string RuleUpdate = "rule.update";
    public const string RuleDelete = "rule.delete";
    // P4 spec 05 (FR-32/FR-33): alerts — viewer reads + acknowledges; tenant_admin resolves.
    public const string AlertRead = "alert.read";
    public const string AlertAck = "alert.acknowledge";
    public const string AlertResolve = "alert.resolve";
    public const string TelegramManage = "telegram.manage";   // P4 spec 09 (FR-38): the user's own chat
    // P5 spec 06 (F6b): every authenticated role may send feedback — in ALL
    // three rows, because the [Viewer] door admits all three (RouteWallTests 3).
    public const string FeedbackSubmit = "feedback.submit";
    // P5 spec 06 (F6/F9): the owner's fleet-wide read — platform_admin alone.
    // The door is [PlatformAdmin], so only that row may carry it.
    public const string FeedbackRead = "feedback.read";
    // P5 spec 09b S4: the fleet-wide user manager's own ops. `.all` marks the
    // crossing explicitly — no tenant op ever gains this shape (T3.8). The surface
    // is complete as of S4b: five verbs, five ops, platform row only.
    public const string UserListAll = "user.list.all";
    public const string UserCreateAll = "user.create.all";
    public const string UserRoleSetAll = "user.role.set.all";
    public const string UserLocaleSetAll = "user.locale.set.all";
    public const string UserDeleteAll = "user.delete.all";
    // P5 spec 09b S5: the STAFF surface's own four. Declared together in S5a (the slice
    // table's "four ops"); S5a's bodies are list + invite, S5b's update + delete.
    public const string PlatformAdminList = "platform_admin.list";
    public const string PlatformAdminCreate = "platform_admin.create";
    public const string PlatformAdminUpdate = "platform_admin.update";
    public const string PlatformAdminDelete = "platform_admin.delete";
}


public static class AuthorizationMatrix
{
    private static readonly Dictionary<string, IReadOnlySet<string>> Rows = new()
    {
        // P5 spec 09b S3: the self doors are not role operations, so their two
        // constants are gone from every row. A viewer still reads; nothing else.
        ["viewer"] = new HashSet<string>
        {
            Operations.TenantRead, Operations.UserRead,
            Operations.DeviceRead, Operations.AssetRead, Operations.TemplateRead,
            Operations.RuleRead,
            Operations.AlertRead, Operations.AlertAck, Operations.TelegramManage,
            Operations.FeedbackSubmit
        },

        ["tenant_admin"] = new HashSet<string>
        {
            Operations.TenantRead,Operations.UserRead,
            Operations.UserCreate, Operations.UserDelete,
            Operations.UserRoleSet, Operations.UserLocaleSetOthers,
            Operations.DeviceRegister, Operations.DeviceRead,
            Operations.DeviceTokenReissue, Operations.DeviceRevoke,
            Operations.AssetRead, Operations.AssetCreate,
            Operations.AssetUpdate, Operations.AssetArchive,Operations.TemplateRead,
            Operations.RuleRead, Operations.RuleCreate,
            Operations.RuleUpdate, Operations.RuleDelete,
            Operations.AlertRead, Operations.AlertAck, Operations.AlertResolve,
            Operations.TelegramManage, Operations.FeedbackSubmit
        },
        // P5 spec 09b S3: exactly what the audited platform lane asserts. Every
        // asset/rule/alert/device/telegram/user/feedback-submit op left this row —
        // the crossing cannot be inherited by holding the platform role (T3.8).
        ["platform_admin"] = new HashSet<string>
        {
            Operations.TenantList, Operations.TenantDisable, Operations.TenantEnable,
            Operations.FeedbackRead,
            Operations.UserListAll, Operations.UserCreateAll,
            Operations.UserRoleSetAll, Operations.UserLocaleSetAll, Operations.UserDeleteAll,
            Operations.PlatformAdminList, Operations.PlatformAdminCreate,
            Operations.PlatformAdminUpdate, Operations.PlatformAdminDelete,   // S5a
        },
    };

    public static bool Allows(string roleCode, string operation) =>
        Rows.TryGetValue(roleCode, out var ops) && ops.Contains(operation);
}

public static class PermissionMatrix
{
    /// <summary>
    /// Layer 2 for a TENANT caller (spec 09b S3). One account, one role — no first-match,
    /// no platform exemption: there is no platform role in a tenant caller to exempt.
    /// </summary>
    public static string? Assert(CallerContext acting, string operation, Guid targetTenantId)
    {
        if (acting.RoleCodes.Count != 1) return IdentityErrors.Forbidden;   // I1: one account, one role
        var role = acting.RoleCodes[0];
        if (!AuthorizationMatrix.Allows(role, operation)) return IdentityErrors.Forbidden;
        if (acting.TenantId != targetTenantId) return IdentityErrors.CrossTenantTarget;
        return null;
    }

    /// <summary>
    /// Layer 2 for the audited PLATFORM lane — no tenant comparison exists, because
    /// a staff caller has no tenant (spec 09b S3).
    /// </summary>
    public static string? AssertPlatform(PlatformCaller acting, string operation)
    {
        if (acting.RoleCodes.Count != 1 || acting.RoleCodes[0] != "platform_admin")
            return IdentityErrors.Forbidden;
        return AuthorizationMatrix.Allows("platform_admin", operation)
            ? null : IdentityErrors.Forbidden;
    }
}