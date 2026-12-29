using Javbuddy.Services.Common;

namespace Javbuddy.Components.Shared;

/// <summary>The state behind a merge dialog's "Select Target" box (actors, tags): the search text, the candidates it
/// lists, and the picked one. The dialog renders it with markup of its own. A search is debounced, and only the latest
/// load applies its result.</summary>
/// <param name="hasSource">Whether the dialog has something to merge; without it a load does nothing.</param>
/// <param name="load">Looks the candidates up for the search text, which is empty when the dialog opens.</param>
/// <param name="preselect">Whether a candidate is a sure enough target to pick by itself: asked of the first one, when none is
/// picked yet.</param>
/// <param name="time">The clock the search's debounce runs on.</param>
public sealed class MergeCandidatePicker<TCandidate>(
    Func<bool> hasSource,
    Func<string, CancellationToken, Task<IReadOnlyList<TCandidate>>> load,
    Func<TCandidate, bool> preselect,
    TimeProvider time) : IDisposable where TCandidate : class
{
    private readonly Debouncer searchDebouncer = new(time);
    private bool isSearching;

    /// <summary>The search text.</summary>
    public string Query { get; private set; } = "";

    public IReadOnlyList<TCandidate> Candidates { get; private set; } = [];

    /// <summary>The picked target. It stays picked when a later search no longer lists it.</summary>
    public TCandidate? Selected { get; set; }

    /// <summary>Whether a load has finished since the last <see cref="Reset"/>.</summary>
    public bool Loaded { get; private set; }

    /// <summary>Whether to show slots in place of the list.</summary>
    public bool Pending => isSearching || !Loaded;

    /// <summary>The number of the latest load, for the dialog to tell whether another one has started since its own.</summary>
    public int Version { get; private set; }

    /// <summary>Starts over, for a dialog that opens or moves on to another source: no search text, candidates or pick.</summary>
    public void Reset()
    {
        searchDebouncer.Cancel();
        Query = "";
        Selected = null;
        Candidates = [];
        Loaded = false;
    }

    /// <summary>Loads the candidates for the current search text. A failure is the caller's to show.</summary>
    public async Task LoadAsync(CancellationToken ct = default)
    {
        if (!hasSource()) return;

        // A slower, older response must not overwrite a newer one: only the latest load applies its result.
        var version = ++Version;
        isSearching = true;
        try
        {
            var loaded = await load(Query, ct);
            if (version != Version) return;
            Candidates = loaded;
            if (Selected is null && Candidates.Count > 0 && preselect(Candidates[0]))
            {
                Selected = Candidates[0];
            }
        }
        finally
        {
            // Only the latest load owns the flags; a superseded one leaves them for its successor.
            if (version == Version)
            {
                isSearching = false;
                Loaded = true;
            }
        }
    }

    /// <summary>Takes the typed text and loads its candidates, debounced so a lookup doesn't run per keystroke.</summary>
    /// <param name="text">The search box's text.</param>
    /// <param name="logger">Where a failure is logged.</param>
    /// <param name="setError">The dialog's error slot, as <see cref="UiGuard.RunAsync"/> takes it; not called for a
    /// superseded search.</param>
    /// <param name="failureMessage">What failed, for the log and the error slot.</param>
    public async Task SearchAsync(string? text, ILogger logger, Action<string?> setError, string failureMessage)
    {
        Query = text ?? "";
        await searchDebouncer.RunAsync(ct => UiGuard.RunAsync(() => LoadAsync(ct), logger,
            e => { if (!ct.IsCancellationRequested) setError(e); }, failureMessage));
    }

    /// <summary>Shows the (empty) list instead of slots after opening failed before a load could start.</summary>
    public void StopWaiting() => Loaded = true;

    public void Dispose() => searchDebouncer.Dispose();
}
