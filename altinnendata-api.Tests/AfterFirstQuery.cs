using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace altinnendata_api.Tests;

/// <summary>
/// Runs <paramref name="change"/> once, right after the first query of a context has run and before the next one,
/// the way a save from another request can land in the middle of a read.
/// </summary>
public sealed class AfterFirstQuery(Func<Task> change) : DbCommandInterceptor
{
    private int _ran;

    public override DbDataReader ReaderExecuted(DbCommand command, CommandExecutedEventData eventData, DbDataReader result)
    {
        if (Interlocked.Exchange(ref _ran, 1) == 0) change().GetAwaiter().GetResult();
        return result;
    }

    public override async ValueTask<DbDataReader> ReaderExecutedAsync(
        DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _ran, 1) == 0) await change();
        return result;
    }
}
