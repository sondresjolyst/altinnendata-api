using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace altinnendata_api.Tests;

/// <summary>Runs <paramref name="change"/> once, right after the first query whose text contains <paramref name="text"/>.</summary>
public sealed class AfterQueryContaining(string text, Func<Task> change) : DbCommandInterceptor
{
    private int _ran;

    public override async ValueTask<DbDataReader> ReaderExecutedAsync(
        DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
    {
        if (command.CommandText.Contains(text, StringComparison.Ordinal) && Interlocked.Exchange(ref _ran, 1) == 0) await change();
        return result;
    }
}
