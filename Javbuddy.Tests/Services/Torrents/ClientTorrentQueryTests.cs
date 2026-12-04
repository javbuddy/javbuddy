using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.Torrents;

namespace Javbuddy.Tests.Services.Torrents;

public class ClientTorrentQueryTests
{
    private static ClientTorrent T(string name, long added = 0, long size = 0, double progress = 1, string state = "stalledUP",
        string category = "", string tags = "", long completed = 0, int? trackedId = null, string? trackedCode = null, string? path = null) =>
        new(new QBittorrentTorrentDto
        {
            Hash = name,
            Name = name,
            AddedOn = added,
            Size = size,
            Progress = progress,
            State = state,
            Category = category,
            Tags = tags,
            CompletionOn = completed,
            ContentPath = path
        }, trackedId, trackedCode, null);

    private static string[] Names(IEnumerable<ClientTorrent> torrents) => [.. torrents.Select(t => t.Torrent.Name!)];

    [Theory]
    [InlineData("downloading", ClientTorrentStatus.Downloading)]
    [InlineData("stalledDL", ClientTorrentStatus.Downloading)]
    [InlineData("metaDL", ClientTorrentStatus.Downloading)]
    [InlineData("uploading", ClientTorrentStatus.Finished)]
    [InlineData("stalledUP", ClientTorrentStatus.Finished)]
    [InlineData("stoppedUP", ClientTorrentStatus.Finished)]
    [InlineData("pausedUP", ClientTorrentStatus.Finished)]
    [InlineData("stoppedDL", ClientTorrentStatus.Paused)]
    [InlineData("pausedDL", ClientTorrentStatus.Paused)]
    [InlineData("error", ClientTorrentStatus.Error)]
    [InlineData("missingFiles", ClientTorrentStatus.Error)]
    [InlineData("moving", ClientTorrentStatus.All)]
    [InlineData(null, ClientTorrentStatus.All)]
    public void StatusOf_GroupsQBittorrentStates(string? state, ClientTorrentStatus expected) =>
        Assert.Equal(expected, ClientTorrentQuery.StatusOf(state));

    [Fact]
    public void Default_ListsEverything_NewestAddedFirst()
    {
        var result = new ClientTorrentQuery().Apply([T("old", added: 1), T("new", added: 3), T("mid", added: 2)]);

        Assert.Equal(["new", "mid", "old"], Names(result));
    }

    [Fact]
    public void Search_MatchesNamePathOrTrackedCode_IgnoringCase()
    {
        var torrents = new[]
        {
            T("IPX-777 4K"),
            T("folder pack", path: "/downloads/ipx-stuff/a.mp4"),
            T("renamed", trackedId: 1, trackedCode: "IPX-001"),
            T("unrelated")
        };

        var result = new ClientTorrentQuery(Search: " ipx ").Apply(torrents);

        Assert.Equal(["IPX-777 4K", "folder pack", "renamed"], Names(result));
    }

    [Fact]
    public void StatusAndTracking_Filter()
    {
        var torrents = new[]
        {
            T("seeding untracked"),
            T("seeding tracked", trackedId: 1, trackedCode: "A-1"),
            T("downloading", progress: 0.5, state: "downloading")
        };

        Assert.Equal(["seeding untracked"],
            Names(new ClientTorrentQuery(Status: ClientTorrentStatus.Finished, Tracking: ClientTorrentTracking.NotTracked).Apply(torrents)));
        Assert.Equal(["seeding tracked"], Names(new ClientTorrentQuery(Tracking: ClientTorrentTracking.Tracked).Apply(torrents)));
        Assert.Equal(["downloading"], Names(new ClientTorrentQuery(Status: ClientTorrentStatus.Downloading).Apply(torrents)));
    }

    [Fact]
    public void CategoryAndTag_FilterByExactValueOrNone()
    {
        var torrents = new[]
        {
            T("cat", category: "movies"),
            T("uncat"),
            T("tagged", tags: "4k, manual"),
            T("other tag", category: "movies", tags: "manual-ish")
        };

        Assert.Equal(["cat", "other tag"], Names(new ClientTorrentQuery(Category: "movies").Apply(torrents)));
        Assert.Equal(["uncat", "tagged"], Names(new ClientTorrentQuery(Category: ClientTorrentQuery.None).Apply(torrents)));
        Assert.Equal(["tagged"], Names(new ClientTorrentQuery(Tag: "manual").Apply(torrents)));
        Assert.Equal(["cat", "uncat"], Names(new ClientTorrentQuery(Tag: ClientTorrentQuery.None).Apply(torrents)));
    }

    [Fact]
    public void Sort_ByEachColumn_InBothDirections()
    {
        var torrents = new[]
        {
            T("b", added: 1, size: 30, progress: 1, category: "x", completed: 10),
            T("A", added: 2, size: 10, progress: 0.2, state: "downloading", category: "Y", completed: 0),
            T("c", added: 3, size: 20, progress: 1, category: "", completed: 20)
        };

        Assert.Equal(["A", "b", "c"], Names(new ClientTorrentQuery(Sort: ClientTorrentSort.Name, Descending: false).Apply(torrents)));
        Assert.Equal(["b", "c", "A"], Names(new ClientTorrentQuery(Sort: ClientTorrentSort.Size).Apply(torrents)));
        Assert.Equal(["A", "c", "b"], Names(new ClientTorrentQuery(Sort: ClientTorrentSort.Size, Descending: false).Apply(torrents)));
        Assert.Equal(["c", "b", "A"], Names(new ClientTorrentQuery(Sort: ClientTorrentSort.Progress).Apply(torrents)));
        Assert.Equal(["c", "b", "A"], Names(new ClientTorrentQuery(Sort: ClientTorrentSort.Completed).Apply(torrents)));
        Assert.Equal(["c", "b", "A"], Names(new ClientTorrentQuery(Sort: ClientTorrentSort.Category, Descending: false).Apply(torrents)));
    }

    [Fact]
    public void Sort_ByCompleted_TreatsAnUnfinishedTorrentAsNeverCompleted()
    {
        // qBittorrent keeps the old completion time after a recheck finds data missing.
        var torrents = new[] { T("rechecked", progress: 0, state: "stalledDL", completed: 99), T("done", completed: 5) };

        Assert.Equal(["done", "rechecked"], Names(new ClientTorrentQuery(Sort: ClientTorrentSort.Completed).Apply(torrents)));
    }

    [Theory]
    [InlineData(ClientTorrentSort.Added, true)]
    [InlineData(ClientTorrentSort.Size, true)]
    [InlineData(ClientTorrentSort.Name, false)]
    [InlineData(ClientTorrentSort.Category, false)]
    public void ToggleSort_NewColumnStartsInItsDefaultDirection(ClientTorrentSort sort, bool descending)
    {
        var next = new ClientTorrentQuery(Sort: ClientTorrentSort.Progress).ToggleSort(sort);

        Assert.Equal(sort, next.Sort);
        Assert.Equal(descending, next.Descending);
    }

    [Fact]
    public void ToggleSort_SameColumnReverses()
    {
        var next = new ClientTorrentQuery().ToggleSort(ClientTorrentSort.Added);

        Assert.Equal(ClientTorrentSort.Added, next.Sort);
        Assert.False(next.Descending);
    }

    [Fact]
    public void HasFilters_IgnoresSortAndBlankSearch()
    {
        Assert.False(new ClientTorrentQuery(Search: "  ", Sort: ClientTorrentSort.Size).HasFilters);
        Assert.True(new ClientTorrentQuery(Tag: ClientTorrentQuery.None).HasFilters);
    }
}
