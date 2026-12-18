using System.Data;
using Microsoft.EntityFrameworkCore;

namespace altinnendata_api.Infrastructure
{
    public static class SnapshotRead
    {
        /// <summary>
        /// Runs <paramref name="read"/> in a repeatable read transaction, so the queries it sends all see the same
        /// snapshot. In a transaction that is already open, or on a database without transactions, it runs as it is.
        /// </summary>
        public static async Task<T> ReadInSnapshotAsync<T>(this DbContext db, Func<Task<T>> read, CancellationToken ct)
        {
            if (!db.Database.IsRelational() || db.Database.CurrentTransaction != null)
                return await read();

            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
            var result = await read();
            await tx.CommitAsync(ct);
            return result;
        }
    }
}
