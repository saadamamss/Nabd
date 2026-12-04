namespace Nabd.IsolationSuite;

using Npgsql;
using Nabd.Assets;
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
                    await AssetsDb.RollbackQuietlyAsync(tx);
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
}
