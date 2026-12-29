using Bunit;
using Javbuddy.Components.Pages.ActorDetailSections;
using Javbuddy.Components.Shared;
using Javbuddy.Services.Jellyfin;
using Javbuddy.Services.SceneMedia;
using Javbuddy.Services.Scenes;
using Javbuddy.Services.Trickplay;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Javbuddy.Tests.Components.Pages.ActorDetailSections;

public class ActorClipsSectionTests : InteractiveBunitContext
{
    private readonly ISceneWallQueryService wall = Substitute.For<ISceneWallQueryService>();
    private readonly ISceneMediaService media = Substitute.For<ISceneMediaService>();
    private readonly IHighlightMediaService highlightMedia = Substitute.For<IHighlightMediaService>();
    private readonly IApexMediaService apexMedia = Substitute.For<IApexMediaService>();
    private readonly BunitJSModuleInterop clipCardModule;

    private static SceneWallCard Scene(int id, long? thumb = 111) =>
        new(id, id * 10, $"ABC-{id:000}", "Title", $"Scene {id}", 0, 60, ["Yua"], [], false, thumb, thumb) { HasLocalVideo = true };

    public ActorClipsSectionTests()
    {
        media.ServesVariant(Arg.Any<string>()).Returns(true);
        highlightMedia.ServesVariant(Arg.Any<string>()).Returns(true);
        Services.AddSingleton(TimeProvider.System);
        Services.AddSingleton(wall);
        Services.AddSingleton(media);
        Services.AddSingleton(highlightMedia);
        Services.AddSingleton(apexMedia);
        Services.AddSingleton(Substitute.For<IJellyfinClient>());
        Services.AddSingleton(Substitute.For<IMovieHighlightService>());
        Services.AddSingleton(Substitute.For<IMovieApexService>());
        Services.AddSingleton(StreamServiceStubs.AllPlayable());
        Services.AddSingleton(Substitute.For<Javbuddy.Services.Movies.IMovieSubtitleService>());
        Services.AddSingleton(Substitute.For<Javbuddy.Services.Playback.IPlaybackHistoryService>());
        Services.AddSingleton(StandIns.WatchHistory());
        Services.AddSingleton(Substitute.For<ITrickplayService>());
        Services.AddSingleton(new TrickplayGenerationTracker());
        Services.AddSingleton(Substitute.For<IHighlightTrickplayService>());
        Services.AddSingleton(TestServices.SceneMediaQueue(Substitute.For<IServiceScopeFactory>(), NullLogger<SceneMediaQueue>.Instance));
        clipCardModule = JSInterop.SetupModule("./Components/Shared/ClipCard.razor.js");
        clipCardModule.Mode = JSRuntimeMode.Loose;
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    private IRenderedComponent<ActorClipsSection> RenderSection(PlayerClipKind kind, int actorId = 7) =>
        Render<ActorClipsSection>(p => p.Add(c => c.ActorId, actorId).Add(c => c.Kind, kind));

    [Fact]
    public void WithoutClips_RendersNothing()
    {
        wall.GetHighlightPageAsync(default!, default, default, default, default, default).ReturnsForAnyArgs(new HighlightWallPage([], 0));

        var cut = RenderSection(PlayerClipKind.Highlight);

        Assert.Empty(cut.FindAll(".actor-clips"));
        Assert.Empty(cut.FindComponents<ClipPlayerModal>());
    }

    [Fact]
    public void LoadsTheActorsFirstPage_NewestReleaseFirst_AndShowsTheCount()
    {
        wall.GetPageAsync(default!, default, default, default, default, default).ReturnsForAnyArgs(new SceneWallPage([Scene(1), Scene(2)], 2));

        var cut = RenderSection(PlayerClipKind.Scene);

        Assert.Equal("Scenes (2)", cut.Find(".actor-clips h2").TextContent);
        Assert.Equal(2, cut.FindAll(".scene-wall-card").Count);
        Assert.Empty(cut.FindAll(".actor-clips-more"));
        wall.Received().GetPageAsync(Arg.Is<SceneWallFilter>(f => f.ActorIds!.SequenceEqual(new[] { 7 }) && !f.IncludeHidden),
            Arg.Is(SceneWallSort.ReleaseDate), Arg.Any<int>(), Arg.Is(0), Arg.Is(ActorClipsSection.PageSize), Arg.Any<CancellationToken>());
        Assert.Single(clipCardModule.Invocations, i => i.Identifier == "preventPlainCardClicks");
        Assert.Single(clipCardModule.Invocations, i => i.Identifier == "bindHoverPreviews");
        Assert.Single(clipCardModule.Invocations, i => i.Identifier == "measureTagOverflow");
    }

    [Fact]
    public void ShowMore_AppendsTheNextPage()
    {
        var first = Enumerable.Range(1, ActorClipsSection.PageSize).Select(i => Scene(i)).ToList();
        wall.GetPageAsync(Arg.Any<SceneWallFilter>(), Arg.Any<SceneWallSort>(), Arg.Any<int>(), Arg.Is(0), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(new SceneWallPage(first, ActorClipsSection.PageSize + 1));
        wall.GetPageAsync(Arg.Any<SceneWallFilter>(), Arg.Any<SceneWallSort>(), Arg.Any<int>(), Arg.Is(ActorClipsSection.PageSize), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(new SceneWallPage([Scene(99)], ActorClipsSection.PageSize + 1));

        var cut = RenderSection(PlayerClipKind.Scene);
        Assert.Contains("1 more", cut.Find(".actor-clips-more button").TextContent);

        cut.Find(".actor-clips-more button").Click();

        Assert.Equal(ActorClipsSection.PageSize + 1, cut.FindAll(".scene-wall-card").Count);
        Assert.Empty(cut.FindAll(".actor-clips-more"));
    }

    private static WallPlaylistClip PlaylistClip(int id) => new(id, id * 10, $"ABC-{id:000}", $"Clip {id}", 0, 60, $"jf-{id}", null, 600);

    private void Playlist(int count)
    {
        wall.GetPlaylistIdsAsync(default, default!, default, default).ReturnsForAnyArgs(_ => Enumerable.Range(1, count).ToArray());
        wall.GetPlaylistClipsAsync(default, default!).ReturnsForAnyArgs(call => call.Arg<IReadOnlyCollection<int>>().Select(PlaylistClip).ToList());
    }

    private static ClipPlayerModal Player(IRenderedComponent<ActorClipsSection> cut) => cut.FindComponent<ClipPlayerModal>().Instance;

    [Fact]
    public async Task PlayAll_PlaysTheWholeSectionNotJustTheLoadedCards_ThenCloses()
    {
        wall.GetApexPageAsync(default!, default, default, default, default, default).ReturnsForAnyArgs(new ApexWallPage([], 3));
        Playlist(3);
        var cut = RenderSection(PlayerClipKind.Apex);

        cut.FindAll(".play-all-btn").Single(b => b.TextContent.Contains("Play all")).Click();

        await wall.Received(1).GetPlaylistIdsAsync(ClipKind.Apex, Arg.Is<SceneWallFilter>(f => f.ActorIds!.SequenceEqual(new[] { 7 })),
            SceneWallSort.ReleaseDate, Arg.Any<int>(), Arg.Any<CancellationToken>());
        Assert.Equal((PlayerClipKind.Apex, 1, 1, 3), (Player(cut).Clip!.Kind, Player(cut).Clip!.Id, Player(cut).Position, Player(cut).Count));

        await cut.InvokeAsync(() => Player(cut).OnEnded.InvokeAsync());
        Assert.Equal(2, Player(cut).Clip!.Id);
        await cut.InvokeAsync(() => Player(cut).OnPrevious.InvokeAsync());
        Assert.Equal(1, Player(cut).Clip!.Id);
        await cut.InvokeAsync(() => Player(cut).OnNext.InvokeAsync());
        await cut.InvokeAsync(() => Player(cut).OnNext.InvokeAsync());
        await cut.InvokeAsync(() => Player(cut).OnEnded.InvokeAsync());
        Assert.Null(Player(cut).Clip);
    }

    [Fact]
    public async Task ANextThatFails_StaysOnItsClip_AndSaysWhyInThePlayer()
    {
        wall.GetPageAsync(default!, default, default, default, default, default).ReturnsForAnyArgs(new SceneWallPage([Scene(1)], 1));
        var edge = ClipPlaylist.BlockSize;
        var fail = true;
        wall.GetPlaylistIdsAsync(default, default!, default, default).ReturnsForAnyArgs(Enumerable.Range(1, edge + 1).ToArray());
        wall.GetPlaylistClipsAsync(default, default!).ReturnsForAnyArgs(call => call.Arg<IReadOnlyCollection<int>>() is var ids && fail && !ids.Contains(1)
            ? throw new InvalidOperationException("database is locked")
            : ids.Select(PlaylistClip).ToList());
        var cut = RenderSection(PlayerClipKind.Scene);
        cut.FindAll(".play-all-btn").First().Click();
        for (var i = 1; i < edge; i++) await cut.InvokeAsync(() => Player(cut).OnNext.InvokeAsync());

        await cut.InvokeAsync(() => Player(cut).OnNext.InvokeAsync());
        Assert.Equal(edge, Player(cut).Clip!.Id);
        Assert.Equal("Could not load the next clips to play: database is locked", Player(cut).Error?.Text);

        fail = false;
        await cut.InvokeAsync(() => Player(cut).OnNext.InvokeAsync());
        Assert.Equal((edge + 1, null), (Player(cut).Clip!.Id, Player(cut).Error));
    }

    [Fact]
    public void Shuffle_PlaysTheSameClips()
    {
        wall.GetPageAsync(default!, default, default, default, default, default).ReturnsForAnyArgs(new SceneWallPage([Scene(1)], 8));
        Playlist(8);
        var cut = RenderSection(PlayerClipKind.Scene);

        cut.FindAll(".play-all-btn").Single(b => b.TextContent.Contains("Shuffle")).Click();

        Assert.Equal(8, Player(cut).Count);
        Assert.Equal(PlayerClipKind.Scene, Player(cut).Clip!.Kind);
    }

    [Fact]
    public void PlayAll_WithNothingPlayable_OpensNoPlayer()
    {
        wall.GetHighlightPageAsync(default!, default, default, default, default, default).ReturnsForAnyArgs(new HighlightWallPage([], 2));
        Playlist(0);
        var cut = RenderSection(PlayerClipKind.Highlight);

        cut.FindAll(".play-all-btn").First().Click();

        Assert.Null(Player(cut).Clip);
    }

    [Fact]
    public void WithoutClips_ShowsNoPlayButtons()
    {
        wall.GetApexPageAsync(default!, default, default, default, default, default).ReturnsForAnyArgs(new ApexWallPage([], 0));

        Assert.Empty(RenderSection(PlayerClipKind.Apex).FindAll(".play-all-btn"));
    }

    [Fact]
    public void ClickingACard_AfterPlayAll_PlaysOnlyThatClip()
    {
        wall.GetPageAsync(default!, default, default, default, default, default).ReturnsForAnyArgs(new SceneWallPage([Scene(1)], 1));
        Playlist(2);
        var cut = RenderSection(PlayerClipKind.Scene);
        cut.FindAll(".play-all-btn").First().Click();

        cut.Find(".scene-wall-card").Click();

        Assert.Null(Player(cut).Count);
    }

    [Fact]
    public void ClickingACard_PlaysItsClip()
    {
        var apex = new ApexWallCard(3, 30, "ABC-003", "Title", "Yua — Squirt", 300, ["Yua"], [], false, 5) { HasLocalVideo = true, DurationSeconds = 3600 };
        wall.GetApexPageAsync(default!, default, default, default, default, default).ReturnsForAnyArgs(new ApexWallPage([apex], 1));

        var cut = RenderSection(PlayerClipKind.Apex);
        Assert.Equal("Apexes (1)", cut.Find(".actor-clips h2").TextContent);

        cut.Find(".scene-wall-card").Click();

        Assert.Equal(PlayerClip.FromApex(apex), cut.FindComponent<ClipPlayerModal>().Instance.Clip);
    }

    [Fact]
    public void CardsMissingMedia_QueueTheirMovie()
    {
        var highlight = new HighlightWallCard(4, 40, "ABC-004", "Title", "Highlight 1", 10, 20, [], [], false, null, null);
        wall.GetHighlightPageAsync(default!, default, default, default, default, default).ReturnsForAnyArgs(new HighlightWallPage([highlight], 1));

        RenderSection(PlayerClipKind.Highlight);

        highlightMedia.Received().EnsureQueuedForMoviesAsync(Arg.Is<IReadOnlyCollection<int>>(ids => ids.SequenceEqual(new[] { 40 })), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void AnotherActor_ReloadsTheSection()
    {
        wall.GetPageAsync(Arg.Is<SceneWallFilter>(f => f.ActorIds!.Contains(7)), Arg.Any<SceneWallSort>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(new SceneWallPage([Scene(1)], 1));
        wall.GetPageAsync(Arg.Is<SceneWallFilter>(f => f.ActorIds!.Contains(8)), Arg.Any<SceneWallSort>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(new SceneWallPage([], 0));

        var cut = RenderSection(PlayerClipKind.Scene);
        Assert.Single(cut.FindAll(".scene-wall-card"));

        cut.Render(p => p.Add(c => c.ActorId, 8));

        Assert.Empty(cut.FindAll(".actor-clips"));
    }

    [Fact]
    public void ApexWithAPreviewButNoScreenshot_IsQueuedForItsScreenshot()
    {
        apexMedia.ServesVariant(Arg.Any<string>()).Returns(true);
        var apex = new ApexWallCard(3, 30, "ABC-003", "Title", "Yua — Squirt", 300, ["Yua"], [], false, 5) { HasLocalVideo = true, DurationSeconds = 3600 };
        wall.GetApexPageAsync(default!, default, default, default, default, default).ReturnsForAnyArgs(new ApexWallPage([apex], 1));

        RenderSection(PlayerClipKind.Apex);

        apexMedia.Received(1).EnsureQueuedForMoviesAsync(Arg.Is<IReadOnlyCollection<int>>(ids => ids.SequenceEqual(new[] { 30 })), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void Prerender_ShowsTheClips_ButLeavesQueueingMissingMediaToTheCircuit()
    {
        Interactive = false;
        apexMedia.ServesVariant(Arg.Any<string>()).Returns(true);
        var apex = new ApexWallCard(3, 30, "ABC-003", "Title", "Yua — Squirt", 300, ["Yua"], [], false, 5) { HasLocalVideo = true, DurationSeconds = 3600 };
        wall.GetApexPageAsync(default!, default, default, default, default, default).ReturnsForAnyArgs(new ApexWallPage([apex], 1));

        var cut = RenderSection(PlayerClipKind.Apex);

        Assert.Single(cut.FindAll(".actor-clips"));
        apexMedia.DidNotReceive().EnsureQueuedForMoviesAsync(Arg.Is<IReadOnlyCollection<int>>(ids => ids.Count > 0), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void ApexWithBothImages_IsNotQueued()
    {
        apexMedia.ServesVariant(Arg.Any<string>()).Returns(true);
        var apex = new ApexWallCard(3, 30, "ABC-003", "Title", "Yua — Squirt", 300, ["Yua"], [], false, 5) { HasLocalVideo = true, DurationSeconds = 3600, ThumbVersion = 4 };
        wall.GetApexPageAsync(default!, default, default, default, default, default).ReturnsForAnyArgs(new ApexWallPage([apex], 1));

        RenderSection(PlayerClipKind.Apex);

        apexMedia.DidNotReceive().EnsureQueuedForMoviesAsync(Arg.Is<IReadOnlyCollection<int>>(ids => ids.Count > 0), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task LeavingThePage_UnbindsTheHoverPreviews()
    {
        wall.GetPageAsync(default!, default, default, default, default, default).ReturnsForAnyArgs(new SceneWallPage([Scene(1)], 1));
        var binding = clipCardModule.SetupModule("bindHoverPreviews", _ => true);
        binding.Mode = JSRuntimeMode.Loose;
        var cut = RenderSection(PlayerClipKind.Scene);

        await cut.Instance.DisposeAsync();

        Assert.Single(binding.Invocations, i => i.Identifier == "unbind");
    }

    [Fact]
    public async Task TheHostsFirstPages_AreShownOnce_AndTheSectionReadsItsOwnCardsAfterThat()
    {
        var loads = 0;
        var firstPages = new Lazy<Task<ClipWallFirstPages>>(() =>
        {
            loads++;
            return Task.FromResult(new ClipWallFirstPages(new SceneWallPage([Scene(1)], 1), new HighlightWallPage([], 0), new ApexWallPage([], 0)));
        });
        // The movie's screenshots were generated: the worker reports it, and the clip was edited meanwhile.
        wall.GetPageAsync(default!, default, default, default, default, default).ReturnsForAnyArgs(new SceneWallPage([Scene(1) with { DisplayTitle = "Edited" }, Scene(2)], 2));
        var workerMedia = Substitute.For<ISceneMediaService>();
        workerMedia.GenerateAsync(1, Arg.Any<CancellationToken>()).Returns(10);
        using var queue = TestServices.SceneMediaQueue(
            new ServiceCollection().AddSingleton(workerMedia).BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(), NullLogger<SceneMediaQueue>.Instance);
        Services.AddSingleton(queue);

        var cut = Render<ActorClipsSection>(p => p.Add(c => c.ActorId, 7).Add(c => c.Kind, PlayerClipKind.Scene).Add(c => c.FirstPages, firstPages));

        Assert.Single(cut.FindAll(".scene-wall-card"));
        await wall.DidNotReceiveWithAnyArgs().GetPageAsync(default!, default, default, default, default, default);

        await queue.StartAsync(CancellationToken.None);
        queue.Enqueue(1, 10, new SceneMediaWindow(0, 60_000));

        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".scene-wall-card").Count));
        Assert.Contains("Edited", cut.Markup);
        Assert.Equal(1, loads);
        await queue.StopAsync(CancellationToken.None);
    }
}
