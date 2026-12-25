using Javbuddy.Services.Ffmpeg;
using Javbuddy.Tests.TestSupport;

namespace Javbuddy.Tests.Services.Ffmpeg;

public class FfmpegBinaryResolverTests
{
    private static bool IsWindows => OperatingSystem.IsWindows();
    private static string ExeSuffix => IsWindows ? ".exe" : "";

    [Fact]
    public void Resolve_ConfiguredPathExists_TakesPriorityOverPath()
    {
        using var scratch = new TempDirectory();
        var configuredFfmpeg = WriteEmptyFile(scratch, "custom", "my-ffmpeg" + ExeSuffix);
        var configuredFfprobe = WriteEmptyFile(scratch, "custom", "my-ffprobe" + ExeSuffix);
        var pathFfmpeg = WriteEmptyFile(scratch, "on-path", "ffmpeg" + ExeSuffix); // would otherwise win

        var config = TestConfig.Of(
            ("Ffmpeg:Path", configuredFfmpeg),
            ("Ffmpeg:ProbePath", configuredFfprobe));

        var resolver = new FfmpegBinaryResolver(config, PathOf(System.IO.Path.GetDirectoryName(pathFfmpeg)!));

        Assert.Equal(configuredFfmpeg, resolver.FfmpegPath);
        Assert.Equal(configuredFfprobe, resolver.FfprobePath);
        Assert.True(resolver.IsAvailable);
    }

    [Fact]
    public void Resolve_FoundOnPath_IsAvailable()
    {
        using var scratch = new TempDirectory();
        var expectedFfmpeg = WriteEmptyFile(scratch, null, "ffmpeg" + ExeSuffix);
        WriteEmptyFile(scratch, null, "ffprobe" + ExeSuffix);

        var resolver = new FfmpegBinaryResolver(TestConfig.Empty, PathOf(scratch.Path));

        Assert.Equal(expectedFfmpeg, resolver.FfmpegPath);
        Assert.True(resolver.IsAvailable);
    }

    [Fact]
    public void Resolve_NothingOnPath_IsNotAvailable()
    {
        using var scratch = new TempDirectory(); // empty — nothing named ffmpeg/ffprobe in it

        var resolver = new FfmpegBinaryResolver(TestConfig.Empty, PathOf(scratch.Path));

        Assert.Null(resolver.FfmpegPath);
        Assert.Null(resolver.FfprobePath);
        Assert.False(resolver.IsAvailable);
    }

    /// <summary>A PATH of exactly the given directories, so the dev machine's own ffmpeg install (if any) can't
    /// leak into a "not found" assertion.</summary>
    private static Func<string?> PathOf(params string[] directories) => () => string.Join(Path.PathSeparator, directories);

    private static string WriteEmptyFile(TempDirectory scratch, string? subdirectory, string fileName)
    {
        var directory = subdirectory is null ? scratch.Path : Path.Combine(scratch.Path, subdirectory);
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, fileName);
        File.WriteAllText(path, "");
        return path;
    }
}
