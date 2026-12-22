using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Javbuddy.Tests.TestSupport;

/// <summary>Runs <see cref="Action"/> once, right before the first bulk delete from one table: what another request does
/// between the code under test reading rows and deleting them.</summary>
public sealed class BeforeDeleteInterceptor(string table) : DbCommandInterceptor
{
    public Action? Action { get; set; }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        if (Action is { } action && command.CommandText.StartsWith($"DELETE FROM \"{table}\"", StringComparison.Ordinal))
        {
            Action = null;
            action();
        }
        return ValueTask.FromResult(result);
    }
}
