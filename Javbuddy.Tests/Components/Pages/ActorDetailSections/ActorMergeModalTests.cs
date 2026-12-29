using Bunit;
using Javbuddy.Components.Pages.ActorDetailSections;
using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Tests.TestSupport;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Javbuddy.Tests.Components.Pages.ActorDetailSections;

public class ActorMergeModalTests : BunitContext
{
    public ActorMergeModalTests()
    {
        JSInterop.AllowModalShell();
        Services.AddSingleton(TimeProvider.System);
    }

    [Fact]
    public void Modal_WhenShowFalse_RendersNothing()
    {
        var actorService = Substitute.For<IActorService>();
        var mergeService = Substitute.For<IActorMergeService>();
        Services.AddSingleton(actorService);
        Services.AddSingleton(mergeService);

        var source = new Actor { Id = 1, FirstName = "Yua", LastName = "Mikami" };
        var cut = Render<ActorMergeModal>(p => p
            .Add(x => x.Show, false)
            .Add(x => x.SourceActor, source));

        Assert.Empty(cut.FindAll(".modal-shell-backdrop"));
    }

    [Fact]
    public void Modal_WhenShowTrue_RendersSourceAndCandidates()
    {
        var actorService = Substitute.For<IActorService>();
        var mergeService = Substitute.For<IActorMergeService>();
        var candidates = new List<ActorMergeCandidate>
        {
            new(2, "Mikami Yua", "三上悠亜", "みかみ ゆあ", 5, false, true, true),
            new(3, "Yui Hatano", "波多野結衣", null, 12, true, false, false)
        };
        mergeService.GetMergeCandidatesAsync(1, Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(candidates);
        Services.AddSingleton(actorService);
        Services.AddSingleton(mergeService);

        var source = new Actor { Id = 1, FirstName = "Yua", LastName = "Mikami" };
        var cut = Render<ActorMergeModal>(p => p
            .Add(x => x.Show, true)
            .Add(x => x.SourceActor, source));

        // Source card shows actor display name
        var sourceCard = cut.Find(".source-card");
        Assert.Contains("Mikami Yua", sourceCard.TextContent);

        // First candidate is suggested, so it auto-selects as the target
        var targetCard = cut.Find(".target-card");
        Assert.Contains("Mikami Yua", targetCard.TextContent);

        // Candidate items are rendered
        var candidateItems = cut.FindAll(".candidate-item");
        Assert.Equal(2, candidateItems.Count);
        Assert.Contains("Suggested", candidateItems[0].TextContent);

        // Merge button is enabled with target name
        var mergeBtn = cut.Find(".btn-danger");
        Assert.False(mergeBtn.HasAttribute("disabled"));
        Assert.Contains("Merge into Mikami Yua", mergeBtn.TextContent);
    }

    [Fact]
    public async Task Modal_PreselectsNobody_WhenTheSuggestedActorOnlySharesOneName()
    {
        var mergeService = Substitute.For<IActorMergeService>();
        mergeService.GetMergeCandidatesAsync(1, Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns([new ActorMergeCandidate(2, "Zaizen Yua", null, null, 30, false, IsSuggested: true, IsFullNameMatch: false)]);
        Services.AddSingleton(Substitute.For<IActorService>());
        Services.AddSingleton(mergeService);

        var cut = Render<ActorMergeModal>(p => p
            .Add(x => x.Show, true)
            .Add(x => x.SourceActor, new Actor { Id = 1, FirstName = "Yua", LastName = "Mikami" }));

        // Still marked, but the user has to pick.
        Assert.Contains("Suggested", cut.Find(".candidate-item").TextContent);
        Assert.Equal("false", cut.Find(".candidate-item").GetAttribute("aria-pressed"));
        Assert.Contains("Select an actor", cut.Find(".target-card-placeholder").TextContent);
        Assert.True(cut.Find(".modal-shell-footer .btn-danger").HasAttribute("disabled"));

        await cut.InvokeAsync(() => cut.Find(".candidate-item").Click());

        Assert.False(cut.Find(".modal-shell-footer .btn-danger").HasAttribute("disabled"));
        Assert.Contains("Merge into Zaizen Yua", cut.Find(".modal-shell-footer .btn-danger").TextContent);
    }

    [Fact]
    public async Task SelectingCandidate_UpdatesTargetAndPreview()
    {
        var actorService = Substitute.For<IActorService>();
        var mergeService = Substitute.For<IActorMergeService>();
        var candidates = new List<ActorMergeCandidate>
        {
            new(2, "Target One", null, null, 1, false, false, false),
            new(3, "Target Two", null, null, 8, false, false, false)
        };
        mergeService.GetMergeCandidatesAsync(1, Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(candidates);
        Services.AddSingleton(actorService);
        Services.AddSingleton(mergeService);

        var source = new Actor { Id = 1, FirstName = "Source", LastName = "Actor" };
        var cut = Render<ActorMergeModal>(p => p
            .Add(x => x.Show, true)
            .Add(x => x.SourceActor, source));

        // Click second candidate
        var items = cut.FindAll("button[type=button].candidate-item");
        await cut.InvokeAsync(() => items[1].Click());
        Assert.Equal(["false", "true"], cut.FindAll(".candidate-item").Select(c => c.GetAttribute("aria-pressed")));

        // Target card now shows Target Two
        var targetCard = cut.Find(".target-card");
        Assert.Contains("Target Two", targetCard.TextContent);

        var preview = cut.Find(".merge-preview-summary");
        Assert.Contains("Target Two", preview.TextContent);
    }

    [Fact]
    public async Task ConfirmMerge_CallsActorService_AndInvokesCallback()
    {
        var actorService = Substitute.For<IActorService>();
        var mergeService = Substitute.For<IActorMergeService>();
        var targetActor = new Actor { Id = 2, FirstName = "Canonical", LastName = "Target" };
        var candidates = new List<ActorMergeCandidate>
        {
            new(2, "Target Canonical", null, null, 3, false, true, true)
        };
        mergeService.GetMergeCandidatesAsync(1, Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(candidates);
        mergeService.MergeAsync(1, 2, Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(ActorOperationResult.Ok(targetActor));
        Services.AddSingleton(actorService);
        Services.AddSingleton(mergeService);

        Actor? mergedResult = null;
        var source = new Actor { Id = 1, FirstName = "Duplicate", LastName = "Actor" };
        var cut = Render<ActorMergeModal>(p => p
            .Add(x => x.Show, true)
            .Add(x => x.SourceActor, source)
            .Add(x => x.OnMerged, (Actor a) => mergedResult = a));

        var mergeBtn = cut.Find(".btn-danger");
        await cut.InvokeAsync(() => mergeBtn.Click());

        await mergeService.Received(1).MergeAsync(1, 2, true, Arg.Any<CancellationToken>());
        Assert.NotNull(mergedResult);
        Assert.Equal(2, mergedResult.Id);
    }

    [Fact]
    public void Modal_WhenActorsHaveImages_RendersImgTags()
    {
        var actorService = Substitute.For<IActorService>();
        var mergeService = Substitute.For<IActorMergeService>();
        var candidates = new List<ActorMergeCandidate>
        {
            new(2, "Target Imaged", null, null, 5, true, true, true),
            new(3, "Target NoImage", null, null, 2, false, false, false)
        };
        mergeService.GetMergeCandidatesAsync(1, Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(candidates);
        Services.AddSingleton(actorService);
        Services.AddSingleton(mergeService);

        var source = new Actor { Id = 1, FirstName = "Source", LastName = "Imaged" };
        var cut = Render<ActorMergeModal>(p => p
            .Add(x => x.Show, true)
            .Add(x => x.SourceActor, source)
            .Add(x => x.SourceHasImage, true));

        // Source card renders <img> with thumb URL
        var sourceCard = cut.Find(".source-card");
        var sourceImg = sourceCard.QuerySelector("img");
        Assert.NotNull(sourceImg);
        Assert.Equal("/actor-image/1/thumb", sourceImg.GetAttribute("src"));

        // Target card auto-selected suggested candidate with image
        var targetCard = cut.Find(".target-card");
        var targetImg = targetCard.QuerySelector("img");
        Assert.NotNull(targetImg);
        Assert.Equal("/actor-image/2/thumb", targetImg.GetAttribute("src"));

        // First candidate has img, second candidate has initials
        var items = cut.FindAll(".candidate-item");
        Assert.NotNull(items[0].QuerySelector("img"));
        Assert.Equal("/actor-image/2/thumb", items[0].QuerySelector("img")!.GetAttribute("src"));
        Assert.Null(items[1].QuerySelector("img"));
        Assert.Contains("TN", items[1].QuerySelector(".candidate-avatar")!.TextContent);
    }

    [Fact]
    public async Task MergeModal_WhenUpdateNfoUnticked_PassesFalseToMergeAsync()
    {
        var actorService = Substitute.For<IActorService>();
        var mergeService = Substitute.For<IActorMergeService>();
        var targetActor = new Actor { Id = 2, FirstName = "Canonical", LastName = "Target" };
        var candidates = new List<ActorMergeCandidate>
        {
            new(2, "Target Canonical", null, null, 3, false, true, true)
        };
        mergeService.GetMergeCandidatesAsync(1, Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(candidates);
        mergeService.MergeAsync(1, 2, Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(ActorOperationResult.Ok(targetActor));
        Services.AddSingleton(actorService);
        Services.AddSingleton(mergeService);

        var source = new Actor { Id = 1, FirstName = "Duplicate", LastName = "Actor" };
        var cut = Render<ActorMergeModal>(p => p
            .Add(x => x.Show, true)
            .Add(x => x.SourceActor, source));

        var checkbox = cut.Find("#updateNfoCheckbox");
        await cut.InvokeAsync(() => checkbox.Change(false));

        var mergeBtn = cut.Find(".btn-danger");
        await cut.InvokeAsync(() => mergeBtn.Click());

        await mergeService.Received(1).MergeAsync(1, 2, false, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task TypingQuickly_SearchesOnceWithTheFinalText()
    {
        var time = new SignalingFakeTimeProvider();
        Services.AddSingleton<TimeProvider>(time);
        var actorService = Substitute.For<IActorService>();
        var mergeService = Substitute.For<IActorMergeService>();
        mergeService.GetMergeCandidatesAsync(1, Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new List<ActorMergeCandidate> { new(2, "Mikami Yua", null, null, 5, false, false, false) });
        Services.AddSingleton(actorService);
        Services.AddSingleton(mergeService);

        var cut = Render<ActorMergeModal>(p => p.Add(x => x.Show, true).Add(x => x.SourceActor, new Actor { Id = 1, FirstName = "Yua", LastName = "Mikami" }));
        var input = cut.Find("input[type=text]");

        var typing = Task.WhenAll(input.InputAsync(new ChangeEventArgs { Value = "m" }),
            input.InputAsync(new ChangeEventArgs { Value = "mi" }),
            input.InputAsync(new ChangeEventArgs { Value = "mik" }));
        await time.PauseTypingAsync(keystrokes: 3);
        await typing;

        await mergeService.Received(1).GetMergeCandidatesAsync(1, "mik", Arg.Any<CancellationToken>());
        await mergeService.DidNotReceive().GetMergeCandidatesAsync(1, "m", Arg.Any<CancellationToken>());
        await mergeService.DidNotReceive().GetMergeCandidatesAsync(1, "mi", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SlowOlderResponse_DoesNotOverwriteANewerSearch()
    {
        var actorService = Substitute.For<IActorService>();
        var mergeService = Substitute.For<IActorMergeService>();
        var initial = new TaskCompletionSource<IReadOnlyList<ActorMergeCandidate>>();
        mergeService.GetMergeCandidatesAsync(1, "", Arg.Any<CancellationToken>()).Returns(initial.Task);
        mergeService.GetMergeCandidatesAsync(1, "new", Arg.Any<CancellationToken>())
            .Returns(new List<ActorMergeCandidate> { new(3, "Newer Result", null, null, 1, false, false, false) });
        Services.AddSingleton(actorService);
        Services.AddSingleton(mergeService);

        var cut = Render<ActorMergeModal>(p => p.Add(x => x.Show, true).Add(x => x.SourceActor, new Actor { Id = 1, FirstName = "Yua", LastName = "Mikami" }));
        await cut.Find("input[type=text]").InputAsync(new ChangeEventArgs { Value = "new" });
        Assert.Contains("Newer Result", cut.Find(".candidate-list").TextContent);

        initial.SetResult(new List<ActorMergeCandidate> { new(2, "Older Result", null, null, 1, false, false, false) });
        await cut.InvokeAsync(() => { });

        Assert.Contains("Newer Result", cut.Find(".candidate-list").TextContent);
        Assert.DoesNotContain("Older Result", cut.Find(".candidate-list").TextContent);
    }

    [Fact]
    public async Task SearchThatThrows_ClearsTheSearchingSpinner_AndShowsTheError()
    {
        var actorService = Substitute.For<IActorService>();
        var mergeService = Substitute.For<IActorMergeService>();
        mergeService.GetMergeCandidatesAsync(1, Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(
                Task.FromResult<IReadOnlyList<ActorMergeCandidate>>([]),
                Task.FromException<IReadOnlyList<ActorMergeCandidate>>(new InvalidOperationException("search failed")));
        Services.AddSingleton(actorService);
        Services.AddSingleton(mergeService);
        var cut = Render<ActorMergeModal>(p => p
            .Add(x => x.Show, true)
            .Add(x => x.SourceActor, new Actor { Id = 1, FirstName = "Yua", LastName = "Mikami" }));

        await cut.Find("input[type=text]").InputAsync(new ChangeEventArgs { Value = "yui" });

        Assert.DoesNotContain("Loading", cut.Find(".candidate-list").TextContent);
        Assert.Equal("Could not search the actors: search failed", cut.Find(".alert-danger").TextContent);
        Assert.Contains("No candidate actors found.", cut.Find(".candidate-list").TextContent);
    }

    [Fact]
    public async Task MergeModal_ForAnUnidentifiedPerformer_ClaimsNoAlias_OffersNoNfoUpdate_AndNeverAsksForOne()
    {
        var actorService = Substitute.For<IActorService>();
        var mergeService = Substitute.For<IActorMergeService>();
        mergeService.GetMergeCandidatesAsync(1, Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns([new ActorMergeCandidate(2, "Target Canonical", null, null, 3, false, true, true)]);
        mergeService.MergeAsync(1, 2, Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(ActorOperationResult.Ok(new Actor { Id = 2, FirstName = "Canonical", LastName = "Target" }));
        Services.AddSingleton(actorService);
        Services.AddSingleton(mergeService);
        var source = new Actor { Id = 1, FirstName = "Redhead", LastName = "ABC-123", PlaceholderMovieId = 5 };
        var cut = Render<ActorMergeModal>(p => p
            .Add(x => x.Show, true)
            .Add(x => x.SourceActor, source));

        Assert.DoesNotContain("registered as an alias", cut.Markup);
        Assert.DoesNotContain("saved as an alias", cut.Markup);
        Assert.Contains("not kept as an alias", cut.Markup);
        Assert.Empty(cut.FindAll("#updateNfoCheckbox"));
        Assert.Contains("Identify", cut.Find(".btn-danger").TextContent);

        await cut.InvokeAsync(() => cut.Find(".btn-danger").Click());

        await mergeService.Received(1).MergeAsync(1, 2, false, Arg.Any<CancellationToken>());
    }

    [Fact]
    public void UntilTheCandidatesLoad_ShowsSlotRows_NotTheEmptyMessageOrAPickPrompt()
    {
        var actorService = Substitute.For<IActorService>();
        var mergeService = Substitute.For<IActorMergeService>();
        // Both loads pending: the source image check runs before the candidate query, and the list must already
        // read as loading during it.
        var image = new TaskCompletionSource<bool>();
        var pending = new TaskCompletionSource<IReadOnlyList<ActorMergeCandidate>>();
        actorService.HasImageAsync(1, Arg.Any<CancellationToken>()).Returns(image.Task);
        mergeService.GetMergeCandidatesAsync(1, Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(pending.Task);
        Services.AddSingleton(actorService);
        Services.AddSingleton(mergeService);

        var cut = Render<ActorMergeModal>(p => p
            .Add(x => x.Show, true)
            .Add(x => x.SourceActor, new Actor { Id = 1, FirstName = "Yua", LastName = "Mikami" }));

        Assert.Contains("Mikami Yua", cut.Find(".source-card").TextContent);
        Assert.NotNull(cut.Find(".source-card .skeleton-circle"));
        Assert.Equal(5, cut.FindAll(".candidate-item-skeleton").Count);
        Assert.NotNull(cut.Find(".target-card-loading .skeleton"));
        Assert.DoesNotContain("No candidate actors found.", cut.Markup);
        Assert.DoesNotContain("Select an actor from the list below", cut.Markup);
        Assert.True(cut.Find(".btn-danger").HasAttribute("disabled"));

        image.SetResult(false);
        Assert.Equal(5, cut.FindAll(".candidate-item-skeleton").Count);
        Assert.DoesNotContain("No candidate actors found.", cut.Markup);

        pending.SetResult([new ActorMergeCandidate(2, "Mikami Yua", null, null, 5, false, true, true)]);

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".candidate-item")));
        Assert.Contains("MY", cut.Find(".source-card .actor-card-avatar").TextContent);
        Assert.Empty(cut.FindAll(".skeleton"));
        Assert.Contains("Mikami Yua", cut.Find(".target-card").TextContent);
        Assert.False(cut.Find(".btn-danger").HasAttribute("disabled"));
    }

    [Fact]
    public async Task MergeThatThrows_ShowsTheError_AndLeavesTheMergeButtonUsable()
    {
        var mergeService = Substitute.For<IActorMergeService>();
        mergeService.GetMergeCandidatesAsync(1, Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns([new ActorMergeCandidate(2, "Target Canonical", null, null, 3, false, true, true)]);
        mergeService.MergeAsync(1, 2, Arg.Any<bool>(), Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("database is locked"));
        Services.AddSingleton(Substitute.For<IActorService>());
        Services.AddSingleton(mergeService);
        var merged = false;
        var cut = Render<ActorMergeModal>(p => p
            .Add(x => x.Show, true)
            .Add(x => x.SourceActor, new Actor { Id = 1, FirstName = "Duplicate", LastName = "Actor" })
            .Add(x => x.OnMerged, (Actor _) => merged = true));

        await cut.Find(".btn-danger").ClickAsync();

        Assert.Equal("Could not merge the actor: database is locked", cut.Find(".alert-danger").TextContent);
        Assert.False(cut.Find(".btn-danger").HasAttribute("disabled"));
        Assert.False(merged);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OpeningThatThrows_ShowsTheError_WithoutEndlessSlots_AndASearchLoadsTheList(bool imageLookupFails)
    {
        var actorService = Substitute.For<IActorService>();
        if (imageLookupFails) actorService.HasImageAsync(1, Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("database is locked"));
        var mergeService = Substitute.For<IActorMergeService>();
        mergeService.GetMergeCandidatesAsync(1, "", Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("database is locked"));
        mergeService.GetMergeCandidatesAsync(1, "yui", Arg.Any<CancellationToken>()).Returns([new ActorMergeCandidate(2, "Yui Hatano", null, null, 3, false, false, false)]);
        Services.AddSingleton(actorService);
        Services.AddSingleton(mergeService);

        var cut = Render<ActorMergeModal>(p => p
            .Add(x => x.Show, true)
            .Add(x => x.SourceActor, new Actor { Id = 1, FirstName = "Yua", LastName = "Mikami" }));

        Assert.Equal("Could not load the actors: database is locked", cut.Find(".alert-danger").TextContent);
        Assert.Empty(cut.FindAll(".skeleton"));

        await cut.Find("input[type=text]").InputAsync("yui");
        Assert.Empty(cut.FindAll(".alert-danger"));
        Assert.Contains("Yui Hatano", cut.Find(".candidate-list").TextContent);
    }

    [Fact]
    public async Task OpeningLoadThatFailsAfterASearchAnswered_LeavesItsResultsWithoutAnError()
    {
        var opening = new TaskCompletionSource<IReadOnlyList<ActorMergeCandidate>>();
        var mergeService = Substitute.For<IActorMergeService>();
        mergeService.GetMergeCandidatesAsync(1, "", Arg.Any<CancellationToken>()).Returns(opening.Task);
        mergeService.GetMergeCandidatesAsync(1, "yui", Arg.Any<CancellationToken>()).Returns([new ActorMergeCandidate(2, "Yui Hatano", null, null, 3, false, false, false)]);
        Services.AddSingleton(Substitute.For<IActorService>());
        Services.AddSingleton(mergeService);
        var cut = Render<ActorMergeModal>(p => p.Add(x => x.Show, true).Add(x => x.SourceActor, new Actor { Id = 1, FirstName = "Yua", LastName = "Mikami" }));
        await cut.Find("input[type=text]").InputAsync("yui");
        Assert.Contains("Yui Hatano", cut.Find(".candidate-list").TextContent);

        await cut.InvokeAsync(() => opening.SetException(new InvalidOperationException("database is locked")));

        Assert.Empty(cut.FindAll(".alert-danger"));
        Assert.Contains("Yui Hatano", cut.Find(".candidate-list").TextContent);
    }

    [Fact]
    public async Task ImageLookupThatFailsAfterASearchAnswered_ShowsTheInitials_AndNoError()
    {
        var image = new TaskCompletionSource<bool>();
        var actorService = Substitute.For<IActorService>();
        actorService.HasImageAsync(1, Arg.Any<CancellationToken>()).Returns(image.Task);
        var mergeService = Substitute.For<IActorMergeService>();
        mergeService.GetMergeCandidatesAsync(1, "yui", Arg.Any<CancellationToken>()).Returns([new ActorMergeCandidate(2, "Yui Hatano", null, null, 3, false, false, false)]);
        Services.AddSingleton(actorService);
        Services.AddSingleton(mergeService);
        var cut = Render<ActorMergeModal>(p => p.Add(x => x.Show, true).Add(x => x.SourceActor, new Actor { Id = 1, FirstName = "Yua", LastName = "Mikami" }));
        await cut.Find("input[type=text]").InputAsync("yui");

        await cut.InvokeAsync(() => image.SetException(new InvalidOperationException("database is locked")));

        Assert.Empty(cut.FindAll(".alert-danger"));
        Assert.Empty(cut.FindAll(".skeleton"));
        Assert.Contains("Yui Hatano", cut.Find(".candidate-list").TextContent);
    }
}
