using Javbuddy.Data;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Javbuddy.Tests.TestSupport;

/// <summary>Runs something between what the code under test read and its save, which is where another writer's save
/// loses an edit. It runs once, before the first save <c>when</c> accepts, and its own saves don't count.</summary>
public sealed class BeforeNextSave : SaveChangesInterceptor
{
    private Func<AppDbContext, bool>? when;
    private Func<Task>? action;

    public void Do(Func<Task> action, Func<AppDbContext, bool>? when = null)
    {
        this.action = action;
        this.when = when ?? (_ => true);
    }

    public bool Ran => action is null;

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        if (action is { } run && when!((AppDbContext)eventData.Context!))
        {
            action = null;
            await run();
        }
        return result;
    }
}
