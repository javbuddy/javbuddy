using Javbuddy.Models;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.Torrents;

namespace Javbuddy.Tests.Services.Torrents;

/// <summary>Which torrent a removal takes for a download without a hash. What the sync takes is in
/// QBittorrentSyncTaskTests.</summary>
public class TorrentPairingTests
{
    private static readonly DateTime Start = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    private static TorrentDownload Grab(int id, int second, string? hash = null, string code = "ABC-123", bool takenOver = false) =>
        new() { Id = id, MovieCode = code, GrabbedAt = Start.AddSeconds(second), Hash = hash, AddedOutsideJavbuddy = takenOver };

    private static QBittorrentTorrentDto Torrent(string hash, int second, string tags = "ABC-123") =>
        new() { Hash = hash, Tags = tags, AddedOn = new DateTimeOffset(Start.AddSeconds(second)).ToUnixTimeSeconds() };

    /// <summary>The hash found for each download being removed that got one.</summary>
    private static Dictionary<int, string?> Find(TorrentDownload[] tracked, QBittorrentTorrentDto[] torrents, params int[] removing) =>
        TorrentPairing.PairForRemoval(tracked, torrents, TorrentPairing.ClaimedHashes(tracked), removing.ToHashSet())
            .ToDictionary(p => p.Key.Id, p => p.Value.Hash);

    [Fact]
    public void AFreshGrab_GetsTheTorrentWithItsTag()
    {
        var found = Find([Grab(1, 0)], [Torrent("other", 0, "ABC-124"), Torrent("own", 0, "favorite, abc-123"), new QBittorrentTorrentDto { Tags = "ABC-123" }], 1);

        Assert.Equal(new() { [1] = "own" }, found);
    }

    [Theory]
    [InlineData(1, "first")]
    [InlineData(2, "second")]
    public void OneOfTwoFreshGrabs_GetsItsOwnTorrent(int removing, string hash)
    {
        var found = Find([Grab(1, 0), Grab(2, 20)], [Torrent("second", 19), Torrent("first", 0)], removing);

        Assert.Equal(new() { [removing] = hash }, found);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(1, 2)]
    public void WithFewerTorrentsThanGrabs_NoneIsTaken(params int[] removing) =>
        Assert.Empty(Find([Grab(1, 0), Grab(2, 20)], [Torrent("first", 0)], removing));

    [Fact]
    public void WithMoreTorrentsThanGrabs_NoneIsTaken() =>
        // The second one's download isn't saved yet.
        Assert.Empty(Find([Grab(1, 0)], [Torrent("first", 0), Torrent("being grabbed", 5)], 1));

    [Fact]
    public void TorrentsAddedInTheSameSecond_AreOnlyTakenTogether()
    {
        TorrentDownload[] grabs = [Grab(1, 0), Grab(2, 0)];
        QBittorrentTorrentDto[] torrents = [Torrent("one", 0), Torrent("two", 0)];

        Assert.Empty(Find(grabs, torrents, 1));
        Assert.Empty(Find(grabs, torrents, 2));
        Assert.Equal(["one", "two"], Find(grabs, torrents, 1, 2).Values.Order());
    }

    [Fact]
    public void AnotherDownloadsTorrent_IsNotTaken()
    {
        TorrentDownload[] grabs = [Grab(1, 0, hash: "OLD"), Grab(2, 20)];

        Assert.Empty(Find(grabs, [Torrent("old", 0)], 2));
        Assert.Equal(new() { [2] = "new" }, Find(grabs, [Torrent("old", 0), Torrent("new", 20)], 2));
    }

    [Fact]
    public void AnEarlierGrab_DoesNotGetTheTorrentAddedAfterALaterOnes()
    {
        // The sync gave the later grab the earlier one's torrent, as its own hadn't shown up yet.
        Assert.Empty(Find([Grab(1, 0), Grab(2, 20, hash: "first")], [Torrent("first", 0), Torrent("second", 20)], 1));
    }

    [Fact]
    public void ATakenOverDownload_KeepsItsTorrent_AndDoesNotGetInTheWay()
    {
        // Taken over after the grab, though its torrent is older.
        TorrentDownload[] downloads = [Grab(1, 0), Grab(2, 30, hash: "mine", takenOver: true)];

        Assert.Empty(Find(downloads, [Torrent("mine", -60)], 1));
        Assert.Equal(new() { [1] = "own" }, Find(downloads, [Torrent("mine", -60), Torrent("own", 0)], 1));
    }

    [Fact]
    public void ATorrentFromLongBeforeTheGrab_IsNotTaken()
    {
        var leftover = Torrent("leftover", -3600);

        Assert.Empty(Find([Grab(1, 0)], [leftover], 1));
        Assert.Equal(new() { [1] = "own" }, Find([Grab(1, 0)], [leftover, Torrent("own", -5)], 1));
    }

    [Fact]
    public void SeveralMovies_ArePairedOnTheirOwn()
    {
        var found = Find(
            [Grab(1, 0), Grab(2, 0, code: "ABC-124"), Grab(3, 0, code: "ABC-125")],
            [Torrent("one", 0), Torrent("three", 0, "ABC-125")],
            1, 2);

        Assert.Equal(new() { [1] = "one" }, found);
    }
}
