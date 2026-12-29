using System.Text;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.Torrents;
using Javbuddy.Tests.TestSupport;
using NSubstitute;

namespace Javbuddy.Tests.Services.Torrents;

/// <summary>Whether another torrent uses the files of the one to delete: "ABC-123/ABC-123.mp4" and "ABC-123/info.txt" in
/// /downloads, unless a test says otherwise.</summary>
public sealed class TorrentSharedFilesTests : IDisposable
{
    private const string Own = "abc123";
    private const long VideoSize = 700_000;

    private readonly string temp = Directory.CreateTempSubdirectory("javbuddy-shared-files-").FullName;
    private readonly TestDbContextFactory factory = new();
    private readonly IQBittorrentClient qBittorrent = Substitute.For<IQBittorrentClient>();
    private readonly List<QBittorrentTorrentDto> torrents = [];
    private readonly TorrentSyncMemory syncMemory = new();

    public TorrentSharedFilesTests()
    {
        qBittorrent.GetAllTorrentsAsync(Arg.Any<CancellationToken>()).Returns(_ => new QBittorrentTorrentsResult(true, torrents));
        // Also what qBittorrent says about a folder that doesn't exist.
        qBittorrent.GetFolderFilesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new QBittorrentFolderResult(true, []));
    }

    public void Dispose()
    {
        factory.Dispose();
        Directory.Delete(temp, recursive: true);
    }

    [Theory]
    // Cross-seeded into the same folder.
    [InlineData("/downloads", "/downloads/ABC-123", "ABC-123/ABC-123.mp4", "ABC-123/info.txt")]
    // A torrent of the parent folder, whose own folder is the one the downloads are in.
    [InlineData("/", "/downloads", "downloads/ABC-123/ABC-123.mp4", "downloads/XYZ-789.mp4")]
    // Only some of the files, and files of its own.
    [InlineData("/downloads", "/downloads/ABC-123", "ABC-123/info.txt", "ABC-123/other.mp4")]
    // One file, saved right into the folder.
    [InlineData("/downloads/ABC-123", "/downloads/ABC-123/ABC-123.mp4", "ABC-123.mp4")]
    // Without a folder of its own.
    [InlineData("/downloads/ABC-123", "/downloads/ABC-123", "ABC-123.mp4", "extra.nfo")]
    [InlineData("/downloads/", null, "ABC-123/ABC-123.mp4")]
    [InlineData("/Downloads", "/Downloads/abc-123", "abc-123/abc-123.MP4", "abc-123/x.txt")]
    [InlineData(@"\downloads\", @"\downloads\ABC-123", "ABC-123/ABC-123.mp4", "ABC-123/x.txt")]
    [InlineData("/downloads//sub/..", "/downloads//sub/../ABC-123", "ABC-123/ABC-123.mp4", "ABC-123/x.txt")]
    // The save path has changed already, the content is still here.
    [InlineData("/elsewhere", "/downloads/ABC-123", "ABC-123/ABC-123.mp4", "ABC-123/x.txt")]
    public async Task ASharedFile_IsRefused_AndNamesTheOtherTorrent(string savePath, string? contentPath, params string[] files)
    {
        Add("other", "Cross [seed]", savePath, contentPath, [.. files.Select(f => (f, 1L))]);

        var problem = await FindAsync();

        Assert.False(problem!.Success);
        Assert.False(problem.CanRetry);
        Assert.Contains("\"Cross [seed]\" (cross-seed), another torrent", problem.ErrorMessage);
        Assert.Contains("uses the same files", problem.ErrorMessage);
    }

    /// <summary>Unfinished: its files are moved to the save path once it is. Just finished: they are on their way. Its size says
    /// nothing, as it has files of its own.</summary>
    [Theory]
    [InlineData("/incomplete/ABC-123", "/incomplete", 0.4, "downloading")]
    [InlineData("/incomplete/ABC-123", "/incomplete", 1, "moving")]
    [InlineData("/downloads/incomplete/ABC-123", "/downloads/incomplete", 0.4, "downloading")]
    [InlineData("/old/ABC-123", "", 1, "moving")]
    public async Task ATorrentWhoseFilesAreMovedOntoTheseLater_IsRefused(string contentPath, string downloadPath, double progress, string state)
    {
        var other = Add("other", "Cross", "/downloads", contentPath, [("ABC-123/ABC-123.mp4", 1), ("ABC-123/x.txt", 1)]);
        (other.DownloadPath, other.Progress, other.State) = (downloadPath, progress, state);

        Assert.Contains("uses the same files", (await FindAsync())!.ErrorMessage);
    }

    /// <summary>qBittorrent keeps reporting the old save path while it moves a torrent to another folder, never the new one.</summary>
    [Fact]
    public async Task ATorrentOnItsWaySomewhereElse_WithAFileOfTheSameSize_KeepsTheFilesForNow()
    {
        WriteFile("/old/ABC-123/ABC-123.mp4");
        Add("other", "Cross", temp + "/old", temp + "/old/ABC-123", [("ABC-123/ABC-123.mp4", VideoSize), ("ABC-123/x.txt", 90_000)]).State = "moving";

        var problem = await FindAsync();

        Assert.True(problem!.CanRetry);
        Assert.Contains("being moved", problem.ErrorMessage);
    }

    /// <summary>With "Keep incomplete torrents in" on, qBittorrent reports that folder for finished torrents too.</summary>
    [Fact]
    public async Task FinishedTorrents_WithAFolderForIncompleteOnes_AreNotLookedForThere()
    {
        WriteFile("/links/ABC-123/ABC-123.mp4");
        Add("hardlink", "Hard-linked", temp + "/links", temp + "/links/ABC-123", [("ABC-123/ABC-123.mp4", VideoSize), ("ABC-123/info.txt", 6)]);
        for (var i = 0; i < 50; i++) Add($"u{i}", $"Unrelated {i}", "/downloads", $"/downloads/XYZ-{i}", [($"XYZ-{i}/ABC-123.mp4", 10), ($"XYZ-{i}/info.txt", 6)]);
        foreach (var torrent in torrents) torrent.DownloadPath = "/incomplete";

        Assert.Null(await FindAsync(ownDownloadPath: "/incomplete"));
        await qBittorrent.DidNotReceiveWithAnyArgs().GetTorrentFilesAsync(default!, default);
    }

    [Fact]
    public async Task WindowsPaths_AreComparedWhateverTheirSeparatorsAndCase()
    {
        Add("other", "Cross", @"d:/Torrents/JAV", @"d:\torrents\jav\ABC-123", [("ABC-123/ABC-123.mp4", 1), ("ABC-123/x.txt", 1)]);

        Assert.Contains("uses the same files", (await FindAsync(@"D:\torrents\jav\"))!.ErrorMessage);
    }

    [Fact]
    public async Task OtherTorrentsInTheSameFolder_WithoutASharedFile_DontMatter()
    {
        Add("folder", "Same folder, other files", "/downloads", "/downloads/ABC-123", [("ABC-123/subtitles.srt", 1), ("ABC-123/ABC-123.mp4.txt", 1)]);
        Add("pack", "Pack beside it", "/", "/downloads", [("downloads/XYZ-789.mp4", 1), ("downloads/ABC-123.mp4", 1)]);
        Add("prefix", "Name starts the same", "/downloads", "/downloads/ABC-1234", [("ABC-1234/ABC-123.mp4", 1), ("ABC-1234/info.txt", 1)]);
        // A magnet link without its metadata yet.
        Add("magnet", "Magnet", "/downloads", "", []);
        Add("unrelated", "Unrelated", "/downloads", "/downloads/XYZ-789", [("XYZ-789/XYZ-789.mp4", 1), ("XYZ-789/info.txt", 1)]);

        Assert.Null(await FindAsync());
        // Only those that may share something are asked for their files.
        await qBittorrent.DidNotReceive().GetTorrentFilesAsync("unrelated", Arg.Any<CancellationToken>());
        await qBittorrent.DidNotReceive().GetTorrentFilesAsync("prefix", Arg.Any<CancellationToken>());
        await qBittorrent.Received(1).GetTorrentFilesAsync("pack", Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("list fails", "timed out")]
    [InlineData("list lacks this torrent", "isn't complete")]
    [InlineData("files fail", "timed out")]
    [InlineData("no hash", "timed out")]
    public async Task QBittorrentGivesNoAnswer_KeepsTheFilesForNow(string trouble, string expected)
    {
        Add(trouble == "no hash" ? null : "other", "Cross", "/downloads", "/downloads/ABC-123", [("ABC-123/ABC-123.mp4", 1)]);
        qBittorrent.GetTorrentFilesAsync(default!, default).ReturnsForAnyArgs(QBittorrentFilesResult.Failure("Request to qBittorrent timed out."));
        if (trouble == "list fails") qBittorrent.GetAllTorrentsAsync(default).ReturnsForAnyArgs(QBittorrentTorrentsResult.Failure("Request to qBittorrent timed out."));
        if (trouble == "list lacks this torrent") qBittorrent.GetAllTorrentsAsync(default).ReturnsForAnyArgs(new QBittorrentTorrentsResult(true, []));

        var problem = await FindAsync();

        Assert.False(problem!.Success);
        Assert.True(problem.CanRetry);
        Assert.Contains(expected, problem.ErrorMessage);
    }

    [Theory]
    [InlineData("folder link", true)]
    [InlineData("file link", true)]
    [InlineData("second mount", true)]
    [InlineData("hard link", false)]
    public async Task AnotherPathToTheSameFiles_IsRecognized_WhenJavbuddySeesThem(string kind, bool shared)
    {
        var video = Path.Combine(Directory.CreateDirectory(Path.Combine(temp, "downloads", "ABC-123")).FullName, "ABC-123.mp4");
        await File.WriteAllTextAsync(video, "x");
        var links = Path.Combine(temp, "links");
        if (kind == "folder link") Directory.CreateSymbolicLink(links, Path.Combine(temp, "downloads"));
        if (kind is "file link" or "hard link") Directory.CreateDirectory(Path.Combine(links, "ABC-123"));
        if (kind == "file link") File.CreateSymbolicLink(Path.Combine(links, "ABC-123", "ABC-123.mp4"), video);
        if (kind == "hard link") File.CreateHardLink(Path.Combine(links, "ABC-123", "ABC-123.mp4"), video);
        // Two paths in qBittorrent that Javbuddy knows to be one folder.
        await Mappings.AddAsync("/qb/one", "/j/one", Path.Combine(temp, "downloads"));
        await Mappings.AddAsync("/qb/two", "/j/two", kind == "second mount" ? Path.Combine(temp, "downloads") : links);
        Add("other", "Cross", "/qb/two", "/qb/two/ABC-123", [("ABC-123/ABC-123.mp4", VideoSize), ("ABC-123/x.txt", 6)]);

        var problem = await FindAsync("/qb/one");

        if (shared) Assert.Contains("uses the same files", problem!.ErrorMessage);
        else Assert.Null(problem);
    }

    /// <summary>What cross-seeding tools make with symbolic links: a real folder with links in it, and files of its own that are
    /// missing here, so the sizes differ.</summary>
    [Theory]
    [InlineData(500, 0)]
    [InlineData(30_000_000, 0)] // a pack
    [InlineData(500, 100)] // not finished, so the link has qBittorrent's ending for that
    public async Task ALinkInAnotherTorrentsFolder_IsFound_WhateverTheTorrentsSize(long otherSize, int percentMissing)
    {
        WriteFile("/downloads/ABC-123/ABC-123.mp4");
        var folder = Directory.CreateDirectory(temp + "/cross/PACK/sub").FullName;
        File.CreateSymbolicLink($"{folder}/renamed.mp4{(percentMissing > 0 ? ".!qB" : "")}", "../../../downloads/ABC-123/ABC-123.mp4");
        await File.WriteAllTextAsync(temp + "/cross/PACK/own.nfo", "x");
        Add("other", "Pack", temp + "/cross", temp + "/cross/PACK", [("PACK/sub/renamed.mp4", VideoSize), ("PACK/own.nfo", otherSize)]).Progress = 1 - percentMissing / 100.0;

        Assert.Contains("uses the same files (PACK/sub/renamed.mp4)", (await FindAsync(temp + "/downloads"))!.ErrorMessage);
    }

    /// <summary>Links to a small file count too, and so does one through a second link to a folder.</summary>
    [Theory]
    [InlineData("info.txt", false)]
    [InlineData("ABC-123.mp4", true)]
    public async Task ALink_ToAnyFile_OrThroughAFolder_IsFound(string file, bool throughAFolder)
    {
        WriteFile("/downloads/ABC-123/" + file);
        var folder = Directory.CreateDirectory(temp + "/cross/ABC-123").FullName;
        var real = throughAFolder ? Directory.CreateDirectory(temp + "/elsewhere").FullName : folder;
        File.CreateSymbolicLink($"{real}/{file}", $"{temp}/downloads/ABC-123/{file}");
        if (throughAFolder) Directory.CreateSymbolicLink(folder + "/sub", real);
        Add("other", "Cross", temp + "/cross", folder, [($"ABC-123/{(throughAFolder ? "sub/" : "")}{file}", 1), ("ABC-123/x", 5)]);

        Assert.Contains("uses the same files", (await FindAsync(temp + "/downloads"))!.ErrorMessage);
    }

    /// <summary>A link that works for qBittorrent but leads nowhere for Javbuddy may lead to these files.</summary>
    [Fact]
    public async Task ALinkJavbuddyCannotFollow_ToAFileOfTheSameSize_KeepsTheFilesForNow()
    {
        var folder = Directory.CreateDirectory(temp + "/cross/ABC-123").FullName;
        File.CreateSymbolicLink(folder + "/small.txt", "/other-mount/small.txt");
        Add("other", "Cross", temp + "/cross", folder, [("ABC-123/small.txt", 6), ("ABC-123/x", 5)]);
        QBittorrentSees(folder, "small.txt", "x");

        Assert.True((await FindAsync())!.CanRetry);
    }

    [Fact]
    public async Task AVideoThatIsALinkJavbuddyCannotFollow_KeepsTheFilesForNow()
    {
        Directory.CreateDirectory(temp + "/cross");
        File.CreateSymbolicLink(temp + "/cross/single.mp4", "/other-mount/ABC-123.mp4");
        Add("other", "Cross", temp + "/cross", temp + "/cross/single.mp4", [("single.mp4", VideoSize)]);
        QBittorrentSees(temp + "/cross", "single.mp4");

        Assert.True((await FindAsync())!.CanRetry);
    }

    [Theory]
    [InlineData(VideoSize, 500, true)]
    [InlineData(VideoSize, 30_000_000, true)]
    [InlineData(VideoSize - 1, 500, false)]
    public async Task AFileOfTheSameSize_InAFolderJavbuddyCannotReach_KeepsTheFilesForNow(long size, long rest, bool kept)
    {
        Add("other", "Cross", "/links", "/links/ABC-123", [("ABC-123/renamed.mp4", size), ("ABC-123/extra.nfo", rest)]);
        QBittorrentSees("/links/ABC-123", "renamed.mp4", "extra.nfo");

        var problem = await FindAsync();

        Assert.Equal(kept, problem is not null);
        if (!kept) return;
        Assert.True(problem!.CanRetry);
        Assert.Contains("mounted", problem.ErrorMessage);
        Assert.Contains("app prefix", problem.ErrorMessage);
    }

    /// <summary>A download with several movies: the small one counts too, but not a sample or an ad.</summary>
    [Theory]
    [InlineData("ABC-124.mp4", 900_000, true)]
    [InlineData("ABC-124-sample.mp4", 900_000, false)]
    [InlineData("ad.mp4", 400_000, false)]
    [InlineData("extras.zip", 900_000, false)]
    public async Task AMuchSmallerMovie_SharedInAFolderJavbuddyCannotReach_KeepsTheFilesForNow(string name, long size, bool kept)
    {
        Add("other", "Cross", "/links", "/links/X", [("X/renamed.mp4", size), ("X/own.nfo", 500)]);
        QBittorrentSees("/links/X", "renamed.mp4", "own.nfo");

        var problem = await FindAsync(files: [("ABC-123/ABC-123.mp4", 4_000_000), ("ABC-123/" + name, size)]);

        Assert.Equal(kept, problem is not null);
        if (kept) Assert.True(problem!.CanRetry);
    }

    [Theory]
    [InlineData(NormalizationForm.FormC, NormalizationForm.FormD)]
    [InlineData(NormalizationForm.FormD, NormalizationForm.FormC)]
    public async Task AFileWhoseNameIsWrittenInAnotherUnicodeForm_IsNotTakenForMissing(NormalizationForm listed, NormalizationForm onDisk)
    {
        const string name = "ガールズ-é.mp4";
        Add("other", "Cross", "/links", "/links/X", [("X/" + name.Normalize(listed), VideoSize), ("X/own.nfo", 500)]);
        QBittorrentSees("/links/X", name.Normalize(onDisk));

        Assert.True((await FindAsync())!.CanRetry);
    }

    /// <summary>A stopped duplicate that never downloaded anything: there is nothing it could share.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AFileThatDoesNotExist_IsNotShared(bool javbuddySeesTheFolder)
    {
        var save = (javbuddySeesTheFolder ? temp : "") + "/stopped";
        if (javbuddySeesTheFolder) Directory.CreateDirectory(save);
        var other = Add("other", "Stopped", save, save + "/ABC-123", [("ABC-123/ABC-123.mp4", VideoSize), ("ABC-123/info.txt", 6)]);
        (other.State, other.Progress) = ("stoppedDL", 0);

        Assert.Null(await FindAsync());
    }

    [Fact]
    public async Task WhenQBittorrentCannotSayWhetherTheFileExists_TheFilesAreKeptForNow()
    {
        Add("other", "Cross", "/links", "/links/ABC-123", [("ABC-123/ABC-123.mp4", VideoSize), ("ABC-123/info.txt", 6)]);
        qBittorrent.GetFolderFilesAsync("/links/ABC-123", Arg.Any<CancellationToken>()).Returns(QBittorrentFolderResult.Failure("qBittorrent returned 403."));

        Assert.True((await FindAsync())!.CanRetry);
    }

    [Fact]
    public async Task ATorrentAddedDuringTheCheck_IsCheckedToo()
    {
        Add("unrelated", "Unrelated", "/downloads", "/downloads/XYZ-1", [("XYZ-1/a.mp4", 5), ("XYZ-1/b", 1)]);
        var before = new QBittorrentTorrentsResult(true, [.. torrents, Self("/downloads")]);
        Add("late", "Late", "/downloads", "/downloads/ABC-123", [("ABC-123/ABC-123.mp4", VideoSize)]);
        var after = new QBittorrentTorrentsResult(true, [.. torrents, Self("/downloads")]);
        qBittorrent.GetAllTorrentsAsync(Arg.Any<CancellationToken>()).Returns(before, after);

        Assert.Contains("\"Late\"", (await FindAsync())!.ErrorMessage);
    }

    /// <summary>Some with folders Javbuddy sees, some with a single file, and all in the same save folder.</summary>
    [Fact]
    public async Task ThousandsOfUnrelatedTorrents_CostNoRequestEach()
    {
        for (var i = 0; i < 3000; i++)
        {
            var single = i % 2 == 0;
            if (!single) WriteFile($"/downloads/XYZ-{i}/a.mp4");
            Add($"u{i}", $"Unrelated {i}", temp + "/downloads", $"{temp}/downloads/XYZ-{i}{(single ? ".mp4" : "")}",
                single ? [($"XYZ-{i}.mp4", 900_000 + i)] : [($"XYZ-{i}/a.mp4", 900_000 + i), ($"XYZ-{i}/b.txt", 6)]);
        }

        Assert.Null(await FindAsync(temp + "/downloads"));

        await qBittorrent.DidNotReceiveWithAnyArgs().GetTorrentFilesAsync(default!, default);
        await qBittorrent.Received(2).GetAllTorrentsAsync(Arg.Any<CancellationToken>());
    }

    /// <summary>Where Javbuddy can't see the downloads, the sizes of their files decide, and those never change.</summary>
    [Fact]
    public async Task TorrentsJavbuddyCannotSee_AreAskedForTheirFilesOnlyOnce()
    {
        for (var i = 0; i < 300; i++)
        {
            // A third is too small to hold the video.
            var size = i % 3 == 0 ? 1000 : 900_000;
            Add($"u{i}", $"Unrelated {i}", "/downloads", $"/downloads/XYZ-{i}", [($"XYZ-{i}/a.mp4", size), ($"XYZ-{i}/b.txt", 6)]);
        }

        Assert.Null(await FindAsync());
        Assert.Equal(200, FileRequests());
        Assert.Null(await FindAsync());
        Assert.Equal(200, FileRequests());

        int FileRequests() => qBittorrent.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(IQBittorrentClient.GetTorrentFilesAsync));
    }

    private PathMappingService Mappings => new(factory, TestConfig.Empty, qBittorrent);

    private Task<TorrentCleanupResult?> FindAsync(string savePath = "/downloads", string ownDownloadPath = "", (string Name, long Size)[]? files = null)
    {
        files ??= [("ABC-123/ABC-123.mp4", VideoSize), ("ABC-123/info.txt", 6)];
        if (torrents.All(t => t.Hash != Own.ToUpperInvariant())) torrents.Add(Self(savePath));
        var torrent = new QBittorrentTorrentDto { Hash = Own, SavePath = savePath, ContentPath = $"{savePath.TrimEnd('/', '\\')}/ABC-123", DownloadPath = ownDownloadPath, Progress = 1 };
        return new TorrentSharedFiles(qBittorrent, Mappings, syncMemory) { SmallestMovieSize = 500_000 }
            .FindProblemAsync(torrent, [.. files.Select(f => new QBittorrentFileDto { Name = f.Name, Size = f.Size })], CancellationToken.None);
    }

    /// <summary>qBittorrent lists the torrent with the others, and may write its hash in another case.</summary>
    private static QBittorrentTorrentDto Self(string savePath) =>
        new() { Hash = Own.ToUpperInvariant(), Name = "Own", SavePath = savePath, Size = VideoSize + 6, Progress = 1 };

    /// <summary>A finished torrent.</summary>
    private QBittorrentTorrentDto Add(string? hash, string name, string savePath, string? contentPath, (string Name, long Size)[] files)
    {
        var size = files.Sum(f => f.Size);
        var root = files.Select(f => f.Name.Split('/')[0]).Distinct().ToList() is [var folder] && files.All(f => f.Name.Contains('/')) ? $"{savePath}/{folder}" : "";
        var torrent = new QBittorrentTorrentDto
        {
            Hash = hash,
            Name = name,
            SavePath = savePath,
            ContentPath = contentPath,
            RootPath = root,
            DownloadPath = "",
            Size = size,
            TotalSize = size,
            Progress = 1,
            State = "stalledUP",
            Category = "cross-seed"
        };
        torrents.Add(torrent);
        qBittorrent.GetTorrentFilesAsync(hash ?? "", Arg.Any<CancellationToken>())
            .Returns(new QBittorrentFilesResult(true, [.. files.Select(f => new QBittorrentFileDto { Name = f.Name, Size = f.Size })]));
        return torrent;
    }

    private void QBittorrentSees(string folder, params string[] names) =>
        qBittorrent.GetFolderFilesAsync(folder, Arg.Any<CancellationToken>()).Returns(new QBittorrentFolderResult(true, [.. names]));

    private void WriteFile(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(temp + path)!);
        File.WriteAllText(temp + path, "x");
    }
}
