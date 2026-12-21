using System.Text.Json;
using Javbuddy.Models;
using Javbuddy.Services.Api;
using Javbuddy.Services.Prowlarr;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.Torrents;

namespace Javbuddy.Tests.Services.Api;

public class ApiDownloadMappersTests
{
    [Fact]
    public void ToDownloadStatus_MapsEveryStatus() =>
        Assert.All(Enum.GetValues<TorrentDownloadStatus>(), s => Assert.Equal(s.ToString(), ApiMappers.ToDownloadStatus(s).ToString()));

    [Theory]
    [InlineData("downloading", ClientTorrentState.Downloading)]
    [InlineData("stalledUP", ClientTorrentState.Finished)]
    [InlineData("stoppedDL", ClientTorrentState.Paused)]
    [InlineData("missingFiles", ClientTorrentState.Error)]
    [InlineData("moving", ClientTorrentState.Other)]
    [InlineData(null, ClientTorrentState.Other)]
    public void ToClientTorrentState_GroupsAsActivityTorrentsDoes(string? state, ClientTorrentState expected) =>
        Assert.Equal(expected, ApiMappers.ToClientTorrentState(state));

    [Theory]
    [InlineData(120L, 120L)]
    [InlineData(0L, 0L)]
    [InlineData(8_640_000L, null)]
    [InlineData(-1L, null)]
    [InlineData(null, null)]
    public void ToEta_DropsQBittorrentsNoEstimate(long? seconds, long? expected) =>
        Assert.Equal(expected, ApiMappers.ToEta(seconds));

    [Fact]
    public void FromUnixSeconds_IsUtc_AndNeverIsNull()
    {
        Assert.Equal(new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc), ApiMappers.FromUnixSeconds(1704067200));
        Assert.Equal(DateTimeKind.Utc, ApiMappers.FromUnixSeconds(1704067200)!.Value.Kind);
        Assert.Null(ApiMappers.FromUnixSeconds(0));
        Assert.Null(ApiMappers.FromUnixSeconds(-1));
    }

    private static TorrentDownload Row() => new()
    {
        Id = 4,
        MovieId = 2,
        MovieCode = "ABP-123",
        ReleaseTitle = "ABP-123 1080p",
        Indexer = "Nyaa",
        Size = 5000,
        SourceUrl = "http://prowlarr.test/download?apikey=secret",
        Hash = "abc",
        SavePath = "/downloads/secret-save",
        ContentPath = "/downloads/secret-content",
        Status = TorrentDownloadStatus.Downloading,
        Progress = 0.25,
        DownloadSpeedBytesPerSec = 100,
        EtaSeconds = 8_640_000,
        GrabbedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Unspecified),
        ErrorMessage = "Couldn't move /downloads/secret-content/file.mp4",
    };

    [Fact]
    public void ToQueueItem_CarriesNoUrlOrServerPath_AndRedactsTheError()
    {
        var item = ApiMappers.ToQueueItem(Row(), "/jb");

        var json = JsonSerializer.Serialize(item);
        Assert.DoesNotContain("apikey", json);
        Assert.DoesNotContain("secret", json);
        Assert.Equal(DownloadStatus.Downloading, item.Status);
        Assert.Null(item.EtaSeconds);
        Assert.Equal(DateTimeKind.Utc, item.GrabbedAt.Kind);
        Assert.Equal("/jb/movies/ABP-123", item.WebUrl);
    }

    [Fact]
    public void ToHistoryItem_CarriesTheSortAndRemoveTimes_AndNoUrlOrPath()
    {
        var row = Row();
        row.SortedAt = new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Unspecified);
        row.RemovedFromClientAt = new DateTime(2026, 1, 3, 0, 0, 0, DateTimeKind.Unspecified);

        var item = ApiMappers.ToHistoryItem(row, "");

        Assert.Equal(DateTimeKind.Utc, item.SortedAt!.Value.Kind);
        Assert.Equal(row.RemovedFromClientAt, item.RemovedAt);
        var json = JsonSerializer.Serialize(item);
        Assert.DoesNotContain("apikey", json);
        Assert.DoesNotContain("secret", json);
    }

    [Fact]
    public void ToReleaseItem_HasTheHandoffId_AndNoDownloadOrMagnetUrl()
    {
        var release = new ReleaseResourceDto
        {
            Guid = "http://prowlarr.test/guid?apikey=secret",
            Title = "ABP-123",
            Indexer = "Nyaa",
            IndexerId = 3,
            Size = 1000,
            Seeders = 4,
            Leechers = 1,
            Age = 12,
            PublishDate = new DateTime(2025, 12, 1, 0, 0, 0, DateTimeKind.Utc),
            DownloadUrl = "http://prowlarr.test/download?apikey=secret",
            MagnetUrl = "magnet:?xt=urn:btih:secret",
            Protocol = "torrent",
        };

        var item = ApiMappers.ToReleaseItem(new ApiHandoff("0123", DateTimeOffset.UnixEpoch), release);

        Assert.Equal("0123", item.ReleaseId);
        Assert.Equal((12, 4, "torrent"), (item.AgeDays, item.Seeders, item.Protocol));
        Assert.DoesNotContain("secret", JsonSerializer.Serialize(item));
    }

    [Fact]
    public void ToReleaseItem_UnsetPublishDate_IsNull() =>
        Assert.Null(ApiMappers.ToReleaseItem(new ApiHandoff("0", DateTimeOffset.UnixEpoch), new ReleaseResourceDto()).PublishDate);

    [Fact]
    public void ToClientTorrentItem_SplitsTags_DropsPaths_AndAnUnfinishedTorrentHasNoCompletion()
    {
        var torrent = new ClientTorrent(
            new QBittorrentTorrentDto
            {
                Hash = "abc",
                Name = "ABP-123.1080p",
                Size = 10,
                Progress = 0.5,
                State = "downloading",
                Category = "",
                Tags = "javbuddy, ABP-123",
                SavePath = "/downloads/secret",
                ContentPath = "/downloads/secret/ABP-123",
                Eta = 60,
                AddedOn = 1704067200,
                CompletionOn = 1704067300,
            },
            7,
            "ABP-123",
            "ABP-123");

        var item = ApiMappers.ToClientTorrentItem(torrent);

        Assert.Equal(["javbuddy", "ABP-123"], item.Tags);
        Assert.Null(item.Category);
        Assert.Null(item.CompletedAt);
        Assert.Equal(ClientTorrentState.Downloading, item.Status);
        Assert.Equal((7, "ABP-123", 60L), (item.TrackedDownloadId!.Value, item.TrackedMovieCode, item.EtaSeconds!.Value));
        Assert.DoesNotContain("secret", JsonSerializer.Serialize(item));
    }

    [Fact]
    public void Contracts_SerializeTheirStatusesLowercase()
    {
        Assert.Equal("\"downloading\"", JsonSerializer.Serialize(DownloadStatus.Downloading));
        Assert.Equal("\"finished\"", JsonSerializer.Serialize(ClientTorrentState.Finished));
        Assert.Contains("\"PreviousStatus\":\"got\"", JsonSerializer.Serialize(new DeletedMovieItem(1, "A-1", null, ApiMovieStatus.Got, DateTime.UtcNow, "/movies/A-1")));
    }
}
