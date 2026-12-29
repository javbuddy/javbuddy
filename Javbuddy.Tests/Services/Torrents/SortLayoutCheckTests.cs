using Javbuddy.Services.Javinizer;
using Javbuddy.Services.LocalLibrary;
using Javbuddy.Services.Torrents;
using Javbuddy.Tests.TestSupport;

namespace Javbuddy.Tests.Services.Torrents;

/// <summary>The previews mirror what javinizer-go v1.8.5 returned for these settings.</summary>
public class SortLayoutCheckTests : IDisposable
{
    private const string DefaultFolder = "ZZQA-101 [Invented Studio] - Invented Title (2024)";
    private readonly string root = Directory.CreateTempSubdirectory("javbuddy-layout-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    private static OrganizePreviewResponseDto Preview(
        string destination, string? subfolder, string folder, string[] videos,
        string poster = "poster.jpg", string fanart = "fanart.jpg", string extraFanart = "extrafanart", string trailer = "ZZQA-101-trailer.mp4")
    {
        var dir = string.Join('/', new[] { destination.TrimEnd('/'), subfolder, folder }.Where(p => !string.IsNullOrEmpty(p)));
        return new OrganizePreviewResponseDto
        {
            SubfolderPath = subfolder,
            FolderName = folder,
            FullPath = $"{dir}/{videos[0]}",
            VideoFiles = [.. videos.Select(v => $"{dir}/{v}")],
            NfoPath = $"{dir}/ZZQA-101.nfo",
            PosterPath = $"{dir}/{poster}",
            FanartPath = $"{dir}/{fanart}",
            ExtraFanartPath = $"{dir}/{extraFanart}",
            Screenshots = ["fanart1.jpg", "fanart2.jpg"],
            TrailerPath = $"{dir}/{trailer}",
            OperationMode = "organize"
        };
    }

    private static string[] Settings(OrganizePreviewResponseDto preview, string? code = "ZZQA-101") =>
        [.. SortLayoutCheck.Check(preview, code).Select(p => p.Setting)];

    [Fact]
    public void DefaultSettings_NameTheSettingsToChange()
    {
        var preview = Preview("/media/jav", "ZZQA-101", DefaultFolder, ["ZZQA-101.mp4"], "ZZQA-101-poster.jpg", "ZZQA-101-fanart.jpg");

        Assert.Equal(["subfolder_format", "poster_format", "fanart_format"], Settings(preview));
    }

    [Fact]
    public void BareCodeFolderWithDefaultSubfolder_IsNestedTooDeep()
    {
        var problem = Assert.Single(SortLayoutCheck.Check(Preview("/media/jav", "ZZQA-101", "ZZQA-101", ["ZZQA-101.mp4"]), "ZZQA-101"));

        Assert.Equal(("subfolder_format", "[]", "ZZQA-101/ZZQA-101/"), (problem.Setting, problem.Value, problem.Planned));
    }

    [Theory]
    [InlineData("/media/jav")]
    [InlineData("/data/library/vr/")]
    public void RecommendedSettings_HaveNoProblem_WhateverTheDestination(string destination)
    {
        Assert.Empty(Settings(Preview(destination, null, "ZZQA-101", ["ZZQA-101.mp4"])));
        Assert.Empty(Settings(Preview(destination, "", "ZZQA-101", ["ZZQA-101-pt1.mp4", "ZZQA-101-pt2.mp4"])));
    }

    [Fact]
    public void MultipartArtworkNames_AreReported()
    {
        var preview = Preview("/media/vr", null, "ZZQV-103", ["ZZQV-103-pt1.mp4", "ZZQV-103-pt2.mp4"], "ZZQV-103-pt1-poster.jpg", "ZZQV-103-pt1-fanart.jpg");

        Assert.Equal(["poster_format", "fanart_format"], Settings(preview, "ZZQV-103"));
    }

    [Theory]
    [InlineData("folder.jpg", "fanart.png")]
    [InlineData("poster.webp", "fanart.jpeg")]
    public void OtherReadableArtworkNames_HaveNoProblem(string poster, string fanart) =>
        Assert.Empty(Settings(Preview("/media/jav", null, "ZZQA-101", ["ZZQA-101.mp4"], poster, fanart)));

    [Theory]
    [InlineData("zzqa-101")]
    [InlineData("ZZQA-00101")]
    public void FolderDifferingInCaseOrZeroPadding_HasNoProblem(string folder) =>
        Assert.Empty(Settings(Preview("/media/jav", null, folder, ["ZZQA-101.mp4"])));

    [Theory]
    [InlineData("ZZQA-101", DefaultFolder, false)]
    [InlineData("ZZQA-101", "ZZQA-101-F", false)]
    [InlineData("ZZQA-101-F", "ZZQA-101-F", false)]
    [InlineData("ZZQA-101-F", "ZZQA-101-F [Invented Studio]", true)]
    [InlineData("ZZQA-101", "Invented Title", true)]
    public void FolderIsReported_OnlyWhenTheCodeDoesNotFindIt(string code, string folder, bool reported) =>
        Assert.Equal(reported, Settings(Preview("/media/jav", null, folder, ["ZZQA-101.mp4"]), code).Contains("folder_format"));

