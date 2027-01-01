using System.Data;
using Microsoft.EntityFrameworkCore;
using altinnendata_api.Models;

namespace altinnendata_api.Infrastructure
{
    /// <summary>
    /// Runs a startup seed under a PostgreSQL advisory lock, so instances that start together take turns and each row
    /// is added once. The seed and the lock share one transaction, and the lock is released when it commits. On any
    /// other provider the seed runs without a lock. The same pattern as the AppKit role and legal page seeds.
    /// </summary>
    public static class SeedLock
    {
        public const long Key = 0x414C_5449_4E4E_0001;

        /// <summary>
        /// Runs <paramref name="work"/> in the execution strategy and in a transaction that holds the lock. The
        /// strategy may run it more than once.
        /// </summary>
        public static async Task RunAsync(ApplicationDbContext db, Func<CancellationToken, Task> work, CancellationToken ct)
        {
            if (!db.Database.IsNpgsql())
            {
                await work(ct);
                return;
            }

            await db.Database.CreateExecutionStrategy().ExecuteAsync(async token =>
            {
                db.ChangeTracker.Clear();
                await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, token);
                await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({Key})", token);
                await work(token);
                await transaction.CommitAsync(token);
            }, ct);
        }
    }
}
