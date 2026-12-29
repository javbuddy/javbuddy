using Javbuddy.Models;
using Javbuddy.Services.Ffmpeg;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Movies;
using Javbuddy.Services.R18Dev;
using Javbuddy.Services.Torrents;
using Javbuddy.Services.Torrents.SortWizard;
using Javbuddy.Services.VrMerge;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using NSubstitute;

namespace Javbuddy.Tests.Services.Torrents.SortWizard;

/// <summary>javinizer-go sees the download in /jav, Javbuddy in a temp folder.</summary>
public sealed class SortPlanServiceTests : IDisposable
{
    private readonly TestDbContextFactory factory = new();
    private readonly string folder = Directory.CreateTempSubdirectory("javbuddy-sortplan-").FullName;
    private readonly ITorrentSortService sortService = SortPageFixture.CreateSortService();
    private readonly IVrMergeService mergeService = Substitute.For<IVrMergeService>();
    private readonly IFfmpegBinaryResolver ffmpeg = Substitute.For<IFfmpegBinaryResolver>();
    private readonly SortPlanService service;
    private List<string>? files;
    private IReadOnlyDictionary<string, string>? codes;

    public SortPlanServiceTests()
    {
        ffmpeg.IsAvailable.Returns(true);
        var pathMapping = Substitute.For<IPathMappingService>();
        pathMapping.TranslateFromJavinizerAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call => call.Arg<string>().Replace("/jav", folder));
        sortService.StartBatchScrapeAsync(Arg.Any<int>(), Arg.Do<List<string>>(f => files = f), "/media", Arg.Do<IReadOnlyDictionary<string, string>?>(c => codes = c), Arg.Any<CancellationToken>())
            .Returns(new TorrentBatchScrapeStartResult(true, "job-1", null));
        service = new SortPlanService(factory, sortService, pathMapping, mergeService, ffmpeg,
            new LibraryCodeMatcher(new R18DevLibrarySnapshotCache(factory, TimeProvider.System, TestServices.MovieChangeNotifier())));
    }

    public void Dispose()
    {
        factory.Dispose();
        Directory.Delete(folder, recursive: true);
    }

    private FileInfoDto Video(string name, int size = 10, bool exists = true)
    {
        if (exists) File.WriteAllBytes(Path.Combine(folder, name), new byte[size]);
        return new FileInfoDto { Name = name, Path = $"/jav/{name}", Size = size };
    }

    private async Task<int> DownloadAsync(SortStage? queued = null)
    {
        var torrent = new TorrentDownload { Movie = new Movie { Code = "ABCD-123" }, MovieCode = "ABCD-123" };
        await factory.AddAsync(torrent);
        if (queued is not null) await factory.AddAsync(new QueuedSort { TorrentDownloadId = torrent.Id, Destination = "/media", Stage = queued.Value });
        return torrent.Id;
    }

    private async Task<List<TorrentMerge>> MergesAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        return await db.TorrentMerges.Include(m => m.Parts).AsNoTracking().ToListAsync();
    }

    [Fact]
    public async Task FindTracked_AnswersByTheCodeAskedFor()
    {
        await factory.AddAsync(new Movie { Code = "ABCD-123" });

        var tracked = await service.FindTrackedAsync(["ABCD-00123", "abcd-00123", "WXYZ-001"]);

        Assert.Equal("ABCD-123", Assert.Single(tracked).Value.Code);
        Assert.True(tracked.ContainsKey("ABCD-00123"));
    }

    [Fact]
    public async Task LookUp_WithParts_GivesJavinizerTheFutureFile_AndPlansTheMerge()
    {
        var id = await DownloadAsync(SortStage.Failed);
        FileInfoDto second = Video("p2.mp4"), first = Video("p1.mp4", 20);
        SortPlanMovie[] movies = [new("ABCD-123", false, [first, second], "DEMO-1"), new("EFGH-456", true, [Video("x.mp4")], null), new("IJKL-789", false, [Video("IJKL-789.mp4")], null)];

        Assert.True((await service.LookUpAsync(id, movies, "/media")).Success);
        // Looking up again replaces the plan.
        Assert.True((await service.LookUpAsync(id, movies, "/media")).Success);

        Assert.Equal(["/jav/ABCD-123.mp4", "/jav/x.mp4", "/jav/IJKL-789.mp4"], files);
        Assert.Equal([new("/jav/ABCD-123.mp4", "ABCD-123"), new("/jav/x.mp4", "EFGH-456")], codes!);
        var merge = Assert.Single(await MergesAsync());
        Assert.Equal((Path.Combine(folder, "ABCD-123.mp4"), "DEMO-1"), (merge.OutputPath, merge.ChapterName));
        Assert.Equal([(Path.Combine(folder, "p1.mp4"), 20L), (Path.Combine(folder, "p2.mp4"), 10L)], merge.Parts.OrderBy(p => p.Position).Select(p => (p.Path, p.Size)));
        await using var db = await factory.CreateDbContextAsync();
        Assert.False(await db.QueuedSorts.AnyAsync());

        var planned = await service.GetPlannedMergesAsync(id, files!);
        Assert.Equal(["/jav/ABCD-123.mp4"], planned.Keys);
    }

    [Fact]
    public async Task LookUp_FirstPartHasTheMergedName_GetsAnotherOne()
    {
        var id = await DownloadAsync();

        await service.LookUpAsync(id, [new("ABCD-123", false, [Video("ABCD-123.mp4"), Video("ABCD-123-2.mp4")], "ABCD-123")], "/media");

        Assert.Equal(["/jav/ABCD-123-merged.mp4"], files);
    }

    [Fact]
    public async Task LookUp_ThatCantBeMerged_StartsNothing()
    {
        var id = await DownloadAsync();
        FileInfoDto first = Video("p1.mp4"), second = Video("p2.mp4"), missing = Video("p3.mp4", exists: false);

        async Task<string?> ErrorAsync(string code, string name, params FileInfoDto[] parts) =>
            (await service.LookUpAsync(id, [new(code, false, parts, name)], "/media")).ErrorMessage;

        Assert.Contains("can't open \"p3.mp4\"", await ErrorAsync("ABCD-123", "ABCD-123", first, missing));
        Assert.Contains("can't be used as a file name", await ErrorAsync("../x", "ABCD-123", first, second));
        Assert.Contains("Enter a merge name", await ErrorAsync("ABCD-123", " ", first, second));
        Video("ABCD-123.mp4");
        Assert.Contains("already exists", await ErrorAsync("ABCD-123", "ABCD-123", first, second));

        Assert.Null(files);
        Assert.Empty(await MergesAsync());
    }

    [Theory]
    [InlineData(SortStage.Waiting)]
    [InlineData(SortStage.Organizing)]
    public async Task LookUp_WhileQueued_IsRefused(SortStage stage)
    {
        var id = await DownloadAsync(stage);

        var result = await service.LookUpAsync(id, [new("ABCD-123", false, [Video("ABCD-123.mp4")], null)], "/media");

        Assert.Contains("in the sort queue", result.ErrorMessage);
        Assert.Null(files);
    }

    private void SetJob(int id, params BatchFileResultDto[] results) => sortService.PollJobAsync(id, true, Arg.Any<CancellationToken>())
        .Returns(new JavinizerBatchJobResult(true, new BatchJobResponseDto
        {
            Status = JavinizerJobStatus.Completed,
            Results = results.ToDictionary(r => r.FilePath!),
            Excluded = new() { ["out"] = true },
        }, null));

    [Fact]
    public async Task PutBack_LooksUpEveryFileUnderItsCode_AndKeepsTheMerges()
    {
        var id = await DownloadAsync();
        await service.LookUpAsync(id, [new("ABCD-123", false, [Video("p1.mp4"), Video("p2.mp4")], "ABCD-123")], "/media");
        Video("x.mp4");
        await factory.AddAsync(new TorrentDownloadMovie { TorrentDownloadId = id, MovieCode = "ABCD-123", Files = ["/jav/ABCD-123.mp4"], LeftOut = true });
        await factory.AddAsync(new TorrentDownloadMovie { TorrentDownloadId = id, MovieCode = "IJKL-789", Files = ["/jav/y.mp4"], SortedAt = DateTime.UtcNow });
        SetJob(id, SortPageFixture.Result("out", new MovieViewDto { Id = "ABCD-123" }, "/jav/ABCD-123.mp4"),
            SortPageFixture.Result("fixed", new MovieViewDto { Id = "EFGH-456" }, "/jav/x.mp4"), SortPageFixture.Result("none", null, "/jav/none.mp4"));

        Assert.True((await service.PutBackAsync(id, "/media")).Success);

        Assert.Equal(["/jav/ABCD-123.mp4", "/jav/x.mp4", "/jav/none.mp4"], files);
        Assert.Equal([new("/jav/ABCD-123.mp4", "ABCD-123"), new("/jav/x.mp4", "EFGH-456")], codes!);
        Assert.Single(await MergesAsync());
        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal("IJKL-789", Assert.Single(await db.TorrentDownloadMovies.ToListAsync()).MovieCode);
    }

    [Theory]
    [InlineData(SortStage.Waiting, "Press Change under Files")]
    [InlineData(SortStage.Failed, "Press Change under Files")]
    [InlineData(null, "\"gone.mp4\" isn't in the download's folder")]
    public async Task PutBack_ThatCouldNotBeSorted_IsRefused(SortStage? queued, string error)
    {
        var id = await DownloadAsync(queued);
        SetJob(id, SortPageFixture.Result("out", new MovieViewDto { Id = "ABCD-123" }, "/jav/gone.mp4"));

        Assert.Contains(error, (await service.PutBackAsync(id, "/media")).ErrorMessage);
        Assert.Null(files);
    }

    [Fact]
    public async Task MergeUnavailable_SaysWhy()
    {
        Assert.Null(await service.GetMergeUnavailableReasonAsync("/jav"));
        Assert.Contains(Path.Combine(folder, "gone"), await service.GetMergeUnavailableReasonAsync("/jav/gone"));
        ffmpeg.IsAvailable.Returns(false);
        Assert.Contains("ffmpeg", await service.GetMergeUnavailableReasonAsync("/jav"));
    }

    [Fact]
    public async Task CheckMerge_PassesOnWhatProbingFinds_OrNamesAMissingPart()
    {
        var output = Path.Combine(folder, "ABCD-123.mp4");
        Video("p1.mp4");
        VrFileEntry part = new(Path.Combine(folder, "p1.mp4"), "p1.mp4", 10), gone = new(Path.Combine(folder, "p2.mp4"), "p2.mp4", 10);
        mergeService.ProbeAsync(folder, "DEMO-1", Arg.Any<IReadOnlyList<VrFileEntry>>(), Arg.Any<CancellationToken>())
            .Returns(new VrMergeCandidate { FolderPath = folder, CodeBase = "DEMO-1", Parts = [], Warnings = ["differs"] });

        Assert.Equal(["differs"], (await service.CheckMergeAsync(output, "DEMO-1", [part])).Warnings);
        Assert.Contains("p2.mp4", Assert.Single((await service.CheckMergeAsync(output, "DEMO-1", [part, gone])).Warnings));
    }

    [Fact]
    public async Task CheckMerge_WithoutRoomForTheMergedVideo_Warns_UnlessItIsAlreadyThere()
    {
        var output = Path.Combine(folder, "ABCD-123.mp4");
        Video("p1.mp4");
        VrFileEntry part = new(Path.Combine(folder, "p1.mp4"), "p1.mp4", long.MaxValue / 4);
        mergeService.ProbeAsync(folder, "DEMO-1", Arg.Any<IReadOnlyList<VrFileEntry>>(), Arg.Any<CancellationToken>())
            .Returns(new VrMergeCandidate { FolderPath = folder, CodeBase = "DEMO-1", Parts = [], Warnings = [] });

        Assert.Contains("isn't enough free space", Assert.Single((await service.CheckMergeAsync(output, "DEMO-1", [part])).Warnings));
        File.WriteAllText(output, "merged earlier");
        Assert.Empty((await service.CheckMergeAsync(output, "DEMO-1", [part])).Warnings);
    }

    [Fact]
    public async Task CheckDestinationSpace_CountsTheSizeOnlyWhenTheMovieIsCopied()
    {
        Directory.CreateDirectory(Path.Combine(folder, "library"));

        Task<string?> CheckAsync(long size, bool copies) => service.CheckDestinationSpaceAsync("/jav/movie.mp4", "/jav/library", size, copies);

        Assert.Contains("isn't enough free space", await CheckAsync(long.MaxValue / 4, copies: true));
        Assert.Null(await CheckAsync(1, copies: true));
        // Moving within a volume takes no room.
        Assert.Null(await CheckAsync(long.MaxValue / 4, copies: false));
    }
}
