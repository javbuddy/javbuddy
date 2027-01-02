using Javbuddy.Services.Api;
using Javbuddy.Services.Tasks;

namespace Javbuddy.Tests.Services.Api;

public class ApiTaskSlugsTests
{
    private sealed class FakeTask(string name, string slug, bool showInTasksUi = true) : IScheduledTask
    {
        public string Name => name;
        public string Slug => slug;
        public string Description => "";
        public bool ShowInTasksUi => showInTasksUi;
        public TimeSpan GetInterval() => TimeSpan.FromHours(1);
        public Task<string?> RunAsync(CancellationToken ct, IProgress<TaskProgress> progress) => Task.FromResult<string?>(null);
    }

    [Fact]
    public void FindName_ResolvesASlugToItsTasksName()
    {
        var slugs = new ApiTaskSlugs([new FakeTask("Library Rescan", "library-rescan"), new FakeTask("r18.dev Dump Import", "r18dev-dump-import")]);

        Assert.Equal("Library Rescan", slugs.FindName("library-rescan"));
        Assert.Equal("r18.dev Dump Import", slugs.FindName("r18dev-dump-import"));
    }

    [Fact]
    public void Slug_DoesNotFollowTheDisplayName()
    {
        var slugs = new ApiTaskSlugs([new FakeTask("Rescan the Library", "library-rescan")]);

        Assert.Equal("Rescan the Library", slugs.FindName("library-rescan"));
        Assert.Equal("library-rescan", slugs.SlugOf("Rescan the Library"));
        Assert.Null(slugs.FindName("rescan-the-library"));
    }

    [Fact]
    public void FindName_UnknownSlugOrNotExactlyTheSlug_IsNull()
    {
        var slugs = new ApiTaskSlugs([new FakeTask("Library Rescan", "library-rescan")]);

        Assert.Null(slugs.FindName("nope"));
        Assert.Null(slugs.FindName("Library Rescan"));
        Assert.Null(slugs.FindName("LIBRARY-RESCAN"));
    }

    [Fact]
    public void All_AreTheSlugsOfTheTasksShown_InOrder()
    {
        var slugs = new ApiTaskSlugs([new FakeTask("Library Rescan", "library-rescan"), new FakeTask("qBittorrent Sync", "qbittorrent-sync", showInTasksUi: false), new FakeTask("Image Cache", "image-cache")]);

        Assert.Equal(["image-cache", "library-rescan"], slugs.All);
    }

    [Fact]
    public void FindName_LeavesOutTasksHiddenFromSystemTasks()
    {
        var slugs = new ApiTaskSlugs([new FakeTask("qBittorrent Sync", "qbittorrent-sync", showInTasksUi: false)]);

        Assert.Null(slugs.FindName("qbittorrent-sync"));
    }

    [Fact]
    public void Constructor_TwoTasksWithTheSameSlug_Throws()
    {
        Assert.Throws<InvalidOperationException>(() => new ApiTaskSlugs([new FakeTask("Image Cache", "image-cache"), new FakeTask("Picture Cache", "image-cache")]));
    }
}
