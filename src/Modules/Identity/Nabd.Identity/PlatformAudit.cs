using Microsoft.Extensions.Logging;
using Nabd.Identity.Contracts;

namespace Nabd.Identity;

/// <summary>
/// P5 spec 09b S4: ONE shape for every platform crossing (plan/04 §10 — the audit IS the
/// shield; plan/07 §9 — no secrets in logs). Field names match <c>PlatformTenantAdmin.Audit</c>
/// so one grep finds every audited lane in the house. A staff actor has no tenant, so
/// <c>actor_tenant</c> prints <c>-</c>: an empty guid would be a lie.
/// </summary>
internal static class PlatformAudit
{
    internal static void Write(
        ILogger log, PlatformCaller acting, string action,
        Guid? targetTenantId, Guid? targetUserId, string outcome) =>
        log.LogInformation(
            "platform.audit actor={Actor} actor_tenant={ActorTenant} roles={Roles} action={Action} target_tenant={TargetTenant} target_user={TargetUser} outcome={Outcome}",
            acting.UserId, "-",
            string.Join('+', acting.RoleCodes),
            action,
            targetTenantId?.ToString() ?? "-",
            targetUserId?.ToString() ?? "-",
            outcome);
}
