using System.Text.Json;
using Javbuddy.Models;
using Javbuddy.Services.Api;
using Javbuddy.Services.Monitoring;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Tasks;

namespace Javbuddy.Tests.Services.Api;

public class ApiMappersTests
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    [Theory]
    [InlineData("0.13.2+abc123def", "0.13.2")]
    [InlineData("0.13.2", "0.13.2")]
    [InlineData(null, "1.2.3")]
    public void ToVersion_DropsTheSourceRevision(string? informationalVersion, string expected)
    {
        Assert.Equal(expected, ApiMappers.ToVersion(informationalVersion, new Version(1, 2, 3, 0)));
    }

    [Fact]
    public void Utc_MarksAStoredTimeAsUtcWithoutShiftingIt()
    {
        var stored = new DateTime(2026, 12, 15, 10, 0, 0, DateTimeKind.Unspecified);

        var utc = ApiMappers.Utc(stored);

        Assert.Equal(DateTimeKind.Utc, utc.Kind);
        Assert.Equal(stored.Ticks, utc.Ticks);
        Assert.EndsWith("Z\"", JsonSerializer.Serialize(utc, WebJson));
    }

    [Fact]
    public void ToTaskRunStatus_FollowsTheRunsTimestamps()
    {
        var now = DateTime.UtcNow;

        Assert.Equal(TaskRunStatus.Queued, ApiMappers.ToTaskRunStatus(new ScheduledTaskRun { QueuedAt = now }));
        Assert.Equal(TaskRunStatus.Running, ApiMappers.ToTaskRunStatus(new ScheduledTaskRun { QueuedAt = now, StartedAt = now }));
        Assert.Equal(TaskRunStatus.Succeeded, ApiMappers.ToTaskRunStatus(new ScheduledTaskRun { QueuedAt = now, StartedAt = now, EndedAt = now, Success = true }));
        Assert.Equal(TaskRunStatus.Failed, ApiMappers.ToTaskRunStatus(new ScheduledTaskRun { QueuedAt = now, StartedAt = now, EndedAt = now }));
    }

    [Fact]
    public void ToTaskItem_GivesTheSlugAndSpansInSeconds()
    {
        var lastRun = new DateTime(2026, 12, 15, 10, 0, 0);
        var row = new ScheduledTaskRow("Library Rescan", "Syncs.", TimeSpan.FromHours(24), lastRun, TimeSpan.FromSeconds(90), lastRun.AddHours(24));

        var item = ApiMappers.ToTaskItem(row, "library-rescan");

        Assert.Equal("library-rescan", item.Slug);
        Assert.Equal(86400, item.IntervalSeconds);
        Assert.Equal(90, item.LastDurationSeconds);
        Assert.Equal(DateTimeKind.Utc, item.LastRunAt!.Value.Kind);
        Assert.Equal(DateTimeKind.Utc, item.NextRunAt.Kind);
    }

    [Fact]
    public void ToTaskRun_SerializesItsStatusAsAName()
    {
        var run = ApiMappers.ToTaskRun(new ScheduledTaskRun
        {
            Id = 7,
            TaskName = "r18.dev Dump Import",
            QueuedAt = DateTime.UtcNow,
            ErrorMessage = "boom",
            EndedAt = DateTime.UtcNow,
        }, "r18dev-dump-import");

        using var json = JsonDocument.Parse(JsonSerializer.Serialize(run, WebJson));

        Assert.Equal("r18dev-dump-import", json.RootElement.GetProperty("slug").GetString());
        Assert.Equal("failed", json.RootElement.GetProperty("status").GetString());
        Assert.Equal("boom", json.RootElement.GetProperty("error").GetString());
    }

    [Fact]
    public void ToTaskRun_GivesHowAFinishedRunEnded_AsAnOutcomeName()
    {
        var now = DateTime.UtcNow;
        var interrupted = ApiMappers.ToTaskRun(new ScheduledTaskRun { TaskName = "Library Rescan", QueuedAt = now, StartedAt = now, EndedAt = now, Outcome = ScheduledTaskOutcome.Interrupted }, "library-rescan");
        var running = ApiMappers.ToTaskRun(new ScheduledTaskRun { TaskName = "Library Rescan", QueuedAt = now, StartedAt = now }, "library-rescan");
        // A row restored without an outcome is read from its error message.
        var restored = ApiMappers.ToTaskRun(new ScheduledTaskRun { TaskName = "Library Rescan", QueuedAt = now, EndedAt = now, ErrorMessage = ScheduledTaskOutcomes.InterruptedMessage }, "library-rescan");

        using var json = JsonDocument.Parse(JsonSerializer.Serialize(interrupted, WebJson));

        Assert.Equal("failed", json.RootElement.GetProperty("status").GetString());
        Assert.Equal("interrupted", json.RootElement.GetProperty("outcome").GetString());
        Assert.Null(running.Outcome);
        Assert.Equal(TaskRunOutcome.Interrupted, restored.Outcome);
        Assert.Equal(TaskRunOutcome.Cancelled, ApiMappers.ToTaskRunOutcome(ScheduledTaskOutcome.Cancelled));
        Assert.Equal(TaskRunOutcome.Succeeded, ApiMappers.ToTaskRunOutcome(ScheduledTaskOutcome.Succeeded));
        Assert.Equal(TaskRunOutcome.Failed, ApiMappers.ToTaskRunOutcome(ScheduledTaskOutcome.Failed));
    }

    [Fact]
    public void ToTaskItem_GivesTheLastRunsOutcome()
    {
        var lastRun = new DateTime(2026, 12, 15, 10, 0, 0, DateTimeKind.Utc);
        var row = new ScheduledTaskRow("Library Rescan", "Syncs.", TimeSpan.FromHours(24), lastRun, null, lastRun, ScheduledTaskOutcome.Interrupted);

        using var json = JsonDocument.Parse(JsonSerializer.Serialize(ApiMappers.ToTaskItem(row, "library-rescan"), WebJson));

        Assert.Equal("interrupted", json.RootElement.GetProperty("lastOutcome").GetString());
    }

    [Fact]
    public void ToTaskRun_RedactsServerPathsFromTheErrorAndTheSummary()
    {
        var run = ApiMappers.ToTaskRun(new ScheduledTaskRun
        {
            Id = 8,
            TaskName = "Library Rescan",
            QueuedAt = DateTime.UtcNow,
            EndedAt = DateTime.UtcNow,
            ErrorMessage = "Access to the path '/media/jav/ABP-001/a.mkv' is denied.",
            ResultSummary = "Skipped /media/jav/ABP-002 (3 files)",
        }, "library-rescan");

        Assert.DoesNotContain("/media", run.Error);
        Assert.DoesNotContain("/media", run.Summary);
        Assert.Contains("denied", run.Error);
    }

    [Fact]
    public void ToTaskDetail_RedactsServerPathsFromBothRuns()
    {
        var failed = new ScheduledTaskRun { Id = 1, TaskName = "Library Rescan", QueuedAt = DateTime.UtcNow, EndedAt = DateTime.UtcNow, ErrorMessage = "no access to /media/jav/x" };

        var detail = ApiMappers.ToTaskDetail("library-rescan", "Library Rescan", new ScheduledTaskRunState(failed, failed));

        Assert.DoesNotContain("/media", detail.Latest!.Error);
        Assert.DoesNotContain("/media", detail.LastCompleted!.Error);
    }

    [Fact]
    public void ToDiskSpaceItem_NamesTheLocationAndNeverShowsItsPath()
    {
        var item = ApiMappers.ToDiskSpaceItem(new DiskSpaceInfo("/srv/javbuddy/data", 10, 100, null, "Data"));
        var labelled = ApiMappers.ToDiskSpaceItem(new DiskSpaceInfo("/srv/cache", 10, 100, "Image Cache"));

        using var json = JsonDocument.Parse(JsonSerializer.Serialize(item, WebJson));

        Assert.Equal("Data", item.Label);
        Assert.Equal("Image Cache", labelled.Label);
        Assert.Equal(90, item.UsedBytes);
        Assert.False(json.RootElement.TryGetProperty("path", out _));
        Assert.DoesNotContain("/srv", json.RootElement.GetRawText());
    }

    [Fact]
    public void ToSystemStatus_AnUnconfiguredIntegrationIsNotHealthy()
    {
        var report = new SystemHealthReport("23", ["warning"], ConfiguredIntegrations.None, 23, ["Pending1"]);
        SubServiceHealth[] integrations =
        [
            new("Prowlarr", Configured: false, Success: false, "Not configured.", null),
            new("Jellyfin", Configured: true, Success: true, "OK", "http://jf", "10.9"),
        ];

        var status = ApiMappers.ToSystemStatus("0.13.2", DateTime.UtcNow, report, integrations);

        Assert.Equal(23, status.Migrations.Applied);
        Assert.Equal(["Pending1"], status.Migrations.Pending);
        Assert.False(status.Integrations[0].Healthy);
        Assert.True(status.Integrations[1].Healthy);
        Assert.Equal("10.9", status.Integrations[1].Version);
    }

    [Fact]
    public void ToSystemStatus_ReplacesPathsInWhatAnIntegrationAnswered_ButKeepsItsUrl()
    {
        var report = new SystemHealthReport("23", [], ConfiguredIntegrations.None, 23, []);
        SubServiceHealth[] integrations =
        [
            new("Prowlarr", Configured: true, Success: false, "Server returned 500: can't open '/config/My Data/prowlarr.db'", "http://prowlarr.test/base"),
            new("Jellyfin", Configured: true, Success: false, "Could not reach Jellyfin at http://jf.test/web: /run/jf.sock", null),
        ];

        var status = ApiMappers.ToSystemStatus("0.13.2", DateTime.UtcNow, report, integrations);

        Assert.Equal("Server returned 500: can't open '…'", status.Integrations[0].Message);
        Assert.Equal("http://prowlarr.test/base", status.Integrations[0].Url);
        Assert.Equal("Could not reach Jellyfin at http://jf.test/web: …", status.Integrations[1].Message);
    }

    [Fact]
    public void ToSearchResponse_BuildsRootRelativeUrlsAndOnlyLinksArtworkThatExists()
    {
        var withArtwork = new Movie { Id = 1, Code = "ABP-001", MetaTitle = "Meta", Title = "Manual", MetaSourceName = "r18dev", PosterVersion = "v9", Status = MovieStatus.Got, IsFavorite = true };
        var withoutArtwork = new Movie { Id = 2, Code = "FC2-PPV 123", Title = "Manual" };
        var results = new SearchResults(
            [withArtwork, withoutArtwork],
            [new ActorSearchResult(5, "Yua", "Mikami", HasImage: true), new ActorSearchResult(6, "Solo", null, HasImage: false)]);

        var response = ApiMappers.ToSearchResponse(new CountedSearchResults(results, 12, 2));

        Assert.Equal((12, 2), (response.MovieTotal, response.ActorTotal));
        var first = response.Movies[0];
        Assert.Equal("Meta", first.Title);
        Assert.Equal("/movies/ABP-001", first.WebUrl);
        Assert.Equal("/image-cache/ABP-001/poster/thumb?v=v9", first.PosterUrl);
        var second = response.Movies[1];
        Assert.Equal("Manual", second.Title);
        Assert.Equal("/movies/FC2-PPV%20123", second.WebUrl);
        Assert.Null(second.PosterUrl);

        Assert.Equal("Mikami Yua", response.Actors[0].Name);
        Assert.Equal("/actors/Mikami%20Yua", response.Actors[0].WebUrl);
        Assert.Equal("/actor-image/5/thumb", response.Actors[0].ImageUrl);
        Assert.Null(response.Actors[1].ImageUrl);
        Assert.Equal("/actors/Solo", response.Actors[1].WebUrl);
    }

    [Fact]
    public void ToSearchResponse_SerializesTheMovieStatusAsAName_AndNoEntityFields()
    {
        var results = new SearchResults([new Movie { Id = 1, Code = "ABP-001", Status = MovieStatus.Got, NfoBaselineJson = "{}" }], []);

        var json = JsonSerializer.Serialize(ApiMappers.ToSearchResponse(new CountedSearchResults(results, 1, 0)), WebJson);

        Assert.Contains("\"status\":\"got\"", json);
        Assert.DoesNotContain("nfoBaselineJson", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("movieActors", json, StringComparison.OrdinalIgnoreCase);
    }
}
