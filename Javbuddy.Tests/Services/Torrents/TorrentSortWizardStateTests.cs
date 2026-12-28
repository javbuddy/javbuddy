using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Torrents;
using Javbuddy.Services.Torrents.SortWizard;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace Javbuddy.Tests.Services.Torrents;

public class TorrentSortWizardStateTests
{
    private static (TorrentSortWizardState State, ITorrentSortService TorrentSortService) CreateState(
        TestDbContextFactory factory, ISortEditorLookupService? lookup = null, TimeProvider? timeProvider = null)
    {
        var torrentSortService = SortPageFixture.CreateSortService();
        var state = TestServices.TorrentSortWizardState(torrentSortService, factory, timeProvider: timeProvider,
            sortEditorLookup: lookup ?? Substitute.For<ISortEditorLookupService>());
        return (state, torrentSortService);
    }

    private static async Task<int> AddDownloadAsync(TestDbContextFactory factory, string? jobId = null, string? contentPath = "/downloads/ABCD-123", bool completed = true)
    {
        var torrent = new TorrentDownload
        {
            Movie = new Movie { Code = "ABCD-123" },
            MovieCode = "ABCD-123",
            SavePath = "/downloads",
            ContentPath = contentPath,
            JavinizerBatchJobId = jobId,
            CompletedAt = completed ? DateTime.UtcNow : null
        };
        await factory.AddAsync(torrent);
        return torrent.Id;
    }

    private static readonly FileInfoDto Video = new() { Name = "ABCD-123.mp4", Path = "/scratch/ABCD-123/ABCD-123.mp4", Size = 1000, Matched = true, MovieId = "ABCD-123" };

    [Fact]
    public async Task Initialize_ReadsTheDownload_WithoutContactingJavinizer()
    {
        using var factory = new TestDbContextFactory();
        var id = await AddDownloadAsync(factory);
        var sortService = SortPageFixture.CreateSortService();
        var library = Substitute.For<ITestLocalLibrary>();
        library.ResolveRootForCodeAsync("ABCD-123", Arg.Any<CancellationToken>()).Returns("/media/lib");
        var state = TestServices.TorrentSortWizardState(sortService, factory, SortPageFixture.Destinations, folderResolver: library);

        await state.InitializeAsync(id);

        Assert.Equal(("ABCD-123", "/media/lib", "/media/jav"), (state.Torrent!.MovieCode, state.LocalRootHint, state.Session.Destination));
        Assert.Equal(["jav", "vr"], state.Result.Destinations.Select(d => d.Name));
        await sortService.DidNotReceiveWithAnyArgs().ScanAsync(default, default!, default, default);
        await sortService.DidNotReceiveWithAnyArgs().PollJobAsync(default, default, default);
    }

    [Theory]
    [InlineData(true, SortPhase.LookingUp)]
    [InlineData(false, SortPhase.Files)]
    public async Task Start_LooksUpAClearDownload_OnlyOnceItIsFinished(bool completed, SortPhase expected)
    {
        using var factory = new TestDbContextFactory();
        var id = await AddDownloadAsync(factory, completed: completed);
        var sortService = SortPageFixture.CreateSortService();
        sortService.ScanAsync(id, "/scratch/ABCD-123", true, Arg.Any<CancellationToken>()).Returns(new TorrentScanResult(true, [Video], null));
        sortService.PollJobAsync(id, false, Arg.Any<CancellationToken>()).Returns(new JavinizerBatchJobResult(true, new BatchJobResponseDto { Status = JavinizerJobStatus.Running }, null));
        var plan = SortPageFixture.CreatePlanService();
        var pathMapping = SortPageFixture.CreatePathMapping();
        pathMapping.TranslateAsync("/downloads/ABCD-123", Arg.Any<CancellationToken>()).Returns("/scratch/ABCD-123");
        var state = TestServices.TorrentSortWizardState(sortService, factory, SortPageFixture.Destinations, pathMapping, planService: plan);

        await state.InitializeAsync(id);
        await state.StartAsync();

        Assert.True(state.Files.PathMapped);
        Assert.Equal([Video.Path!], state.Files.Selection.Movies.SelectMany(m => m.Files).Select(f => f.Path!));
        Assert.Equal((expected, !completed), (state.Session.Phase, state.Session.ChoosingFiles));
        await plan.Received(completed ? 1 : 0).LookUpAsync(id, Arg.Any<IReadOnlyList<SortPlanMovie>>(), "/media/jav", Arg.Any<CancellationToken>());
        await state.CloseAsync();
    }

    [Theory]
    [InlineData(null, "/downloads")]
    [InlineData("/downloads/ABCD-123", "/downloads/ABCD-123")]
    public async Task Start_ScansTheTorrentsOwnFolder_ElseTheSavePath(string? contentPath, string expected)
    {
        using var factory = new TestDbContextFactory();
        var id = await AddDownloadAsync(factory, contentPath: contentPath);
        var (state, sortService) = CreateState(factory);

        await state.InitializeAsync(id);
        await state.StartAsync();

        await sortService.Received(1).ScanAsync(id, expected, true, Arg.Any<CancellationToken>());
        Assert.False(state.Files.PathMapped);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Start_WithAJobJavinizerNoLongerHas_OrMovedBack_StartsOver(bool movedBack)
    {
        using var factory = new TestDbContextFactory();
        var id = await AddDownloadAsync(factory, jobId: "job-1");
        var (state, sortService) = CreateState(factory);
        sortService.PollJobAsync(id, true, Arg.Any<CancellationToken>()).Returns(movedBack
            ? new JavinizerBatchJobResult(true, new BatchJobResponseDto { Id = "job-1", Status = JavinizerJobStatus.Reverted }, null)
            : new JavinizerBatchJobResult(false, null, "404", NotFound: true));

        await state.InitializeAsync(id);
        await state.StartAsync();

        Assert.True(state.Session.ChoosingFiles);
        Assert.Equal(SortPhase.Files, state.Session.Phase);
        Assert.Null(state.JobData);
    }

    [Fact]
    public async Task RefreshReviewAsync_UpdatesJobDataAndClearsError()
    {
        using var factory = new TestDbContextFactory();
        var (state, sortService) = CreateState(factory);

        sortService.PollJobAsync(Arg.Any<int>(), true, Arg.Any<CancellationToken>())
            .Returns(new JavinizerBatchJobResult(true, new BatchJobResponseDto
            {
                Id = "job-123",
                Results = new Dictionary<string, BatchFileResultDto>
                {
                    ["res-1"] = new() { ResultId = "res-1", FilePath = "/path/1.mp4", Status = JavinizerJobStatus.Completed, Movie = new MovieViewDto { Id = "ABC-123" } }
                }
            }, null));

        await state.Review.RefreshReviewAsync();

        Assert.False(state.Review.RefreshingJobData);
        Assert.Null(state.Session.ReviewError);
        Assert.NotNull(state.JobData);
        Assert.Equal("job-123", state.JobData!.Id);
    }

    [Fact]
    public async Task RefreshReviewAsync_SetsReviewErrorOnFailure()
    {
        using var factory = new TestDbContextFactory();
        var (state, sortService) = CreateState(factory);

        sortService.PollJobAsync(Arg.Any<int>(), true, Arg.Any<CancellationToken>())
            .Returns(new JavinizerBatchJobResult(false, null, "javinizer-go unreachable"));

        await state.Review.RefreshReviewAsync();

        Assert.False(state.Review.RefreshingJobData);
        Assert.Equal("javinizer-go unreachable", state.Session.ReviewError);
    }

    [Fact]
    public async Task EditModal_ChipEdits_KeepStructuredFieldsAndSaveOnce()
    {
        using var factory = new TestDbContextFactory();
        var (state, sortService) = CreateState(factory);
        var kept = new ActressViewDto { Id = 5, DmmId = 99, FirstName = "Noa", LastName = "Araki", ThumbUrl = "t.jpg", Aliases = "A|B" };
        state.EditModal.OpenEditModal("res-1", new MovieViewDto
        {
            Id = "ABC-123",
            Actresses = [kept, new ActressViewDto { FirstName = "Gone" }],
            Genres = [new GenreViewDto { Name = "Nasty, hardcore" }]
        });

        state.EditModal.RemoveActressAt(1);
        Assert.False(state.EditModal.AddActress(new ActressViewDto { Id = 5, FirstName = "Noa", LastName = "Araki" }));
        Assert.True(state.EditModal.AddGenre("VR"));
        Assert.False(state.EditModal.AddGenre("vr"));
        Assert.False(state.EditModal.AddGenre("   "));
        state.EditModal.EditingReleaseDate = new DateOnly(2024, 5, 6);
        Assert.True(state.EditModal.IsDirty);

        MovieViewDto? sent = null;
        var gate = new TaskCompletionSource<OperationResult>();
        sortService.UpdateResultAsync(Arg.Any<int>(), "res-1", Arg.Do<MovieViewDto>(m => sent = m), Arg.Any<CancellationToken>())
            .Returns(_ => gate.Task);
        sortService.PollJobAsync(Arg.Any<int>(), true, Arg.Any<CancellationToken>())
            .Returns(new JavinizerBatchJobResult(true, new BatchJobResponseDto { Id = "job-123" }, null));

        var first = state.EditModal.SaveEditedMovieAsync();
        await state.EditModal.SaveEditedMovieAsync(); // Ctrl+Enter while the first save is in flight
        gate.SetResult(new OperationResult(true, null));
        await first;

        await sortService.Received(1).UpdateResultAsync(Arg.Any<int>(), "res-1", Arg.Any<MovieViewDto>(), Arg.Any<CancellationToken>());
        var actress = Assert.Single(sent!.Actresses!);
        Assert.Same(kept, actress);
        Assert.Equal(["Nasty, hardcore", "VR"], sent.Genres!.Select(g => g.Name));
        Assert.Equal(new DateTime(2024, 5, 6, 0, 0, 0, DateTimeKind.Utc), sent.ReleaseDate);
        Assert.Equal(2024, sent.ReleaseYear);
        Assert.Null(state.EditModal.EditingMovie);
    }

    [Fact]
    public async Task EditModal_Save_KeepsFieldsTheEditorDoesNotShow()
    {
        // javinizer-go's PATCH rebuilds the whole movie from the payload (#267): whatever the
        // drawer's buffer drops is blanked on save.
        using var factory = new TestDbContextFactory();
        var (state, sortService) = CreateState(factory);
        var movie = System.Text.Json.JsonSerializer.Deserialize<MovieViewDto>("""
            {"id":"ABC-123","source_name":"dmm","source_url":"https://example.test/abc",
            "original_filename":"abc123.mp4","translations":[{"language":"en","title":"T"}],
            "genres":[{"id":7,"name":"Drama","translations":[{"language":"en"}]}]}
            """)!;
        state.EditModal.OpenEditModal("res-1", movie);
        Assert.True(state.EditModal.AddGenre("VR"));
        MovieViewDto? sent = null;
        sortService.UpdateResultAsync(Arg.Any<int>(), "res-1", Arg.Do<MovieViewDto>(m => sent = m), Arg.Any<CancellationToken>())
            .Returns(new OperationResult(true, null));
        sortService.PollJobAsync(Arg.Any<int>(), true, Arg.Any<CancellationToken>())
            .Returns(new JavinizerBatchJobResult(true, new BatchJobResponseDto { Id = "job-123" }, null));

        await state.EditModal.SaveEditedMovieAsync();

        using var doc = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(sent!));
        var json = doc.RootElement;
        Assert.Equal("dmm", json.GetProperty("source_name").GetString());
        Assert.Equal("https://example.test/abc", json.GetProperty("source_url").GetString());
        Assert.Equal("abc123.mp4", json.GetProperty("original_filename").GetString());
        Assert.Equal("T", json.GetProperty("translations")[0].GetProperty("title").GetString());
        var drama = json.GetProperty("genres")[0];
        Assert.Equal(7, drama.GetProperty("id").GetInt32());
        Assert.Equal("en", drama.GetProperty("translations")[0].GetProperty("language").GetString());
        Assert.Equal("VR", json.GetProperty("genres")[1].GetProperty("name").GetString());
    }