    [Fact]
    public void ScreenshotFolderAndTrailerName_AreReported() =>
        Assert.Equal(["screenshot_folder", "trailer_format"],
            Settings(Preview("/media/jav", null, "ZZQA-101", ["ZZQA-101.mp4"], extraFanart: "screens", trailer: "trailer.mp4")));

    [Fact]
    public void WindowsPaths_AreSplit()
    {
        var preview = new OrganizePreviewResponseDto
        {
            SubfolderPath = @"Studio\ZZQA-101",
            FolderName = "ZZQA-101",
            FullPath = @"\\nas\jav\Studio\ZZQA-101\ZZQA-101\ZZQA-101.mp4",
            PosterPath = @"\\nas\jav\Studio\ZZQA-101\ZZQA-101\poster.jpg"
        };

        Assert.Equal(["subfolder_format"], Settings(preview));
    }

    [Fact]
    public void WhatThePreviewLeavesOut_IsNoProblem()
    {
        Assert.Empty(Settings(new OrganizePreviewResponseDto()));
        Assert.Empty(Settings(new OrganizePreviewResponseDto { FolderName = "ZZQA-101", FullPath = "/media/jav/ZZQA-101/ZZQA-101.mp4" }));
        Assert.Empty(Settings(Preview("/media/jav", "x", "y", ["ZZQA-101.mp4"]), code: null));
    }

    [Fact]
    public void SeveralPreviews_ReportEachSettingOnce()
    {
        var first = Preview("/media/jav", null, "ZZQA-101", ["ZZQA-101.mp4"], "ZZQA-101-poster.jpg");
        var second = Preview("/media/jav", null, "ZZQV-103", ["ZZQV-103.mp4"], "ZZQV-103-poster.jpg", "ZZQV-103-fanart.jpg");

        var problems = SortLayoutCheck.Check([(first, "ZZQA-101"), (second, "ZZQV-103")]);

        Assert.Equal(["poster_format", "fanart_format"], problems.Select(p => p.Setting));
        Assert.Equal("ZZQA-101-poster.jpg", problems[0].Planned);
    }

    /// <summary>The verdict on a planned layout agrees with what the library reader finds once the files are there.</summary>
    [Theory]
    [InlineData("ZZQA-101", null, "ZZQA-101", true)]
    [InlineData("ZZQA-101", "Invented Studio", "ZZQA-101", true)]
    [InlineData("ZZQA-101", "Invented Studio/2024", "ZZQA-101", true)]
    [InlineData("ZZQA-101", "ZZQA-101", "ZZQA-101", false)]
    [InlineData("ZZQA-101", "Invented Studio/2024/Jane Example", "ZZQA-101", false)]
    [InlineData("ZZQA-101", "Samples", "ZZQA-101", false)]
    [InlineData("ZZQA-101", "#recycle", "ZZQA-101", false)]
    [InlineData("ZZQA-101", "Invented Studio/@EADIR", "ZZQA-101", false)]
    [InlineData("ZZQA-101", "ZZQA-101", DefaultFolder, false)]
    [InlineData("oddname", "oddname", "oddname", false)]
    public async Task NestingVerdict_MatchesTheLibraryReader(string code, string? subfolder, string folder, bool readable)
    {
        var dir = Path.Combine([root, .. subfolder?.Split('/') ?? [], folder]);
        Directory.CreateDirectory(dir);
        await File.WriteAllTextAsync(Path.Combine(dir, code + ".mp4"), "");

        using var factory = new TestDbContextFactory();
        var resolver = new LibraryFolderResolver(factory,
            TestConfig.Of(("LocalLibrary:RootPaths:0", root)),
            new LibraryFolderIndexCache(TimeProvider.System), new LocalLibraryRootPathsCache());

        Assert.Equal(readable, await resolver.ResolveMovieFolderPathAsync(code) == dir);
        Assert.Equal(readable, !Settings(Preview(root, subfolder, folder, [code + ".mp4"]), code).Contains("subfolder_format"));
    }

    [Fact]
    public void EveryReportedSetting_IsOneTheLayoutProfileSets()
    {
        var problems = SortLayoutCheck.Check(new OrganizePreviewResponseDto
        {
            SubfolderPath = "ZZQA-101",
            FolderName = "Some Title",
            VideoFiles = ["/m/ZZQA-101/Some Title/a.mp4"],
            PosterPath = "/m/a-poster.jpg",
            FanartPath = "/m/a-fanart.jpg",
            ExtraFanartPath = "/m/shots",
            Screenshots = ["1.jpg"],
            TrailerPath = "/m/clip.mp4"
        }, "ZZQA-101");

        Assert.Equal(6, problems.Count);
        Assert.All(problems, p => Assert.Contains(p.Setting, JavinizerLayout.OutputSettings));
    }
}
