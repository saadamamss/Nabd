using System.Data.Common;

namespace Nabd.SharedKernel;

/// <summary>
/// P6 spec 11 (from P6 spec 01 S3): cleanup must never become the error.
///
/// A read that is cancelled or times out can leave its transaction unusable. A second
/// exception from the rollback then masks the real failure — during the 500 x 10 storm it
/// surfaced as <c>ObjectDisposedException: NpgsqlTransaction</c> and the history door
/// answered 500 (44 of 243 failures, <c>docs/gate/2026-12-04-p6-s1-s2-storm.log</c>).
///
/// Two rules, both measured:
/// 1. the rollback runs with <see cref="CancellationToken.None"/>. The caller's token is
///    usually the reason the transaction died; passing it would let cleanup fail with the
///    same cancellation it is supposed to clean up after.
/// 2. every exception it raises is swallowed. The caller rethrows the original, and a
///    deliberate 422 mapping must not become a 500 because the rollback threw.
///
/// Lives in SharedKernel because that is the only assembly every room may reference
/// (03 §4 rule 1, enforced by Nabd.ArchTests); the <see cref="DbTransaction"/> parameter
/// keeps Npgsql out of this assembly.
/// </summary>
public static class DbCleanup
{
    public static async Task RollbackQuietlyAsync(DbTransaction? tx)
    {
        if (tx is null) return;
        try
        {
            await tx.RollbackAsync(CancellationToken.None);
        }
        catch
        {
            // The connection is already broken/disposed. Nothing to add.
        }
    }
}
