using Javbuddy.Services.MovieDiscovery;

namespace Javbuddy.Components.Pages.MovieDiscoverSections;

public enum DeckMove { Add, Dismiss, Skip }

/// <summary>A release and what the user did with it.</summary>
public sealed record DeckStep(DiscoveredMovieCandidateView View, DeckMove Move)
{
    public int Id => View.Candidate.Id;
}

/// <summary>Discover's swipe view: the releases still to decide on, one at a time. The last decision is held back until the
/// next move or until the user leaves, so undoing it never has to take a movie out of the library again. Saving what is
/// released is the page's job.</summary>
public sealed class DiscoverDeck
{
    private readonly List<DiscoveredMovieCandidateView> cards = [];
    private readonly List<DeckStep> decisions = [];
    // The skipped ones, in the order they come back in.
    private readonly List<int> skipped = [];

    public DiscoveredMovieCandidateView? Current => cards.Count > 0 ? cards[0] : null;

    public int Left => cards.Count;

    /// <summary>What <see cref="Undo"/> would take back; null when there is nothing to.</summary>
    public DeckStep? Last { get; private set; }

    /// <summary>The releases added since the page was opened, in that order, with one that is still held.</summary>
    public IEnumerable<DiscoveredMovieCandidateView> Added => decisions.Where(d => d.Move == DeckMove.Add).Select(d => d.View);

    public int DismissedCount => decisions.Count(d => d.Move == DeckMove.Dismiss);

    public bool HasDecisions => decisions.Count > 0;

    /// <summary>The current release and the ones after it.</summary>
    public IReadOnlyList<DiscoveredMovieCandidateView> Top(int count) => cards.Take(count).ToList();

    /// <summary>Replaces the cards with <paramref name="views"/>, in that order, without those already decided on and with
    /// the skipped ones last.</summary>
    /// <param name="views">The releases the filters leave, sorted.</param>
    /// <param name="keepCurrent">Leaves the card being looked at in front, for a reload the user didn't ask for.</param>
    public void Load(IReadOnlyList<DiscoveredMovieCandidateView> views, bool keepCurrent)
    {
        var currentId = keepCurrent ? Current?.Candidate.Id : null;
        var decided = decisions.Select(d => d.Id).ToHashSet();
        var ordered = views
            .Where(v => !decided.Contains(v.Candidate.Id))
            .OrderBy(v => v.Candidate.Id == currentId ? -1 : skipped.IndexOf(v.Candidate.Id) + 1)
            .ToList();
        cards.Clear();
        cards.AddRange(ordered);
    }

    /// <summary>Moves on from the current card.</summary>
    /// <returns>The decision held until now, to be saved.</returns>
    public DeckStep? Move(DeckMove move)
    {
        if (Current is not { } card) return null;

        var released = Release();
        cards.RemoveAt(0);
        skipped.Remove(card.Candidate.Id);
        Last = new DeckStep(card, move);
        if (move == DeckMove.Skip)
        {
            skipped.Add(card.Candidate.Id);
            cards.Add(card);
        }
        else
        {
            decisions.Add(Last);
        }
        return released;
    }

    /// <summary>Takes the last move back: its card is the current one again. One step only.</summary>
    public void Undo()
    {
        if (Last is not { } last) return;

        decisions.Remove(last);
        skipped.Remove(last.Id);
        cards.RemoveAll(v => v.Candidate.Id == last.Id);
        cards.Insert(0, last.View);
        Last = null;
    }

    /// <summary>Gives up the held decision, to be saved; it can't be undone any more. Null when none is held.</summary>
    public DeckStep? Release()
    {
        if (Last is not { Move: not DeckMove.Skip } held) return null;
        Last = null;
        return held;
    }

    /// <summary>Forgets a decision that couldn't be saved, so the next <see cref="Load"/> brings its card back.</summary>
    public void Forget(DeckStep step) => decisions.Remove(step);
}
