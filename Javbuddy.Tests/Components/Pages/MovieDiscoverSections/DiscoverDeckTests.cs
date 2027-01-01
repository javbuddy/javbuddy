using Javbuddy.Components.Pages.MovieDiscoverSections;
using Javbuddy.Models;
using Javbuddy.Services.MovieDiscovery;

namespace Javbuddy.Tests.Components.Pages.MovieDiscoverSections;

public class DiscoverDeckTests
{
    private static DiscoveredMovieCandidateView View(int id) =>
        new(new DiscoveredMovieCandidate { Id = id, Code = $"ABCD-{id:000}", Title = "Title", Studio = "Studio", SourceName = "Source" }, []);

    private static DiscoveredMovieCandidateView[] Views(params int[] ids) => [.. ids.Select(View)];

    private static DiscoverDeck Deck(params int[] ids)
    {
        var deck = new DiscoverDeck();
        deck.Load(Views(ids), keepCurrent: false);
        return deck;
    }

    private static int[] Ids(DiscoverDeck deck) => [.. deck.Top(int.MaxValue).Select(v => v.Candidate.Id)];

    [Theory]
    [InlineData(DeckMove.Add)]
    [InlineData(DeckMove.Dismiss)]
    [InlineData(DeckMove.Skip)]
    public void ADecision_IsHeldUntilTheNextMove(DeckMove next)
    {
        var deck = Deck(1, 2, 3);

        Assert.Null(deck.Move(DeckMove.Add));
        Assert.Equal((1, DeckMove.Add), (deck.Last!.Id, deck.Last.Move));

        var released = deck.Move(next);

        Assert.Equal((1, DeckMove.Add), (released!.Id, released.Move));
        Assert.Equal(3, deck.Current!.Candidate.Id);
    }

    [Theory]
    [InlineData(DeckMove.Add)]
    [InlineData(DeckMove.Dismiss)]
    [InlineData(DeckMove.Skip)]
    public void Undo_BringsTheCardBack_OneStepOnly(DeckMove move)
    {
        var deck = Deck(1, 2, 3);
        deck.Move(DeckMove.Dismiss);
        deck.Move(move);

        deck.Undo();
        deck.Undo();

        Assert.Equal([2, 3], Ids(deck));
        Assert.Null(deck.Last);
        Assert.Null(deck.Release());
        Assert.Equal((0, 1), (deck.Added.Count(), deck.DismissedCount));
    }

    [Fact]
    public void SkippedCards_ComeBackLast_InTheOrderSkipped_AlsoAfterAReload()
    {
        var deck = Deck(1, 2, 3, 4);

        deck.Move(DeckMove.Skip);
        deck.Move(DeckMove.Skip);
        Assert.Equal([3, 4, 1, 2], Ids(deck));
        Assert.Equal(4, deck.Left);

        deck.Load(Views(1, 2, 3, 4, 5), keepCurrent: false);
        Assert.Equal([3, 4, 5, 1, 2], Ids(deck));
        // Nothing to save about it.
        Assert.Null(deck.Release());
    }

    [Fact]
    public void SkippingTheOnlyCard_KeepsIt()
    {
        var deck = Deck(1);

        deck.Move(DeckMove.Skip);

        Assert.Equal([1], Ids(deck));
    }

    [Fact]
    public void AReload_LeavesDecidedCardsOut_AndKeepsTheCurrentOneInFront()
    {
        var deck = Deck(1, 2, 3);
        deck.Move(DeckMove.Dismiss);

        deck.Load(Views(9, 1, 3, 2), keepCurrent: true);
        Assert.Equal([2, 9, 3], Ids(deck));

        deck.Load(Views(9, 1, 3, 2), keepCurrent: false);
        Assert.Equal([9, 3, 2], Ids(deck));

        // Added or dismissed elsewhere meanwhile.
        deck.Load(Views(3, 2), keepCurrent: true);
        Assert.Equal([3, 2], Ids(deck));
    }

    [Fact]
    public void Release_GivesTheHeldDecisionUpOnce()
    {
        var deck = Deck(1);
        deck.Move(DeckMove.Add);

        Assert.Equal(1, deck.Release()!.Id);
        Assert.Null(deck.Release());
        Assert.Null(deck.Last);
        Assert.Null(deck.Current);
        Assert.Equal([1], deck.Added.Select(v => v.Candidate.Id));
    }

    [Fact]
    public void AForgottenDecision_ComesBackWithTheNextLoad()
    {
        var deck = Deck(1, 2);
        deck.Move(DeckMove.Add);

        deck.Forget(deck.Release()!);
        deck.Load(Views(1, 2), keepCurrent: true);

        Assert.Equal([2, 1], Ids(deck));
        Assert.False(deck.HasDecisions);
    }

    [Fact]
    public void AnEmptyDeck_HasNoMoves()
    {
        var deck = Deck();

        Assert.Null(deck.Move(DeckMove.Add));
        deck.Undo();

        Assert.Equal((0, false), (deck.Left, deck.HasDecisions));
    }
}