    [Fact]
    public async Task EditModal_AddTrackedActor_UsesLookupAndRejectsDuplicates()
    {
        using var factory = new TestDbContextFactory();
        var lookup = Substitute.For<ISortEditorLookupService>();
        lookup.ToActressDtoAsync(3, Arg.Any<CancellationToken>()).Returns(new ActressViewDto { Id = 11, FirstName = "Yua", LastName = "Mikami" });
        var (state, _) = CreateState(factory, lookup: lookup);
        state.EditModal.OpenEditModal("res-1", new MovieViewDto { Id = "ABC-123" });

        Assert.True(await state.EditModal.AddTrackedActorAsync(3));
        Assert.False(await state.EditModal.AddTrackedActorAsync(3));
        Assert.Equal("Yua", Assert.Single(state.EditModal.EditingMovie!.Actresses!).FirstName);
    }

    [Fact]
    public void EditModal_AddActress_JapaneseOnlyDuplicateIsRejected()
    {
        using var factory = new TestDbContextFactory();
        var (state, _) = CreateState(factory);
        state.EditModal.OpenEditModal("res-1", new MovieViewDto { Id = "ABC-123", Actresses = [new ActressViewDto { JapaneseName = "新木希空" }] });

        Assert.False(state.EditModal.AddActress(new ActressViewDto { JapaneseName = "新木 希空" }));
        Assert.False(state.EditModal.IsDirty);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SavingAMultiPartMovie_SendsTheRevisionsTheUserSawForAllItsParts(bool fromReviewCard)
    {
        // #478: javinizer-go refuses the save when a part's revision is missing. The revisions are the
        // ones on screen, not fetched again, so an edit made elsewhere still conflicts.
        using var factory = new TestDbContextFactory();
        var (state, sortService) = CreateState(factory);
        static BatchFileResultDto Part(string id, string movieId, ulong revision) => new() { ResultId = id, FilePath = $"/dl/{id}.mp4", MovieId = movieId, Revision = revision, Movie = new MovieViewDto { Id = movieId } };
        var job = new BatchJobResponseDto
        {
            Results = new[] { Part("res-1", "ABC-123", 3), Part("res-2", "ABC-123", 4), Part("other", "XYZ-9", 9) }.ToDictionary(p => p.FilePath!)
        };
        sortService.PollJobAsync(Arg.Any<int>(), true, Arg.Any<CancellationToken>()).Returns(new JavinizerBatchJobResult(true, job, null));
        await state.Review.RefreshJobDataAsync();
        IReadOnlyDictionary<string, ulong>? sent = null;
        sortService.UpdateResultAsync(default, default!, default!, default, default).ReturnsForAnyArgs(ci =>
        {
            sent = ci.ArgAt<IReadOnlyDictionary<string, ulong>?>(4);
            return new OperationResult(false, "javinizer-go returned 409: result revision stale");
        });

        if (fromReviewCard)
        {
            await state.Review.SetCoverFromScreenshotAsync("res-2", "shot.jpg");
        }
        else
        {
            state.EditModal.OpenEditModal("res-2", job.Results["/dl/res-2.mp4"].Movie);
            await state.EditModal.SaveEditedMovieAsync();
        }

        Assert.Equal([new("res-1", 3UL), new("res-2", 4UL)], sent!.OrderBy(r => r.Key));
        Assert.Equal("javinizer-go returned 409: result revision stale", fromReviewCard ? state.Session.ReviewError : state.EditModal.EditModalError);
        await sortService.Received(1).PollJobAsync(Arg.Any<int>(), true, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task EditModal_SaveFailure_KeepsDrawerOpenWithError()
    {
        using var factory = new TestDbContextFactory();
        var (state, sortService) = CreateState(factory);
        state.EditModal.OpenEditModal("res-1", new MovieViewDto { Id = "ABC-123" });
        sortService.UpdateResultAsync(default, default!, default!, default).ReturnsForAnyArgs(new OperationResult(false, "javinizer-go returned 409: busy"));

        await state.EditModal.SaveEditedMovieAsync();

        Assert.NotNull(state.EditModal.EditingMovie);
        Assert.Equal("javinizer-go returned 409: busy", state.EditModal.EditModalError);
        Assert.False(state.EditModal.SavingMovie);
    }

    [Fact]
    public async Task EditModal_SaveFailure_KeepsTheTypedGenresNotTheNormalizedOnes()
    {
        using var factory = new TestDbContextFactory();
        await TestServices.TagRuleService(factory).AddIgnoredTagAsync("Sample", TagMatchMode.CaseInsensitive);
        var (state, sortService) = CreateState(factory);
        state.EditModal.OpenEditModal("res-1", new MovieViewDto { Id = "ABC-123", Genres = [new GenreViewDto { Name = "Sample" }, new GenreViewDto { Name = "VR" }] });
        MovieViewDto? sent = null;
        sortService.UpdateResultAsync(Arg.Any<int>(), "res-1", Arg.Do<MovieViewDto>(m => sent = m), Arg.Any<CancellationToken>())
            .Returns(new OperationResult(false, "javinizer-go returned 409: busy"));

        await state.EditModal.SaveEditedMovieAsync();

        Assert.Equal(["VR"], sent!.Genres!.Select(g => g.Name));
        Assert.Equal(["Sample", "VR"], state.EditModal.EditingMovie!.Genres!.Select(g => g.Name));
    }

    [Fact]
    public async Task EditModal_Save_IsANoOpWhileAnOverrideIsInFlight()
    {
        using var factory = new TestDbContextFactory();
        var (state, sortService) = CreateState(factory);
        state.EditModal.OpenEditModal("res-1", new MovieViewDto { Id = "ABC-123" });
        var gate = new TaskCompletionSource<JavinizerFieldOverrideResult>();
        sortService.OverrideFieldAsync(default, default!, default!, default!, default).ReturnsForAnyArgs(_ => gate.Task);

        var overriding = state.EditModal.ApplyFieldOverrideAsync("maker", "dmm");
        Assert.True(state.EditModal.SourcesBusy);
        await state.EditModal.SaveEditedMovieAsync();
        gate.SetResult(new JavinizerFieldOverrideResult(false, null, "nope"));
        await overriding;

        await sortService.DidNotReceiveWithAnyArgs().UpdateResultAsync(default, default!, default!, default);
        Assert.False(state.EditModal.SourcesBusy);
    }

    [Fact]
    public async Task EditModal_LateOverride_DoesNotLandInTheNextOpenedEditor()
    {
        using var factory = new TestDbContextFactory();
        var (state, sortService) = CreateState(factory);
        sortService.PollJobAsync(default, default, default).ReturnsForAnyArgs(new JavinizerBatchJobResult(true, new BatchJobResponseDto(), null));
        var gate = new TaskCompletionSource<JavinizerFieldOverrideResult>();
        sortService.OverrideFieldAsync(default, default!, default!, default!, default).ReturnsForAnyArgs(_ => gate.Task);
        state.EditModal.OpenEditModal("res-1", new MovieViewDto { Id = "A", Maker = "Old" });

        var overriding = state.EditModal.ApplyFieldOverrideAsync("maker", "dmm");
        state.EditModal.CloseEditModal();
        state.EditModal.OpenEditModal("res-2", new MovieViewDto { Id = "B", Maker = "Other" });
        gate.SetResult(new JavinizerFieldOverrideResult(true, new FieldOverrideResponseDto { Movie = new MovieViewDto { Maker = "S1" }, FieldSources = new() { ["maker"] = "dmm" } }, null));

        Assert.False(await overriding);
        Assert.Equal("res-2", state.EditModal.EditingResultId);
        Assert.Equal("Other", state.EditModal.EditingMovie!.Maker);
        Assert.Empty(state.EditModal.FieldSources);
        // The override itself is saved in javinizer-go, so the Review card still refreshes.
        await sortService.Received().PollJobAsync(Arg.Any<int>(), true, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task EditModal_LateRescrape_DoesNotReopenAClosedEditor()
    {
        using var factory = new TestDbContextFactory();
        var (state, sortService) = CreateState(factory);
        sortService.PollJobAsync(default, default, default).ReturnsForAnyArgs(new JavinizerBatchJobResult(true, new BatchJobResponseDto(), null));
        var gate = new TaskCompletionSource<OperationResult>();
        sortService.RescrapeWithScrapersAsync(default, default!, default!, default!, default).ReturnsForAnyArgs(_ => gate.Task);
        state.EditModal.OpenEditModal("res-1", new MovieViewDto { Id = "A" });

        var rescraping = state.EditModal.RescrapeWithAsync(["dmm"]);
        state.EditModal.CloseEditModal();
        gate.SetResult(new OperationResult(true, null));

        Assert.False(await rescraping);
        Assert.Null(state.EditModal.EditingResultId);
        Assert.Null(state.EditModal.EditingMovie);
    }

    [Fact]
    public async Task EditModal_LateSources_DoNotLandInTheNextOpenedEditor()
    {
        using var factory = new TestDbContextFactory();
        var (state, sortService) = CreateState(factory);
        var gate = new TaskCompletionSource<JavinizerSourcesResult>();
        sortService.GetResultSourcesAsync(default, default!, default).ReturnsForAnyArgs(_ => gate.Task);
        sortService.GetScrapersAsync(default).ReturnsForAnyArgs(new JavinizerScrapersResult(true, [], null));
        state.EditModal.OpenEditModal("res-1", new MovieViewDto { Id = "A" });

        var loading = state.EditModal.LoadSourcesAsync(null);
        state.EditModal.OpenEditModal("res-2", new MovieViewDto { Id = "B" });
        gate.SetResult(new JavinizerSourcesResult(false, null, "javinizer-go timed out"));
        await loading;

        Assert.Empty(state.EditModal.Sources);
        Assert.Null(state.EditModal.SourcesError);
    }

    [Fact]
    public void EditModal_Open_ClearsAnOlderReviewErrorSoTheDrawerOnlyShowsItsOwn()
    {
        using var factory = new TestDbContextFactory();
        var (state, _) = CreateState(factory);
        state.Session.ReviewError = "Exclude failed.";

        state.EditModal.OpenEditModal("res-1", new MovieViewDto { Id = "A" });

        Assert.Null(state.EditModal.MediaError);
    }

    [Fact]
    public async Task EditModal_SchedulePreview_DebouncesAndOnlyLatestResultWins()
    {
        using var factory = new TestDbContextFactory();
        var time = new FakeTimeProvider();
        var (state, sortService) = CreateState(factory, timeProvider: time);
        state.Session.Destination = "/out";
        state.EditModal.OpenEditModal("res-1", new MovieViewDto { Id = "ABC-123", Title = "One" });

        var slow = new TaskCompletionSource<JavinizerOrganizePreviewResult>();
        sortService.PreviewWithEditsAsync(Arg.Any<int>(), "res-1", "/out", Arg.Is<MovieViewDto>(m => m.Title == "One"), Arg.Any<CancellationToken>())
            .Returns(slow.Task);
        sortService.PreviewWithEditsAsync(Arg.Any<int>(), "res-1", "/out", Arg.Is<MovieViewDto>(m => m.Title == "Two"), Arg.Any<CancellationToken>())
            .Returns(new JavinizerOrganizePreviewResult(true, new OrganizePreviewResponseDto { FolderName = "Two" }, null));

        var first = state.EditModal.SchedulePreviewAsync();
        time.Advance(TimeSpan.FromMilliseconds(500)); // first request is now in flight (slow)
        state.EditModal.EditingMovie!.Title = "Two";
        var second = state.EditModal.SchedulePreviewAsync();
        time.Advance(TimeSpan.FromMilliseconds(500));
        await second;
        slow.SetResult(new JavinizerOrganizePreviewResult(true, new OrganizePreviewResponseDto { FolderName = "One" }, null));
        await first;

        Assert.Equal("Two", state.EditModal.LivePreview!.FolderName);
        Assert.False(state.EditModal.LivePreviewLoading);
    }

    [Fact]
    public async Task EditModal_SchedulePreview_BurstSendsOneRequest()
    {
        using var factory = new TestDbContextFactory();
        var time = new FakeTimeProvider();
        var (state, sortService) = CreateState(factory, timeProvider: time);
        state.EditModal.OpenEditModal("res-1", new MovieViewDto { Id = "ABC-123" });
        sortService.PreviewWithEditsAsync(default, default!, default!, default!, default)
            .ReturnsForAnyArgs(new JavinizerOrganizePreviewResult(true, new OrganizePreviewResponseDto(), null));

        var calls = new List<Task>();
        for (var i = 0; i < 5; i++)
        {
            calls.Add(state.EditModal.SchedulePreviewAsync());
            time.Advance(TimeSpan.FromMilliseconds(100));
        }
        time.Advance(TimeSpan.FromMilliseconds(500));
        await Task.WhenAll(calls);

        await sortService.ReceivedWithAnyArgs(1).PreviewWithEditsAsync(default, default!, default!, default!, default);
    }

    [Fact]
    public async Task EditModal_SchedulePreview_FailureSetsErrorButSaveStillWorks()
    {
        using var factory = new TestDbContextFactory();
        var time = new FakeTimeProvider();
        var (state, sortService) = CreateState(factory, timeProvider: time);
        state.EditModal.OpenEditModal("res-1", new MovieViewDto { Id = "ABC-123" });
        sortService.PreviewWithEditsAsync(default, default!, default!, default!, default)
            .ReturnsForAnyArgs(new JavinizerOrganizePreviewResult(false, null, "javinizer-go returned 502: down"));
        sortService.UpdateResultAsync(default, default!, default!, default).ReturnsForAnyArgs(new OperationResult(true, null));
        sortService.PollJobAsync(default, default, default).ReturnsForAnyArgs(new JavinizerBatchJobResult(true, new BatchJobResponseDto(), null));

        var preview = state.EditModal.SchedulePreviewAsync();
        time.Advance(TimeSpan.FromMilliseconds(500));
        await preview;
        Assert.Equal("javinizer-go returned 502: down", state.EditModal.LivePreviewError);

        await state.EditModal.SaveEditedMovieAsync();
        Assert.Null(state.EditModal.EditingMovie);
    }

    [Fact]
    public async Task EditModal_Close_DiscardsPendingPreview()
    {
        using var factory = new TestDbContextFactory();
        var time = new FakeTimeProvider();
        var (state, sortService) = CreateState(factory, timeProvider: time);
        state.EditModal.OpenEditModal("res-1", new MovieViewDto { Id = "ABC-123" });

        var pending = state.EditModal.SchedulePreviewAsync();
        state.EditModal.CloseEditModal();
        time.Advance(TimeSpan.FromMilliseconds(500));
        await pending;

        await sortService.DidNotReceiveWithAnyArgs().PreviewWithEditsAsync(default, default!, default!, default!, default);
        Assert.Null(state.EditModal.LivePreview);
    }

    [Fact]
    public async Task EditModal_ApplyFieldOverride_ReplacesOnlyThatFieldKeepingOtherUnsavedEdits()
    {
        using var factory = new TestDbContextFactory();
        var (state, sortService) = CreateState(factory);
        state.EditModal.OpenEditModal("res-1", new MovieViewDto { Id = "ABC-123", Maker = "Old", Title = "Scraped" });
        state.EditModal.EditingMovie!.Title = "My unsaved title";
        sortService.OverrideFieldAsync(Arg.Any<int>(), "res-1", "maker", "dmm", Arg.Any<CancellationToken>())
            .Returns(new JavinizerFieldOverrideResult(true, new FieldOverrideResponseDto
            {
                Movie = new MovieViewDto { Maker = "S1", Title = "Server title" },
                FieldSources = new() { ["maker"] = "dmm" }
            }, null));
        sortService.PollJobAsync(default, default, default).ReturnsForAnyArgs(new JavinizerBatchJobResult(true, new BatchJobResponseDto(), null));

        Assert.True(await state.EditModal.ApplyFieldOverrideAsync("maker", "dmm"));

        Assert.Equal("S1", state.EditModal.EditingMovie.Maker);
        Assert.Equal("My unsaved title", state.EditModal.EditingMovie.Title);
        Assert.Equal("dmm", state.EditModal.FieldSources["maker"]);
        Assert.False(state.EditModal.SourcesBusy);
    }

    [Fact]
    public async Task EditModal_ApplyFieldOverride_FailureSetsErrorAndKeepsBuffer()
    {
        using var factory = new TestDbContextFactory();
        var (state, sortService) = CreateState(factory);
        state.EditModal.OpenEditModal("res-1", new MovieViewDto { Id = "ABC-123", Maker = "Old" });
        sortService.OverrideFieldAsync(default, default!, default!, default!, default)
            .ReturnsForAnyArgs(new JavinizerFieldOverrideResult(false, null, "javinizer-go returned 409: busy"));

        Assert.False(await state.EditModal.ApplyFieldOverrideAsync("maker", "dmm"));

        Assert.Equal("Old", state.EditModal.EditingMovie!.Maker);
        Assert.Equal("javinizer-go returned 409: busy", state.EditModal.SourcesError);
    }

    [Fact]
    public async Task EditModal_RescrapeWith_ReloadsBufferFromRefreshedJob()
    {
        using var factory = new TestDbContextFactory();
        var (state, sortService) = CreateState(factory);
        state.Session.JobData = new BatchJobResponseDto { Results = new() { ["res-1"] = new() { ResultId = "res-1", Movie = new MovieViewDto { Id = "ABC-123", Maker = "Old" } } } };
        state.EditModal.OpenEditModal("res-1", state.Session.JobData.Results["res-1"].Movie);
        state.EditModal.MarkDirty();
        sortService.RescrapeWithScrapersAsync(Arg.Any<int>(), "res-1", "ABC-123", Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns(new OperationResult(true, null));
        sortService.PollJobAsync(Arg.Any<int>(), true, Arg.Any<CancellationToken>())
            .Returns(new JavinizerBatchJobResult(true, new BatchJobResponseDto { Results = new() { ["res-1"] = new() { ResultId = "res-1", Movie = new MovieViewDto { Id = "ABC-123", Maker = "Fresh" } } } }, null));
        sortService.GetResultSourcesAsync(default, default!, default).ReturnsForAnyArgs(new JavinizerSourcesResult(true, [], null));
        sortService.GetScrapersAsync(default).ReturnsForAnyArgs(new JavinizerScrapersResult(true, [], null));

        Assert.True(await state.EditModal.RescrapeWithAsync(["javdb"]));

        Assert.Equal("Fresh", state.EditModal.EditingMovie!.Maker);
        Assert.False(state.EditModal.IsDirty);
        await sortService.Received().RescrapeWithScrapersAsync(Arg.Any<int>(), "res-1", "ABC-123",
            Arg.Is<IReadOnlyList<string>>(l => l.SequenceEqual(new[] { "javdb" })), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task EditModal_LoadSources_KeepsEnabledScrapers_FailureOnlySetsError()
    {
        using var factory = new TestDbContextFactory();
        var (state, sortService) = CreateState(factory);
        state.EditModal.OpenEditModal("res-1", new MovieViewDto { Id = "ABC-123" });
        sortService.GetResultSourcesAsync(default, default!, default).ReturnsForAnyArgs(new JavinizerSourcesResult(false, null, "javinizer-go returned 404: not found"));
        sortService.GetScrapersAsync(default).ReturnsForAnyArgs(new JavinizerScrapersResult(true,
            [new ScraperInfoDto { Name = "dmm", Enabled = true }, new ScraperInfoDto { Name = "javdb", Enabled = false }], null));
        var result = new BatchFileResultDto { ResultId = "res-1", FieldSources = System.Text.Json.JsonDocument.Parse("""{"maker":"dmm"}""").RootElement };

        await state.EditModal.LoadSourcesAsync(result);

        Assert.Equal("javinizer-go returned 404: not found", state.EditModal.SourcesError);
        Assert.Empty(state.EditModal.Sources);
        Assert.Equal(["dmm"], state.EditModal.Scrapers.Select(s => s.Name));
        Assert.Equal("dmm", state.EditModal.FieldSources["maker"]);
        Assert.NotNull(state.EditModal.EditingMovie);
    }

    [Fact]
    public async Task EditModal_Save_KeepsMediaChangesMadeInTheDrawer_AndSendsCastCasTokens()
    {
        using var factory = new TestDbContextFactory();
        var (state, sortService) = CreateState(factory);
        var original = new MovieViewDto { Id = "ABC-123", Title = "Scraped", PosterUrl = "default.jpg", CastVersion = "cv1", Actresses = [new() { FirstName = "Yui", NameKey = "yui" }] };
        state.Session.JobData = new BatchJobResponseDto
        {
            Results = new() { ["/in/a.mp4"] = new() { ResultId = "res-1", Revision = 3, Movie = original } }
        };
        state.EditModal.OpenEditModal("res-1", original);
        state.EditModal.EditingMovie!.Title = "Edited";
        state.EditModal.AddActress(new ActressViewDto { FirstName = "Noa" });

        // A media action in the drawer (crop, poster pick, screenshot delete) refreshed JobData.
        state.Session.JobData = new BatchJobResponseDto
        {
            Results = new()
            {
                ["/in/a.mp4"] = new()
                {
                    ResultId = "res-1",
                    Revision = 5,
                    Movie = new MovieViewDto
                    {
                        Id = "ABC-123",
                        Title = "Scraped",
                        PosterUrl = "shot2.jpg",
                        CroppedPosterUrl = "crop.jpg",
                        ShouldCropPoster = false,
                        PosterCropBounds = new CropBoundsDto { X = 1, Y = 2, Width = 3, Height = 4 },
                        CoverUrl = "cover2.jpg",
                        ScreenshotUrls = ["shot2.jpg"],
                        CastVersion = "cv1",
                        Actresses = [new() { FirstName = "Yui", NameKey = "yui" }]
                    }
                }
            }
        };

        MovieViewDto? sent = null;
        IReadOnlyDictionary<string, ulong>? revisions = null;
        sortService.UpdateResultAsync(default, default!, default!, default, default).ReturnsForAnyArgs(ci =>
        {
            sent = ci.ArgAt<MovieViewDto>(2);
            revisions = ci.ArgAt<IReadOnlyDictionary<string, ulong>?>(4);
            return new OperationResult(true, null);
        });
        sortService.PollJobAsync(default, default, default).ReturnsForAnyArgs(new JavinizerBatchJobResult(true, new BatchJobResponseDto(), null));

        await state.EditModal.SaveEditedMovieAsync();

        Assert.Equal("Edited", sent!.Title);
        Assert.Equal(("shot2.jpg", "crop.jpg", false, "cover2.jpg"), (sent.PosterUrl, sent.CroppedPosterUrl, sent.ShouldCropPoster, sent.CoverUrl));
        Assert.Equal(3, sent.PosterCropBounds!.Width);
        Assert.Equal(["shot2.jpg"], sent.ScreenshotUrls);
        Assert.Equal("cv1", sent.CastVersion);
        Assert.Equal("yui", sent.Actresses![0].NameKey);
        Assert.Equal([new("res-1", 5UL)], revisions!);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EditModal_Save_AfterASourcePick_IsRefusedOnlyWhenTheMovieWasAlsoChangedElsewhere(bool changedElsewhere)
    {
        // #486: the pick reloads the job with its new revisions, so javinizer-go can't tell that the
        // rest of the buffer is older than an edit made there meanwhile.
        using var factory = new TestDbContextFactory();
        var (state, sortService) = CreateState(factory);
        static BatchJobResponseDto Job(ulong revision, string maker, string description) => new()
        {
            Results = new() { ["/in/a.mp4"] = new() { ResultId = "res-1", Revision = revision, Movie = new() { Id = "ABC-123", Maker = maker, Description = description } } }
        };
        state.Session.JobData = Job(3, "Old", "Scraped");
        state.EditModal.OpenEditModal("res-1", state.Session.JobData.Results!["/in/a.mp4"].Movie);
        state.EditModal.EditingMovie!.Title = "Mine";
        var reloaded = Job(5, "S1", changedElsewhere ? "Theirs" : "Scraped");
        sortService.OverrideFieldAsync(default, default!, default!, default!, default)
            .ReturnsForAnyArgs(new JavinizerFieldOverrideResult(true, new FieldOverrideResponseDto { Movie = reloaded.Results!["/in/a.mp4"].Movie }, null));
        sortService.PollJobAsync(default, default, default).ReturnsForAnyArgs(new JavinizerBatchJobResult(true, reloaded, null));
        sortService.UpdateResultAsync(default, default!, default!, default, default).ReturnsForAnyArgs(new OperationResult(true, null));
        Assert.True(await state.EditModal.ApplyFieldOverrideAsync("maker", "dmm"));

        await state.EditModal.SaveEditedMovieAsync();

        await sortService.ReceivedWithAnyArgs(changedElsewhere ? 0 : 1).UpdateResultAsync(default, default!, default!, default, default);
        Assert.Equal(changedElsewhere ? MovieEditModalState.ChangedElsewhereMessage : null, state.EditModal.EditModalError);
        Assert.Equal(changedElsewhere ? "Mine" : null, state.EditModal.EditingMovie?.Title);
        Assert.False(state.EditModal.SavingMovie);

        if (!changedElsewhere) return;

        // Nor after a long disconnect: the revisions kept through it are already those of the other edit.
        var kept = state.EditModal.Edited!;
        state.EditModal.LoadBuffer = _ => new MovieViewDto { Id = "ABC-123", Title = "Mine" };
        state.EditModal.ReopenEditModal(kept, state.Session.JobData!.Results!["/in/a.mp4"].Movie!);
        await state.EditModal.SaveEditedMovieAsync();
        await sortService.DidNotReceiveWithAnyArgs().UpdateResultAsync(default, default!, default!, default, default);
        Assert.Equal(MovieEditModalState.ChangedElsewhereMessage, state.EditModal.EditModalError);
        Assert.Equal(kept, state.EditModal.Edited);
        state.EditModal.LoadBuffer = null;

        // Opening the editor again loads the other edit, and saving works.
        state.EditModal.CloseEditModal();
        state.EditModal.OpenEditModal("res-1", state.Session.JobData!.Results!["/in/a.mp4"].Movie);
        await state.EditModal.SaveEditedMovieAsync();
        await sortService.Received(1).UpdateResultAsync(Arg.Any<int>(), "res-1", Arg.Is<MovieViewDto>(m => m.Description == "Theirs"),
            Arg.Any<CancellationToken>(), Arg.Any<IReadOnlyDictionary<string, ulong>?>());
    }

    [Theory]
    [InlineData("actresses", "cv2")]
    [InlineData("maker", "cv1")]
    public async Task EditModal_Save_AfterASourcePick_SendsTheCastVersionOfTheCastInTheEditor(string field, string expected)
    {
        using var factory = new TestDbContextFactory();
        var (state, sortService) = CreateState(factory);
        state.EditModal.OpenEditModal("res-1", new MovieViewDto { Id = "ABC-123", CastVersion = "cv1", Actresses = [new() { FirstName = "Yui" }] });
        sortService.OverrideFieldAsync(default, default!, default!, default!, default).ReturnsForAnyArgs(new JavinizerFieldOverrideResult(true,
            new FieldOverrideResponseDto { Movie = new() { Id = "ABC-123", CastVersion = "cv2", Actresses = [new() { FirstName = "Noa" }] } }, null));
        sortService.PollJobAsync(default, default, default).ReturnsForAnyArgs(new JavinizerBatchJobResult(true, new BatchJobResponseDto(), null));
        sortService.UpdateResultAsync(default, default!, default!, default, default).ReturnsForAnyArgs(new OperationResult(true, null));
        Assert.True(await state.EditModal.ApplyFieldOverrideAsync(field, "dmm"));

        await state.EditModal.SaveEditedMovieAsync();

        await sortService.Received(1).UpdateResultAsync(Arg.Any<int>(), "res-1", Arg.Is<MovieViewDto>(m => m.CastVersion == expected),
            Arg.Any<CancellationToken>(), Arg.Any<IReadOnlyDictionary<string, ulong>?>());
    }

    private static BatchFileResultDto EditorPart(string id, ulong revision, MovieViewDto movie) =>
        new() { ResultId = id, MovieId = "ABC-123", Revision = revision, Movie = movie };

    private static BatchJobResponseDto EditorJob(params BatchFileResultDto[] parts) => new() { Results = parts.ToDictionary(p => p.ResultId) };

    /// <summary>Picks a source for the maker; the job reloaded after it is <paramref name="reloaded"/>.</summary>
    private static async Task PickMakerAsync(TorrentSortWizardState state, ITorrentSortService sortService, BatchJobResponseDto reloaded)
    {
        sortService.OverrideFieldAsync(default, default!, default!, default!, default).ReturnsForAnyArgs(
            new JavinizerFieldOverrideResult(true, new FieldOverrideResponseDto { Movie = reloaded.Results!["res-1"].Movie }, null));
        sortService.PollJobAsync(default, default, default).ReturnsForAnyArgs(new JavinizerBatchJobResult(true, reloaded, null));
        sortService.UpdateResultAsync(default, default!, default!, default, default).ReturnsForAnyArgs(new OperationResult(true, null));
        Assert.True(await state.EditModal.ApplyFieldOverrideAsync("maker", "dmm"));
    }

    [Theory]
    [InlineData("Yui")] // the same name on another entry of javinizer-go's catalog
    [InlineData("Noa")]
    public async Task EditModal_Save_WhenJavinizerUpdatedTheCastItself_SendsThatCastUnlessItWasEditedHere(string newName)
    {
        using var factory = new TestDbContextFactory();
        var (state, sortService) = CreateState(factory);
        state.Session.JobData = EditorJob(EditorPart("res-1", 3, new() { Id = "ABC-123", CastVersion = "cv1", Actresses = [new() { Id = 1, FirstName = "Yui" }] }));
        state.EditModal.OpenEditModal("res-1", state.Session.JobData.Results!["res-1"].Movie);
        state.EditModal.EditingMovie!.Title = "Mine";
        await PickMakerAsync(state, sortService, EditorJob(EditorPart("res-1", 4,
            new() { Id = "ABC-123", Maker = "S1", CastVersion = "cv2", Actresses = [new() { Id = 2, FirstName = newName }] })));
        // A long disconnect now must not take it for a change made elsewhere either.
        Assert.Equal(("cv2", false), (state.EditModal.Edited!.CastVersion, state.EditModal.Edited.ChangedElsewhere));

        await state.EditModal.SaveEditedMovieAsync();

        await sortService.Received(1).UpdateResultAsync(Arg.Any<int>(), "res-1",
            Arg.Is<MovieViewDto>(m => m.Title == "Mine" && m.CastVersion == "cv2" && m.Actresses!.Single().Id == 2),
            Arg.Any<CancellationToken>(), Arg.Any<IReadOnlyDictionary<string, ulong>?>());
    }

    [Fact]
    public async Task EditModal_Save_IsRefused_WhenTheCastWasEditedHereAndChangedElsewhere()
    {
        using var factory = new TestDbContextFactory();
        var (state, sortService) = CreateState(factory);
        state.Session.JobData = EditorJob(EditorPart("res-1", 3, new() { Id = "ABC-123", Actresses = [new() { FirstName = "Yui" }] }));
        state.EditModal.OpenEditModal("res-1", state.Session.JobData.Results!["res-1"].Movie);
        state.EditModal.AddActress(new() { FirstName = "Mia" });
        await PickMakerAsync(state, sortService, EditorJob(EditorPart("res-1", 4, new() { Id = "ABC-123", Maker = "S1", Actresses = [new() { FirstName = "Noa" }] })));

        await state.EditModal.SaveEditedMovieAsync();

        await sortService.DidNotReceiveWithAnyArgs().UpdateResultAsync(default, default!, default!, default, default);
        Assert.Equal(MovieEditModalState.ChangedElsewhereMessage, state.EditModal.EditModalError);
    }

    [Theory]
    [InlineData("Scraped", true)]
    [InlineData("Theirs", false)]
    public async Task EditModal_Save_IsRefused_WhenAnotherPartWasChangedElsewhere(string otherPartsLabel, bool saves)
    {
        using var factory = new TestDbContextFactory();
        var (state, sortService) = CreateState(factory);
        // The parts may differ from the start.
        state.Session.JobData = EditorJob(EditorPart("res-1", 3, new() { Id = "ABC-123" }), EditorPart("res-2", 3, new() { Id = "ABC-123", Label = "Scraped" }));
        state.EditModal.OpenEditModal("res-1", state.Session.JobData.Results!["res-1"].Movie);
        await PickMakerAsync(state, sortService, EditorJob(
            EditorPart("res-1", 4, new() { Id = "ABC-123", Maker = "S1" }), EditorPart("res-2", 4, new() { Id = "ABC-123", Label = otherPartsLabel })));

        await state.EditModal.SaveEditedMovieAsync();

        await sortService.ReceivedWithAnyArgs(saves ? 1 : 0).UpdateResultAsync(default, default!, default!, default, default);
        Assert.Equal(saves ? null : MovieEditModalState.ChangedElsewhereMessage, state.EditModal.EditModalError);
    }

    [Fact]
    public async Task EditModal_Save_WorksAfterAMediaActionMadeAllPartsTheSameAndASourcePickChangedOne()
    {
        using var factory = new TestDbContextFactory();
        var (state, sortService) = CreateState(factory);
        state.Session.JobData = EditorJob(EditorPart("res-1", 3, new() { Id = "ABC-123" }), EditorPart("res-2", 3, new() { Id = "ABC-123", Label = "Scraped" }));
        state.EditModal.OpenEditModal("res-1", state.Session.JobData.Results!["res-1"].Movie);
        state.Session.JobData = EditorJob(EditorPart("res-1", 4, new() { Id = "ABC-123" }), EditorPart("res-2", 4, new() { Id = "ABC-123" }));
        await PickMakerAsync(state, sortService, EditorJob(EditorPart("res-1", 5, new() { Id = "ABC-123", Maker = "S1" }), EditorPart("res-2", 4, new() { Id = "ABC-123" })));

        await state.EditModal.SaveEditedMovieAsync();

        await sortService.ReceivedWithAnyArgs(1).UpdateResultAsync(default, default!, default!, default, default);
    }

    [Fact]
    public async Task EditModal_Save_AfterAFailedReload_LoadsTheJobAgainFirst()
    {
        using var factory = new TestDbContextFactory();
        var (state, sortService) = CreateState(factory);
        state.Session.JobData = EditorJob(EditorPart("res-1", 3, new() { Id = "ABC-123" }));
        state.EditModal.OpenEditModal("res-1", state.Session.JobData.Results!["res-1"].Movie);
        var picked = EditorJob(EditorPart("res-1", 4, new() { Id = "ABC-123", Maker = "S1" }));
        sortService.OverrideFieldAsync(default, default!, default!, default!, default).ReturnsForAnyArgs(
            new JavinizerFieldOverrideResult(true, new FieldOverrideResponseDto { Movie = picked.Results!["res-1"].Movie }, null));
        sortService.UpdateResultAsync(default, default!, default!, default, default).ReturnsForAnyArgs(new OperationResult(true, null));
        sortService.PollJobAsync(default, default, default).ReturnsForAnyArgs(new JavinizerBatchJobResult(false, null, "unreachable"));
        Assert.True(await state.EditModal.ApplyFieldOverrideAsync("maker", "dmm"));

        await state.EditModal.SaveEditedMovieAsync();
        await sortService.DidNotReceiveWithAnyArgs().UpdateResultAsync(default, default!, default!, default, default);
        Assert.Equal(MovieEditModalState.ReloadFailedMessage, state.EditModal.EditModalError);

        sortService.PollJobAsync(default, default, default).ReturnsForAnyArgs(new JavinizerBatchJobResult(true, picked, null));
        await state.EditModal.SaveEditedMovieAsync();
        await sortService.Received(1).UpdateResultAsync(Arg.Any<int>(), "res-1", Arg.Is<MovieViewDto>(m => m.Maker == "S1"),
            Arg.Any<CancellationToken>(), Arg.Is<IReadOnlyDictionary<string, ulong>?>(r => r!["res-1"] == 4));
    }

    [Fact]
    public async Task EditModal_Save_IsDropped_WhenAnotherResultIsOpenedBeforeItIsSent()
    {
        using var factory = new TestDbContextFactory();
        var (state, sortService) = CreateState(factory);
        var job = EditorJob(EditorPart("res-1", 3, new() { Id = "ABC-123" }), new() { ResultId = "res-2", MovieId = "XYZ-9", Revision = 3, Movie = new() { Id = "XYZ-9" } });
        state.Session.JobData = job;
        state.Session.JobDataOutdated = true;
        var gate = new TaskCompletionSource<JavinizerBatchJobResult>();
        sortService.PollJobAsync(default, default, default).ReturnsForAnyArgs(_ => gate.Task);
        state.EditModal.OpenEditModal("res-1", job.Results!["res-1"].Movie);

        var saving = state.EditModal.SaveEditedMovieAsync();
        state.EditModal.CloseEditModal();
        state.EditModal.OpenEditModal("res-2", job.Results["res-2"].Movie);
        gate.SetResult(new JavinizerBatchJobResult(true, job, null));
        await saving;

        await sortService.DidNotReceiveWithAnyArgs().UpdateResultAsync(default, default!, default!, default, default);
        Assert.Equal("res-2", state.EditModal.EditingResultId);
        Assert.False(state.EditModal.SavingMovie);
    }

    [Fact]
    public async Task EditModal_FieldOverride_RefreshesJobData()
    {
        using var factory = new TestDbContextFactory();
        var (state, sortService) = CreateState(factory);
        state.EditModal.OpenEditModal("res-1", new MovieViewDto { Id = "ABC-123", Maker = "Old" });
        sortService.OverrideFieldAsync(default, default!, default!, default!, default).ReturnsForAnyArgs(new JavinizerFieldOverrideResult(true,
            new FieldOverrideResponseDto { Movie = new MovieViewDto { Maker = "S1" } }, null));
        sortService.PollJobAsync(default, default, default).ReturnsForAnyArgs(new JavinizerBatchJobResult(true, new BatchJobResponseDto { Id = "fresh" }, null));

        await state.EditModal.ApplyFieldOverrideAsync("maker", "dmm");

        Assert.Equal("fresh", state.Session.JobData!.Id);
    }

    [Fact]
    public void EditModal_RequestClose_WhenDirtyAsksFirst()
    {
        using var factory = new TestDbContextFactory();
        var (state, _) = CreateState(factory);
        state.EditModal.OpenEditModal("res-1", new MovieViewDto { Id = "ABC-123" });

        state.EditModal.RequestClose();
        Assert.Null(state.EditModal.EditingMovie); // clean: closes at once

        state.EditModal.OpenEditModal("res-1", new MovieViewDto { Id = "ABC-123" });
        state.EditModal.MarkDirty();
        state.EditModal.RequestClose();
        Assert.NotNull(state.EditModal.EditingMovie);
        Assert.True(state.EditModal.ConfirmingDiscard);

        state.EditModal.RequestClose(); // Esc again = discard
        Assert.Null(state.EditModal.EditingMovie);
    }

    [Fact]
    public async Task StartCleanupPreviewAsync_Success_PopulatesPreview()
    {
        using var factory = new TestDbContextFactory();
        var (state, sortService) = CreateState(factory);

        sortService.PreviewCleanupAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(new TorrentCleanupPreviewResult(true, "/scratch/ABC-123", ["movie.mp4", "ad.txt"], null));

        await state.Cleanup.StartCleanupPreviewAsync();

        Assert.False(state.Cleanup.PreviewingCleanup);
        Assert.Null(state.Cleanup.CleanupPreviewError);
        Assert.Equal("/scratch/ABC-123", state.Cleanup.CleanupPreviewResolvedPath);
        Assert.Equal(["movie.mp4", "ad.txt"], state.Cleanup.CleanupPreviewEntries);
        Assert.True(state.Cleanup.CleanupPreviewActive);
    }

    [Fact]
    public async Task StartCleanupPreviewAsync_Failure_SetsError()
    {
        using var factory = new TestDbContextFactory();
        var (state, sortService) = CreateState(factory);

        sortService.PreviewCleanupAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(new TorrentCleanupPreviewResult(false, null, null, "No source path is known for this torrent."));

        await state.Cleanup.StartCleanupPreviewAsync();

        Assert.Equal("No source path is known for this torrent.", state.Cleanup.CleanupPreviewError);
        Assert.Null(state.Cleanup.CleanupPreviewEntries);
    }

    [Fact]
    public void CancelCleanupPreview_ClearsPreviewState()
    {
        using var factory = new TestDbContextFactory();
        var (state, _) = CreateState(factory);

        typeof(CleanupStep).GetProperty(nameof(state.Cleanup.CleanupPreviewActive))!.SetValue(state.Cleanup, true);
        typeof(CleanupStep).GetProperty(nameof(state.Cleanup.CleanupPreviewEntries))!.SetValue(state.Cleanup, new List<string> { "movie.mp4" });

        state.Cleanup.CancelCleanupPreview();

        Assert.False(state.Cleanup.CleanupPreviewActive);
        Assert.Null(state.Cleanup.CleanupPreviewEntries);
        Assert.Null(state.Cleanup.CleanupPreviewError);
    }

    [Fact]
    public async Task ConfirmCleanupAsync_Success_SetsCleanupSucceeded_AndClearsPreview()
    {
        using var factory = new TestDbContextFactory();
        var (state, sortService) = CreateState(factory);

        sortService.PreviewCleanupAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(new TorrentCleanupPreviewResult(true, "/scratch/ABC-123", ["movie.mp4"], null));
        await state.Cleanup.StartCleanupPreviewAsync();

        sortService.CleanupSourceAsync(Arg.Any<int>(), Arg.Any<TorrentCleanupWarning?>(), Arg.Any<CancellationToken>())
            .Returns(new TorrentCleanupResult(true, null));

        await state.Cleanup.ConfirmCleanupAsync();

        Assert.True(state.Cleanup.CleanupSucceeded);
        Assert.False(state.Cleanup.CleaningUp);
        Assert.False(state.Cleanup.CleanupPreviewActive);
        Assert.Null(state.Cleanup.CleanupPreviewEntries);
    }

    [Fact]
    public async Task ConfirmCleanupAsync_Failure_SetsError_KeepsPreview()
    {
        using var factory = new TestDbContextFactory();
        var (state, sortService) = CreateState(factory);

        sortService.PreviewCleanupAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(new TorrentCleanupPreviewResult(true, "/scratch/ABC-123", ["movie.mp4"], null));
        await state.Cleanup.StartCleanupPreviewAsync();

        sortService.CleanupSourceAsync(Arg.Any<int>(), Arg.Any<TorrentCleanupWarning?>(), Arg.Any<CancellationToken>())
            .Returns(new TorrentCleanupResult(false, "qBittorrent failed to delete the torrent."));

        await state.Cleanup.ConfirmCleanupAsync();

        Assert.False(state.Cleanup.CleanupSucceeded);
        Assert.Equal("qBittorrent failed to delete the torrent.", state.Cleanup.CleanupError);
        Assert.True(state.Cleanup.CleanupPreviewActive);
    }

    [Fact]
    public async Task ConfirmCleanupAsync_TorrentAddedOutsideJavbuddy_NeedsTheExtraAcknowledgement()
    {
        using var factory = new TestDbContextFactory();
        var (state, sortService) = CreateState(factory);
        state.Session.Torrent = new TorrentDownload { MovieCode = "ABC-123", AddedOutsideJavbuddy = true };

        sortService.PreviewCleanupAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(new TorrentCleanupPreviewResult(true, "/scratch/ABC-123", ["movie.mp4"], null));
        sortService.CleanupSourceAsync(Arg.Any<int>(), Arg.Any<TorrentCleanupWarning?>(), Arg.Any<CancellationToken>())
            .Returns(new TorrentCleanupResult(true, null));
        await state.Cleanup.StartCleanupPreviewAsync();

        Assert.True(state.Cleanup.RequiresExternalAcknowledgement);
        Assert.False(state.Cleanup.CanConfirmCleanup);
        await state.Cleanup.ConfirmCleanupAsync();
        await sortService.DidNotReceiveWithAnyArgs().CleanupSourceAsync(default, default, default);

        state.Cleanup.ExternalTorrentAcknowledged = true;
        await state.Cleanup.ConfirmCleanupAsync();

        await sortService.Received(1).CleanupSourceAsync(Arg.Any<int>(), Arg.Any<TorrentCleanupWarning?>(), Arg.Any<CancellationToken>());
        Assert.True(state.Cleanup.CleanupSucceeded);
    }

    [Fact]
    public void CancelCleanupPreview_ResetsTheExtraAcknowledgement()
    {
        using var factory = new TestDbContextFactory();
        var (state, _) = CreateState(factory);
        state.Session.Torrent = new TorrentDownload { MovieCode = "ABC-123", AddedOutsideJavbuddy = true };
        state.Cleanup.ExternalTorrentAcknowledged = true;

        state.Cleanup.CancelCleanupPreview();

        Assert.False(state.Cleanup.ExternalTorrentAcknowledged);
    }

    [Fact]
    public void CanConfirmCleanup_GrabbedTorrent_NeedsNoAcknowledgement()
    {
        using var factory = new TestDbContextFactory();
        var (state, _) = CreateState(factory);
        state.Session.Torrent = new TorrentDownload { MovieCode = "ABC-123" };

        Assert.False(state.Cleanup.RequiresExternalAcknowledgement);
        Assert.True(state.Cleanup.CanConfirmCleanup);
    }

    private static void SeedJobDataWithMovie(TorrentSortWizardState state, MovieViewDto movie)
    {
        state.Session.JobData = new BatchJobResponseDto
        {
            Id = "job-123",
            Results = new Dictionary<string, BatchFileResultDto>
            {
                ["res-1"] = new() { ResultId = "res-1", FilePath = "/path/1.mp4", Status = JavinizerJobStatus.Completed, Movie = movie }
            }
        };
    }

    [Fact]
    public async Task SetPosterFromScreenshotAsync_Success_UpdatesPosterAndRefreshes()
    {
        // follow-up: SetPosterFromScreenshotAsync now calls javinizer-go's dedicated
        // poster-from-url endpoint (not the generic whole-movie PATCH) — confirmed against a real
        // javinizer-go instance that the generic PATCH leaves CroppedPosterUrl stale, which is what
        // javinizer-go's own review UI actually displays.
        using var factory = new TestDbContextFactory();
        var (state, sortService) = CreateState(factory);

        var original = new MovieViewDto { Id = "ABC-123", ScreenshotUrls = ["shot1.jpg", "shot2.jpg"] };
        SeedJobDataWithMovie(state, original);

        sortService.SetPosterFromUrlAsync(Arg.Any<int>(), "res-1", "shot2.jpg", Arg.Any<CancellationToken>())
            .Returns(new OperationResult(true, null));
        sortService.PollJobAsync(Arg.Any<int>(), true, Arg.Any<CancellationToken>())
            .Returns(new JavinizerBatchJobResult(true, new BatchJobResponseDto { Id = "job-456" }, null));

        await state.Review.SetPosterFromScreenshotAsync("res-1", "shot2.jpg");

        await sortService.Received(1).SetPosterFromUrlAsync(state.TorrentDownloadId, "res-1", "shot2.jpg", Arg.Any<CancellationToken>());
        Assert.Empty(state.Review.UpdatingScreenshots);
        Assert.Null(state.Session.ReviewError);
        Assert.Equal("job-456", state.JobData!.Id); // RefreshJobDataAsync re-polled and replaced JobData
        await sortService.Received(1).PollJobAsync(state.TorrentDownloadId, true, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SetCoverFromScreenshotAsync_Success_UpdatesCoverAndRefreshes()
    {
        using var factory = new TestDbContextFactory();
        var (state, sortService) = CreateState(factory);

        var original = new MovieViewDto { Id = "ABC-123", ScreenshotUrls = ["shot1.jpg", "shot2.jpg"] };
        SeedJobDataWithMovie(state, original);

        MovieViewDto? sentClone = null;
        sortService.UpdateResultAsync(Arg.Any<int>(), "res-1", Arg.Any<MovieViewDto>(), Arg.Any<CancellationToken>())
            .Returns(callInfo =>
            {
                sentClone = callInfo.Arg<MovieViewDto>();
                return new OperationResult(true, null);
            });
        sortService.PollJobAsync(Arg.Any<int>(), true, Arg.Any<CancellationToken>())
            .Returns(new JavinizerBatchJobResult(true, new BatchJobResponseDto { Id = "job-456" }, null));

        await state.Review.SetCoverFromScreenshotAsync("res-1", "shot1.jpg");

        Assert.Equal("shot1.jpg", sentClone!.CoverUrl);
        Assert.Null(original.CoverUrl);
        Assert.Empty(state.Review.UpdatingScreenshots);
        Assert.Null(state.Session.ReviewError);
    }

    [Fact]
    public async Task SetPosterFromScreenshotAsync_UsesDedicatedEndpoint_NotGenericMoviePatch()
    {
        // follow-up: confirmed directly against a real javinizer-go instance that the
        // generic whole-movie PATCH (UpdateResultAsync) leaves CroppedPosterUrl stale even after
        // clearing ShouldCropPoster — javinizer-go's own review UI displays CroppedPosterUrl in
        // preference to PosterUrl, so the pick looked like it "didn't work" there. javinizer-go's own
        // poster-from-url endpoint downloads the image server-side and regenerates CroppedPosterUrl
        // (and clears ShouldCropPoster/crop geometry itself), so Javbuddy no longer needs to — or
        // even can — clear ShouldCropPoster client-side for a poster pick.
        using var factory = new TestDbContextFactory();
        var (state, sortService) = CreateState(factory);

        var original = new MovieViewDto { Id = "ABC-123", ScreenshotUrls = ["shot1.jpg", "shot2.jpg"], ShouldCropPoster = true };
        SeedJobDataWithMovie(state, original);

        sortService.SetPosterFromUrlAsync(Arg.Any<int>(), "res-1", "shot2.jpg", Arg.Any<CancellationToken>())
            .Returns(new OperationResult(true, null));
        sortService.PollJobAsync(Arg.Any<int>(), true, Arg.Any<CancellationToken>())
            .Returns(new JavinizerBatchJobResult(true, new BatchJobResponseDto { Id = "job-456" }, null));

        await state.Review.SetPosterFromScreenshotAsync("res-1", "shot2.jpg");

        await sortService.Received(1).SetPosterFromUrlAsync(state.TorrentDownloadId, "res-1", "shot2.jpg", Arg.Any<CancellationToken>());
        await sortService.DidNotReceive().UpdateResultAsync(Arg.Any<int>(), Arg.Any<string>(), Arg.Any<MovieViewDto>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SetCoverFromScreenshotAsync_LeavesShouldCropPosterUntouched()
    {
        // Unlike SetPosterFromScreenshotAsync, cover/fanart has no crop concept in javinizer-go, so
        // this action must not touch ShouldCropPoster at all.
        using var factory = new TestDbContextFactory();
        var (state, sortService) = CreateState(factory);

        var original = new MovieViewDto { Id = "ABC-123", ScreenshotUrls = ["shot1.jpg", "shot2.jpg"], ShouldCropPoster = true };
        SeedJobDataWithMovie(state, original);

        MovieViewDto? sentClone = null;
        sortService.UpdateResultAsync(Arg.Any<int>(), "res-1", Arg.Any<MovieViewDto>(), Arg.Any<CancellationToken>())
            .Returns(callInfo =>
            {
                sentClone = callInfo.Arg<MovieViewDto>();
                return new OperationResult(true, null);
            });
        sortService.PollJobAsync(Arg.Any<int>(), true, Arg.Any<CancellationToken>())
            .Returns(new JavinizerBatchJobResult(true, new BatchJobResponseDto { Id = "job-456" }, null));

        await state.Review.SetCoverFromScreenshotAsync("res-1", "shot1.jpg");

        Assert.NotNull(sentClone);
        Assert.True(sentClone!.ShouldCropPoster);
    }

    [Fact]
    public async Task RemoveScreenshotAsync_Success_RemovesUrlFromCloneAndRefreshes()
    {
        using var factory = new TestDbContextFactory();
        var (state, sortService) = CreateState(factory);

        var original = new MovieViewDto { Id = "ABC-123", ScreenshotUrls = ["shot1.jpg", "shot2.jpg"] };
        SeedJobDataWithMovie(state, original);

        MovieViewDto? sentClone = null;
        sortService.UpdateResultAsync(Arg.Any<int>(), "res-1", Arg.Any<MovieViewDto>(), Arg.Any<CancellationToken>())
            .Returns(callInfo =>
            {
                sentClone = callInfo.Arg<MovieViewDto>();
                return new OperationResult(true, null);
            });
        sortService.PollJobAsync(Arg.Any<int>(), true, Arg.Any<CancellationToken>())
            .Returns(new JavinizerBatchJobResult(true, new BatchJobResponseDto { Id = "job-456" }, null));

        await state.Review.RemoveScreenshotAsync("res-1", "shot1.jpg");

        Assert.NotNull(sentClone);
        Assert.DoesNotContain("shot1.jpg", sentClone!.ScreenshotUrls!);
        Assert.Contains("shot2.jpg", sentClone.ScreenshotUrls!);
        Assert.Equal(2, original.ScreenshotUrls!.Count); // original list untouched
        Assert.Empty(state.Review.UpdatingScreenshots);
    }

    [Fact]
    public async Task SetPosterFromScreenshotAsync_Failure_SetsReviewErrorAndClearsBusyKey_WithoutRefreshing()
    {
        using var factory = new TestDbContextFactory();
        var (state, sortService) = CreateState(factory);

        var original = new MovieViewDto { Id = "ABC-123", ScreenshotUrls = ["shot1.jpg"] };
        SeedJobDataWithMovie(state, original);

        sortService.SetPosterFromUrlAsync(Arg.Any<int>(), "res-1", "shot1.jpg", Arg.Any<CancellationToken>())
            .Returns(new OperationResult(false, "javinizer-go rejected the update"));

        await state.Review.SetPosterFromScreenshotAsync("res-1", "shot1.jpg");

        Assert.Equal("javinizer-go rejected the update", state.Session.ReviewError);
        Assert.Empty(state.Review.UpdatingScreenshots);
        Assert.Equal("job-123", state.JobData!.Id); // unchanged — RefreshJobDataAsync was never called
        await sortService.DidNotReceive().PollJobAsync(Arg.Any<int>(), true, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RemoveScreenshotAsync_Failure_SetsReviewErrorAndClearsBusyKey()
    {
        using var factory = new TestDbContextFactory();
        var (state, sortService) = CreateState(factory);

        var original = new MovieViewDto { Id = "ABC-123", ScreenshotUrls = ["shot1.jpg"] };
        SeedJobDataWithMovie(state, original);

        sortService.UpdateResultAsync(Arg.Any<int>(), "res-1", Arg.Any<MovieViewDto>(), Arg.Any<CancellationToken>())
            .Returns(new OperationResult(false, null));

        await state.Review.RemoveScreenshotAsync("res-1", "shot1.jpg");

        Assert.Equal("Failed to update screenshot.", state.Session.ReviewError);
        Assert.Empty(state.Review.UpdatingScreenshots);
    }

    [Fact]
    public async Task SetPosterFromScreenshotAsync_TracksBusyKeyWhileInFlight()
    {
        using var factory = new TestDbContextFactory();
        var (state, sortService) = CreateState(factory);

        var original = new MovieViewDto { Id = "ABC-123", ScreenshotUrls = ["shot1.jpg"] };
        SeedJobDataWithMovie(state, original);

        var tcs = new TaskCompletionSource<OperationResult>();
        sortService.SetPosterFromUrlAsync(Arg.Any<int>(), "res-1", "shot1.jpg", Arg.Any<CancellationToken>())
            .Returns(tcs.Task);
        sortService.PollJobAsync(Arg.Any<int>(), true, Arg.Any<CancellationToken>())
            .Returns(new JavinizerBatchJobResult(true, new BatchJobResponseDto { Id = "job-456" }, null));

        var actionTask = state.Review.SetPosterFromScreenshotAsync("res-1", "shot1.jpg");

        Assert.Contains("res-1:shot1.jpg", state.Review.UpdatingScreenshots);

        tcs.SetResult(new OperationResult(true, null));
        await actionTask;

        Assert.Empty(state.Review.UpdatingScreenshots);
    }

    [Fact]
    public async Task ScreenshotAction_UnknownResultId_NoOps()
    {
        using var factory = new TestDbContextFactory();
        var (state, sortService) = CreateState(factory);

        var original = new MovieViewDto { Id = "ABC-123", ScreenshotUrls = ["shot1.jpg"] };
        SeedJobDataWithMovie(state, original);

        await state.Review.SetPosterFromScreenshotAsync("missing-result", "shot1.jpg");

        await sortService.DidNotReceive().SetPosterFromUrlAsync(Arg.Any<int>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
        Assert.Empty(state.Review.UpdatingScreenshots);
        Assert.Null(state.Session.ReviewError);
    }

    [Theory]
    [InlineData("/path/to/movie.mp4", "movie.mp4")]
    [InlineData("C:\\path\\to\\movie.mp4", "movie.mp4")]
    [InlineData("single.mkv", "single.mkv")]
    [InlineData("", "Unknown file")]
    [InlineData(null, "Unknown file")]
    public void GetFileName_ExtractsName(string? path, string expected)
    {
        Assert.Equal(expected, TorrentSortPreviewHelper.GetFileName(path));
    }

}
