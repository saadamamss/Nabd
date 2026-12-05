namespace Nabd.IsolationSuite;

using Npgsql;
using Nabd.Assets;
using Nabd.ApiHost.Errors;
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

    // P6 spec 12 S2 — measure the *real* Npgsql timeout shape before classifying it.
    // The assertion is "the classifier accepts what the driver actually throws", not a
    // hard-coded driver type: Npgsql 10 wraps the timeout today, a future version may not.
    [Fact]
    public async Task a_real_command_timeout_is_classified_as_an_upstream_timeout()
    {
        var surfaced = await RunTimedOutCommandAsync();

        Assert.True(UpstreamTimeouts.IsUpstreamTimeout(surfaced, default),
            $"the real timeout was not classified: {Describe(surfaced)}");
    }

    [Fact]
    public void a_wrapped_timeout_is_an_upstream_timeout() =>
        Assert.True(UpstreamTimeouts.IsUpstreamTimeout(
            new InvalidOperationException("outer", new TimeoutException("inner")), default));

    [Fact]
    public void a_plain_failure_is_not_an_upstream_timeout() =>
        Assert.False(UpstreamTimeouts.IsUpstreamTimeout(new InvalidOperationException("boom"), default));

    [Fact]
    public void a_caller_cancellation_is_not_an_upstream_timeout()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        Assert.False(UpstreamTimeouts.IsUpstreamTimeout(new TimeoutException("late"), cancelled.Token));
    }

    private async Task<Exception> RunTimedOutCommandAsync()
    {
        var (conn, tx) = await pg.Assets.OpenTenantScopeAsync(Guid.NewGuid());
        try
        {
            await using var cmd = new NpgsqlCommand("select pg_sleep(2)", conn, tx);
            cmd.CommandTimeout = 1;
            try
            {
                await cmd.ExecuteScalarAsync();
            }
            catch (Exception ex)
            {
                await DbCleanup.RollbackQuietlyAsync(tx);
                return ex;
            }

            throw new InvalidOperationException("the command did not time out — pg_sleep was not reached");
        }
        finally
        {
            await conn.DisposeAsync();
        }
    }

    private static string Describe(Exception ex)
    {
        var parts = new List<string>();
        for (var e = ex; e is not null; e = e.InnerException)
            parts.Add($"{e.GetType().FullName} (SqlState: {(e as PostgresException)?.SqlState ?? "-"})");
        return string.Join(" -> ", parts);
    }
}
