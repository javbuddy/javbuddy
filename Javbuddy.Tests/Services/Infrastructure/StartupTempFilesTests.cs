using Javbuddy.Services.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;

namespace Javbuddy.Tests.Services.Infrastructure;

public sealed class StartupTempFilesTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("startup-temp-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    private const string Id = "0123456789abcdef0123456789abcdef";

    private static readonly DateTime Now = new(2026, 1, 10, 12, 0, 0, DateTimeKind.Utc);

    private string Old(string name, bool dir = false, string? parent = null)
    {
        var path = Path.Combine(parent ?? root, name);
        if (dir)
        {
            Directory.CreateDirectory(path);
            File.WriteAllText(Path.Combine(path, "f"), "x");
            File.SetLastWriteTimeUtc(Path.Combine(path, "f"), Now.AddDays(-2));
            Directory.SetLastWriteTimeUtc(path, Now.AddDays(-2));
        }
        else
        {
            File.WriteAllText(path, "x");
            File.SetLastWriteTimeUtc(path, Now.AddDays(-2));
        }

        return path;
    }

    [Fact]
    public void Prepare_CreatesMissingSqliteTmpDir()
    {
        var tmp = Path.Combine(root, "data", "tmp");

        StartupTempFiles.Prepare(tmp, Path.Combine(root, "sys"), Now, NullLogger.Instance);

        Assert.True(Directory.Exists(tmp));
    }

    [Fact]
    public void Prepare_RemovesStaleJavbuddyEntriesOnly()
    {
        var staleDir = Old($"javbuddy-frames-{Id}", dir: true);
        var staleFile = Old($"javbuddy-vr-merge-{Id}.concat.txt");
        var other = Old("someone-else.tmp");
        var fresh = Path.Combine(root, $"javbuddy-stills-{Id}");
        Directory.CreateDirectory(fresh);
        Directory.SetLastWriteTimeUtc(fresh, Now.AddMinutes(-5));

        var removed = StartupTempFiles.Prepare(null, root, Now, NullLogger.Instance);

        Assert.Equal(2, removed);
        Assert.False(Directory.Exists(staleDir));
        Assert.False(File.Exists(staleFile));
        Assert.True(File.Exists(other));
        Assert.True(Directory.Exists(fresh));
    }

    [Fact]
    public void Prepare_SweepsSqliteTmpDirLeftovers()
    {
        var tmp = Path.Combine(root, "sqlite");
        Directory.CreateDirectory(tmp);
        var temp = Old("etilqs_abc", parent: tmp);
        var keep = Old("notes.txt", parent: tmp);

        StartupTempFiles.Prepare(tmp, Path.Combine(root, "sys"), Now, NullLogger.Instance);

        Assert.False(File.Exists(temp));
        Assert.True(File.Exists(keep));
    }

    [Fact]
    public void Prepare_MissingTempFolder_DoesNothing() =>
        Assert.Equal(0, StartupTempFiles.Prepare(null, Path.Combine(root, "nope"), Now, NullLogger.Instance));

    [Fact]
    public void Prepare_UnlinksAStaleSymlinkWithoutTouchingItsTarget()
    {
        var target = Path.Combine(root, "elsewhere");
        Directory.CreateDirectory(target);
        var precious = Path.Combine(target, "keep.txt");
        File.WriteAllText(precious, "x");
        var temp = Path.Combine(root, "sys");
        Directory.CreateDirectory(temp);
        var link = Directory.CreateSymbolicLink(Path.Combine(temp, $"javbuddy-stills-{Id}"), target);

        // The link's own timestamp is "now" and setting it would follow the link, so sweep from a day later instead.
        var removed = StartupTempFiles.Prepare(null, temp, DateTime.UtcNow.AddDays(1), NullLogger.Instance);

        Assert.Equal(1, removed);
        Assert.False(Path.Exists(link.FullName));
        Assert.True(File.Exists(precious));
    }

    [Fact]
    public void SqliteTempPath_UsesAnExistingSqliteTmpDir()
    {
        var tmp = Directory.CreateDirectory(Path.Combine(root, "data", "tmp")).FullName;

        Assert.Equal(tmp, StartupTempFiles.SqliteTempPath(tmp, "/fallback"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("missing")]
    public void SqliteTempPath_FallsBackWhenUnsetOrMissing(string? sqliteTmpDir) =>
        Assert.Equal("/fallback", StartupTempFiles.SqliteTempPath(
            sqliteTmpDir is { Length: > 0 } ? Path.Combine(root, sqliteTmpDir) : sqliteTmpDir, "/fallback"));

    private int SweepOld(string? inUse = null) => StartupTempFiles.Sweep(new TempFolders(null, root), TimeSpan.FromDays(1), Now, NullLogger.Instance, inUse);

    [Theory]
    [InlineData($"javbuddy-frames-{Id}")]
    [InlineData($"javbuddy-stills-{Id}")]
    [InlineData($"javbuddy-vr-merge-{Id}.concat.txt")]
    [InlineData($"javbuddy-vr-merge-{Id}.metadata.txt")]
    [InlineData($"javbuddy-chapters-{Id}.metadata.txt")]
    [InlineData($"javbuddy-actor-photo-{Id}.mp4")]
    [InlineData($"javbuddy-actor-image-staging-{Id}")]
    [InlineData("javbuddy-actor-image-staging")]
    public void Sweep_RemovesWhatJavbuddyCreates(string name)
    {
        var path = Old(name, dir: !Path.HasExtension(name));

        Assert.Equal(1, SweepOld());
        Assert.False(Path.Exists(path));
    }

    [Theory]
    [InlineData("javbuddy-manual-20261201-120000.zip")]
    [InlineData("javbuddy-notes.txt")]
    [InlineData("javbuddy-frames-mine")]
    [InlineData($"my-javbuddy-frames-{Id}")]
    [InlineData($"javbuddy-vr-merge-{Id}.mp4")]
    [InlineData("etilqs_0123456789abcdef")]
    [InlineData(Id)]
    public void Sweep_LeavesEveryOtherName(string name)
    {
        var path = Old(name);

        Assert.Equal(0, SweepOld());
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void Sweep_KeepsAFolderAFileInWhichWasWrittenLately_AndOneInUse()
    {
        // ffmpeg writing on into a file that exists doesn't touch the folder's own time.
        var busy = Old($"javbuddy-frames-{Id}", dir: true);
        File.SetLastWriteTimeUtc(Path.Combine(busy, "f"), Now.AddMinutes(-1));
        Directory.SetLastWriteTimeUtc(busy, Now.AddDays(-2));
        var staging = Old($"javbuddy-actor-image-staging-{Id}", dir: true);

        Assert.Equal(0, SweepOld(inUse: staging));
        Assert.True(Directory.Exists(busy));
        Assert.True(Directory.Exists(staging));
    }

    [Fact]
    public void Sweep_RemovesOldTrickplayRuns_ButNotTheFolderTheyShare()
    {
        var shared = Directory.CreateDirectory(Path.Combine(root, "javbuddy-trickplay")).FullName;
        var old = Old(Id, dir: true, parent: shared);
        var running = Directory.CreateDirectory(Path.Combine(shared, "f" + Id[1..])).FullName;
        Directory.SetLastWriteTimeUtc(running, Now);
        var other = Old("mine", dir: true, parent: shared);
        Directory.SetLastWriteTimeUtc(shared, Now.AddDays(-2));

        Assert.Equal(1, SweepOld());
        Assert.False(Directory.Exists(old));
        Assert.True(Directory.Exists(running));
        Assert.True(Directory.Exists(other));
    }
}
