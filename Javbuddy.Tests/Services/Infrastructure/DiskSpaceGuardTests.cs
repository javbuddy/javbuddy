using Javbuddy.Services.Infrastructure;

namespace Javbuddy.Tests.Services.Infrastructure;

public class DiskSpaceGuardTests
{
    [Fact]
    public void CheckFreeSpace_ImpossibleRequirement_ReturnsMessage() =>
        Assert.Equal("full", DiskSpaceGuard.CheckFreeSpace(Path.GetTempPath(), long.MaxValue / 2, "full"));

    [Fact]
    public void CheckFreeSpace_ZeroBytes_ReturnsNull() =>
        Assert.Null(DiskSpaceGuard.CheckFreeSpace(Path.GetTempPath(), 0, "full"));

    [Fact]
    public void CheckFreeSpace_UnresolvableFolder_ReturnsNull() =>
        Assert.Null(DiskSpaceGuard.CheckFreeSpace("not\0a-path", long.MaxValue / 2, "full"));

    [Fact]
    public void CheckFreeSpace_FolderThatDoesNotExistYet_MeasuresItsNearestExistingParent()
    {
        // Regression for #300: a DriveInfo of a missing folder is never ready, which skipped the check.
        var missing = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "nested");
        Assert.Equal("full", DiskSpaceGuard.CheckFreeSpace(missing, long.MaxValue / 2, "full"));
        Assert.Null(DiskSpaceGuard.CheckFreeSpace(missing, 0, "full"));
    }

    [Theory]
    [InlineData("/data", "/data", true)]
    [InlineData("/data/", "/data", true)]
    [InlineData("/data/movies", "/data", true)]
    [InlineData("/database/javbuddy.db", "/data", false)]
    [InlineData("/database/javbuddy.db", "/", true)]
    [InlineData("/", "/data", false)]
    public void IsOnVolume_MatchesWholePathSegments(string path, string root, bool expected)
    {
        static string Native(string p) => p.Replace('/', Path.DirectorySeparatorChar);
        Assert.Equal(expected, DiskSpaceGuard.IsOnVolume(Native(path), Native(root)));
    }
}
