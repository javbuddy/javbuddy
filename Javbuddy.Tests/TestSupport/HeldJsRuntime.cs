using Microsoft.JSInterop;

namespace Javbuddy.Tests.TestSupport;

#pragma warning disable BL0016 // Answers the calls, makes none.

/// <summary>A browser whose answers to some calls are held back, for a component that is disposed while its scripts start.
/// Every import and binding returns a reference that throws an <see cref="ObjectDisposedException"/> once released, as the
/// real one does; bUnit's keeps answering. Any other answer is the type's default.</summary>
/// <param name="held">The functions held back, or the ends of imported modules' paths.</param>
internal sealed class HeldJsRuntime(params string[] held) : IJSRuntime
{
    /// <summary>The held answers by their names, to give one before the others.</summary>
    public IReadOnlyDictionary<string, TaskCompletionSource> Answers { get; } = held.ToDictionary(h => h, _ => new TaskCompletionSource());

    /// <summary>The functions called and modules imported, in order.</summary>
    public List<string> Calls { get; } = [];

    /// <summary>The functions called on a module or binding, by the path or function it came from, in order.</summary>
    public List<(string From, string Function)> ReferenceCalls { get; } = [];

    /// <summary>The references handed out that nobody has released.</summary>
    public HashSet<string> Unreleased { get; } = [];

    /// <summary>Answers every held call, those still to come too; run it on the component's dispatcher.</summary>
    public void Answer()
    {
        foreach (var answer in Answers.Values) answer.TrySetResult();
    }

    public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => AnswerAsync<TValue>(identifier, args);

    public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
        AnswerAsync<TValue>(identifier, args);

    private async ValueTask<TValue> AnswerAsync<TValue>(string identifier, object?[]? args)
    {
        var call = identifier == "import" ? (string)args![0]! : identifier;
        Calls.Add(call);
        foreach (var (name, answer) in Answers)
        {
            if (call.EndsWith(name, StringComparison.Ordinal)) await answer.Task;
        }
        if (typeof(TValue) != typeof(IJSObjectReference)) return default!;
        Unreleased.Add(call);
        return (TValue)(object)new Reference(this, call);
    }

    private sealed class Reference(HeldJsRuntime owner, string name) : IJSObjectReference
    {
        private bool released;

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
        {
            ObjectDisposedException.ThrowIf(released, this);
            owner.ReferenceCalls.Add((name, identifier));
            return owner.AnswerAsync<TValue>(identifier, args);
        }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            InvokeAsync<TValue>(identifier, args);

        public ValueTask DisposeAsync()
        {
            released = true;
            owner.Unreleased.Remove(name);
            return ValueTask.CompletedTask;
        }
    }
}
