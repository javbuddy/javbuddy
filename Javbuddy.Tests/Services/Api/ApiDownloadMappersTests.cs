using System.Text.Json;
using Javbuddy.Models;
using Javbuddy.Services.Api;
using Javbuddy.Services.Prowlarr;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.Torrents;
using Javbuddy.Services.Torrents.SortQueue;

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
    public void ToQueueItem_CarriesNoServerPath_AndRedactsTheError()
    {
        var item = ApiMappers.ToQueueItem(Row(), null, null);

        var json = JsonSerializer.Serialize(item);
        Assert.DoesNotContain("secret", json);
        Assert.StartsWith("Couldn't move ", item.Error, StringComparison.Ordinal);
        Assert.Equal(DownloadStatus.Downloading, item.Status);
        Assert.Null(item.EtaSeconds);
        Assert.Equal(DateTimeKind.Utc, item.GrabbedAt.Kind);
        Assert.Equal("/movies/ABP-123", item.WebUrl);
    }

    [Fact]
    public void ToSortState_IsTheLastCheckOfAFinishedDownload()
    {
        static SortReadiness Checked(SortReadinessState state, params string[] questions) => new("job", state, questions);
        var row = Row();
        row.JavinizerBatchJobId = "job";
        Assert.Null(ApiMappers.ToSortState(row, null, Checked(SortReadinessState.Ready)));
        Assert.DoesNotContain("sort", JsonSerializer.Serialize(ApiMappers.ToQueueItem(row, null, null)), StringComparison.OrdinalIgnoreCase);

        foreach (var status in new[] { TorrentDownloadStatus.Completed, TorrentDownloadStatus.Seeding })
        {
            row.Status = status;
            Assert.All(Enum.GetValues<SortReadinessState>(), s =>
            {
                var (state, questions) = ApiMappers.ToSortState(row, null, Checked(s, "One?", "Two?"))!.Value;
                Assert.Equal(s.ToString(), state.ToString());
                Assert.Equal(["One?", "Two?"], questions);
            });
        }

        // After a restart.
        var unknown = ApiMappers.ToSortState(row, null, null)!.Value;
        Assert.Equal((DownloadSortState.Unavailable, ApiMappers.SortNotChecked), (unknown.State, Assert.Single(unknown.Questions)));
        row.JavinizerBatchJobId = null;
        var never = ApiMappers.ToSortState(row, null, null)!.Value;
        Assert.Equal(DownloadSortState.NotLookedUp, never.State);
        Assert.Empty(never.Questions);
    }

    /// <summary>Also when qBittorrent misses the files that were moved.</summary>
    [Theory]
    [InlineData(SortStage.Waiting, DownloadSortState.Queued, null)]
    [InlineData(SortStage.Merging, DownloadSortState.Sorting, null)]
    [InlineData(SortStage.Organizing, DownloadSortState.Sorting, null)]
    [InlineData(SortStage.Deleting, DownloadSortState.Sorting, null)]
    [InlineData(SortStage.Failed, DownloadSortState.NeedsYou, "disk full")]
    public void ToSortState_ASortComesBeforeTheCheck(SortStage stage, DownloadSortState expected, string? question)
    {
        var row = Row();
        foreach (var status in new[] { TorrentDownloadStatus.Seeding, TorrentDownloadStatus.Error })
        {
            row.Status = status;
            var (state, questions) = ApiMappers.ToSortState(row, new QueuedSort { Stage = stage, Error = question }, new SortReadiness("job", SortReadinessState.Ready, []))!.Value;
            Assert.Equal(expected, state);
            Assert.Equal(question is null ? [] : [question], questions);
        }
    }

    [Fact]
    public void ToSortQuestions_HasNoServerPath_AndIsCut()
    {
        var questions = ApiMappers.ToSortQuestions(
            ["No room in /media/secret library/sub.", "Gone: /downloads/secret-content/a b.mp4", $"{new string('x', ApiMappers.MaxSortQuestionLength - 2)}\U0001F3AC tail"],
            Row(),
            "/media/secret library/");

        Assert.Equal(["No room in …", "Gone: … b.mp4", $"{new string('x', ApiMappers.MaxSortQuestionLength - 2)}…"], questions);
    }

    /// <summary>A known folder is only replaced with all of the path it starts, as far as one can tell.</summary>
    [Theory]
    [InlineData("/data", "Locked: /data/private/x.nfo", "Locked: …")]
    [InlineData("/data", "Locked: '/data/private folder/x.nfo'.", "Locked: '…'.")]
    [InlineData("/library/jav", "Not in /library/jav-vr/Studio/x but in /library/jav", "Not in … but in …")]
    [InlineData("/library/jav", "Not in /mnt/library/jav/x.", "Not in …")]
    [InlineData("/library/jav", "See https://example.test/library/jav/x", "See https://example.test/library/jav/x")]
    [InlineData("/media/My Movies/", "No room in /media/My Movies, or /media/My Movies/Studio/x is locked", "No room in … or … is locked")]
    [InlineData("/media/My Movies", "No room in /media/My Movies", "No room in …")]
    [InlineData("/media/My Movies", "Locked: \"/media/My Movies/Some Studio/x y.nfo\"", "Locked: \"…\"")]
    // Another folder: only as much as without knowing any.
    [InlineData("/media/My Movies", "Locked: /media/My Movies-vr/x", "Locked: … Movies-vr/x")]
    [InlineData(@"D:\My Movies", @"Locked: D:\My Movies\Studio\x.nfo", "Locked: …")]
    public void ToSortQuestions_LeavesNoMoreOfAPathThanRedactingItWould(string folder, string question, string expected)
    {
        var said = Assert.Single(ApiMappers.ToSortQuestions([question], Row(), folder));

        Assert.Equal(expected, said);
        Assert.True(said.Length <= ApiMappers.RedactPaths(question)!.Length);
    }

    /// <summary>It has no job, so nothing checks it again.</summary>
    [Fact]
    public void ToSortState_OfOneWhoseLookupNeverStarted_KeepsTheReason_AndSaysHowToTryAgain()
    {
        var row = Row();
        (row.Status, row.JavinizerBatchJobId) = (TorrentDownloadStatus.Completed, null);

        var (state, questions) = ApiMappers.ToSortState(row, null, new SortReadiness(null, SortReadinessState.Unavailable, ["refused"]))!.Value;

        Assert.Equal(DownloadSortState.Unavailable, state);
        Assert.Equal(["refused", ApiMappers.SortLookupFailed], questions);
    }

    [Fact]
    public void ToHistoryItem_CarriesTheSortAndRemoveTimes_AndNoPath()
    {
        var row = Row();
        row.SortedAt = new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Unspecified);
        row.RemovedFromClientAt = new DateTime(2026, 1, 3, 0, 0, 0, DateTimeKind.Unspecified);

        var item = ApiMappers.ToHistoryItem(row);

        Assert.Equal(DateTimeKind.Utc, item.SortedAt!.Value.Kind);
        Assert.Equal(row.RemovedFromClientAt, item.RemovedAt);
        var json = JsonSerializer.Serialize(item);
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

        var item = ApiMappers.ToReleaseItem(new ApiHandoff("0123", DateTimeOffset.UnixEpoch), release, "ABP-123");

        Assert.Equal("0123", item.ReleaseId);
        Assert.Equal((12, 4, "torrent"), (item.AgeDays, item.Seeders, item.Protocol));
        Assert.DoesNotContain("secret", JsonSerializer.Serialize(item));
    }

    [Fact]
    public void ToReleaseItem_UnsetPublishDate_IsNull() =>
        Assert.Null(ApiMappers.ToReleaseItem(new ApiHandoff("0", DateTimeOffset.UnixEpoch), new ReleaseResourceDto(), "ABP-123").PublishDate);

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
