using Javbuddy.Data;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Actors;

/// <summary>What every edit of an actor shares, whichever service makes it.</summary>
internal static class ActorEdits
{
    /// <summary>Runs an edit again, from the start, when it lost to another one, so its own checks see what the other one
    /// saved: a name or alias taken meanwhile is reported as the duplicate it now is, and a renamed actor's movies are
    /// read again.</summary>
    public static async Task<ActorOperationResult> RunAsync(Func<Task<ActorOperationResult>> attempt)
    {
        try
        {
            return await MovieConcurrency.RetryAsync(attempt);
        }
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException || DbConstraintErrors.IsDuplicateKey(ex))
        {
            return ActorOperationResult.Fail("The actor or one of their movies was changed elsewhere in the meantime. Reload and try again.") with { IsConflict = true };
        }
    }
}
