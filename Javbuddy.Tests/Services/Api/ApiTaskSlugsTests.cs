using Javbuddy.Services.Api;
using Javbuddy.Services.Tasks;

namespace Javbuddy.Tests.Services.Api;

public class ApiTaskSlugsTests
{
    private sealed class FakeTask(string name, bool showInTasksUi = true) : IScheduledTask
    {
        public string Name => name;
        public string Description => "";
        public bool ShowInTasksUi => showInTasksUi;
        public TimeSpan GetInterval() => TimeSpan.FromHours(1);
        public Task<string?> RunAsync(CancellationToken ct, IProgress<TaskProgress> progress) => Task.FromResult<string?>(null);
    }

    [Theory]
    [InlineData("Library Rescan", "library-rescan")]
    [InlineData("r18.dev Dump Import", "r18dev-dump-import")]
    [InlineData("qBittorrent Sync", "qbittorrent-sync")]
    [InlineData("  Image   Cache ", "image-cache")]
    [InlineData("Trickplay_Backfill - Now", "trickplay-backfill-now")]
    [InlineData("Ünïcode Task", "ncode-task")]
    public void ToSlug_IsLowercaseHyphenatedAscii(string name, string expected)
    {
        Assert.Equal(expected, ApiTaskSlugs.ToSlug(name));
    }

    [Fact]
    public void FindName_ResolvesASlugToItsTasksName()
    {
        var slugs = new ApiTaskSlugs([new FakeTask("Library Rescan"), new FakeTask("r18.dev Dump Import")]);

        Assert.Equal("Library Rescan", slugs.FindName("library-rescan"));
        Assert.Equal("r18.dev Dump Import", slugs.FindName("r18dev-dump-import"));
    }

    [Fact]
    public void FindName_UnknownSlugOrNotExactlyTheSlug_IsNull()
    {
        var slugs = new ApiTaskSlugs([new FakeTask("Library Rescan")]);

        Assert.Null(slugs.FindName("nope"));
        Assert.Null(slugs.FindName("Library Rescan"));
        Assert.Null(slugs.FindName("LIBRARY-RESCAN"));
    }

    [Fact]
    public void FindName_LeavesOutTasksHiddenFromSystemTasks()
    {
        var slugs = new ApiTaskSlugs([new FakeTask("qBittorrent Sync", showInTasksUi: false)]);

        Assert.Null(slugs.FindName("qbittorrent-sync"));
    }

    [Fact]
    public void Constructor_TwoTasksWithTheSameSlug_Throws()
    {
        Assert.Throws<InvalidOperationException>(() => new ApiTaskSlugs([new FakeTask("Image Cache"), new FakeTask("image-cache")]));
    }
}
