using Javbuddy.Services.Actors;

namespace Javbuddy.Tests.TestSupport;

internal static class ActorServiceExtensions
{
    /// <summary>Saves all of <paramref name="model"/>, whatever the actor has now.</summary>
    internal static Task<ActorOperationResult> UpdateAsync(this IActorService actors, ActorUpdateModel model, CancellationToken ct = default) =>
        actors.UpdateAsync(model.Id, _ => model, ct);
}
