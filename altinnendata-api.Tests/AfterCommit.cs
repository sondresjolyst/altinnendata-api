using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using altinnendata_api.Models;

namespace altinnendata_api.Tests;

/// <summary>
/// Runs <paramref name="change"/> once, right after the first commit of a context, the way a delete from another
/// request can land between a save and its read-back.
/// </summary>
public sealed class AfterCommit(Func<Task> change) : DbTransactionInterceptor
{
    private int _ran;

    public override void TransactionCommitted(DbTransaction transaction, TransactionEndEventData eventData)
    {
        if (Interlocked.Exchange(ref _ran, 1) == 0) change().GetAwaiter().GetResult();
    }

    public override async Task TransactionCommittedAsync(
        DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _ran, 1) == 0) await change();
    }

    /// <summary>A context on the database of <paramref name="existing"/> that runs <paramref name="change"/> after its first commit.</summary>
    public static ApplicationDbContext On(ApplicationDbContext existing, Func<Task> change) =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(existing.Database.GetConnectionString())
            .AddInterceptors(new AfterCommit(change))
            .Options);
}
