namespace Nabd.IsolationSuite;

using Npgsql;
using Nabd.Assets;
using Nabd.SharedKernel;
using Xunit;

// P6 spec 01 S3 — the cancellation/timeout defect the 500 x 10 storm surfaced.
//
// When a history read is cancelled or its command times out, Npgsql can leave
// the transaction disposed. The old catch block called RollbackAsync(ct) and
// THAT exception became the request's outcome: 44 of 243 storm failures were
// `ObjectDisposedException: NpgsqlTransaction` answered as HTTP 500
// (docs/gate/2026-12-04-p6-s1-s2-storm.log).
//
// The fix keeps the first failure and lets cleanup fail silently. This fact
// drives a real PostgreSQL command timeout through the same tenant scope the
// reader uses, so the assertion is about Npgsql's actual behaviour, not a fake.
//
// P6 spec 11 S1: the helper moved to Nabd.SharedKernel.DbCleanup so the other
// 51 rollback sites (12 files) can share it. The two facts at the bottom pin the
// mask deterministically — raw rollback throws, the quiet helper does not —
// instead of relying on the storm to reproduce it.
public sealed class DbRollbackTests : IClassFixture<PostgresFixture>
{
    private readonly PostgresFixture pg;

    public DbRollbackTests(PostgresFixture pg) => this.pg = pg;

    [Fact]
    public async Task a_timed_out_read_rolls_back_without_masking_the_failure()
    {
        var (conn, tx) = await pg.Assets.OpenTenantScopeAsync(Guid.NewGuid());
        try
        {
            Exception? surfaced = null;

            await using (var cmd = new NpgsqlCommand("select pg_sleep(2)", conn, tx))
            {
                cmd.CommandTimeout = 1;
                try
                {
                    await cmd.ExecuteScalarAsync();
                }
                catch (Exception ex)
                {
                    surfaced = ex;
                    await DbCleanup.RollbackQuietlyAsync(tx);
                }
            }

            Assert.NotNull(surfaced);
            Assert.IsNotType<ObjectDisposedException>(surfaced);
        }
        finally
        {
            await conn.DisposeAsync();
        }
    }

    // The storm's exact shape, deterministic: a transaction the timeout already killed.
    // Raw rollback is what used to replace the read's failure (44 of 243 storm answers).
    [Fact]
    public async Task a_disposed_transaction_rolls_back_loudly_but_quietly()
    {
        var (conn, tx) = await pg.Assets.OpenTenantScopeAsync(Guid.NewGuid());
        try
        {
            await tx.DisposeAsync();

            var masked = await Record.ExceptionAsync(() => tx.RollbackAsync(CancellationToken.None));
            Assert.IsType<ObjectDisposedException>(masked);

            // the helper swallows it: nothing the caller can do, and the caller rethrows the original
            await DbCleanup.RollbackQuietlyAsync(tx);
        }
        finally
        {
            await conn.DisposeAsync();
        }
    }

    // The token is usually the reason the transaction died; passing it to cleanup
    // would make cleanup fail with the same cancellation it is cleaning up after.
    [Fact]
    public async Task an_already_cancelled_token_rolls_back_loudly_but_quietly()
    {
        var (conn, tx) = await pg.Assets.OpenTenantScopeAsync(Guid.NewGuid());
        try
        {
            using var cancelled = new CancellationTokenSource();
            await cancelled.CancelAsync();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => tx.RollbackAsync(cancelled.Token));

            await DbCleanup.RollbackQuietlyAsync(tx);
        }
        finally
        {
            await conn.DisposeAsync();
        }
    }
}
