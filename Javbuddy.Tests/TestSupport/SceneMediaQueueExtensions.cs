using System.Runtime.CompilerServices;
using Javbuddy.Services.SceneMedia;

namespace Javbuddy.Tests.TestSupport;

public static class SceneMediaQueueExtensions
{
    /// <summary>Raises <see cref="SceneMediaQueue.Generated"/> as the queue's worker does after each generated file; only
    /// the queue itself can raise its event, so this reads the event's field.</summary>
    public static void RaiseGenerated(this SceneMediaQueue queue, int movieId) => GeneratedField(queue)?.Invoke(movieId);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = nameof(SceneMediaQueue.Generated))]
    private static extern ref Action<int>? GeneratedField(SceneMediaQueue queue);
}
