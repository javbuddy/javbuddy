using System.Text.RegularExpressions;
using Javbuddy.Services.Metrics;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;

namespace Javbuddy.Tests.Startup;

/// <summary>Pins the metric names and labels the real app's /metrics endpoint exposes (after the OpenTelemetry
/// Prometheus exporter's unit and <c>_total</c> suffixing), which users build dashboards and alerts on. A change here
/// is a breaking change for them: update docs/configuration.md's "Metrics" table and the CHANGELOG with it.
/// Isolated because another test's JavbuddyMetrics, disposed mid-test, would deactivate this app's shared metric
/// streams (see <see cref="JavbuddyMeterIsolatedCollection"/>).</summary>
[Collection(JavbuddyMeterIsolatedCollection.Name)]
[Trait(SerialTests.Trait, SerialTests.Value)]
public sealed partial class PrometheusMetricsEndpointTests(ApiAppFactory factory) : IClassFixture<ApiAppFactory>
{
    /// <summary>Every Javbuddy series: exposed name, Prometheus type, and the labels each sample carries.</summary>
    private static readonly Dictionary<string, (string Type, string[] Labels)> Expected = new()
    {
        ["javbuddy_scheduled_task_runs_total"] = ("counter", ["task", "outcome"]),
        ["javbuddy_scheduled_task_duration_seconds"] = ("histogram", ["task"]),
        ["javbuddy_scheduled_task_last_success_timestamp_seconds"] = ("gauge", ["task"]),
        ["javbuddy_image_cache_conversions_total"] = ("counter", []),
        ["javbuddy_image_cache_files"] = ("gauge", []),
        ["javbuddy_image_cache_bytes"] = ("gauge", []),
        ["javbuddy_torrent_grabs_total"] = ("counter", ["outcome"]),
        ["javbuddy_vr_merge_jobs_total"] = ("counter", ["outcome"]),
        ["javbuddy_vr_merge_active_jobs"] = ("gauge", []),
        ["javbuddy_ffmpeg_runs_total"] = ("counter", ["operation", "outcome"]),
        ["javbuddy_ffmpeg_duration_seconds"] = ("histogram", ["operation"]),
        ["javbuddy_ffmpeg_gate_wait_seconds"] = ("histogram", ["gate"]),
        ["javbuddy_ffmpeg_input_media_seconds_total"] = ("counter", ["operation"]),
        ["javbuddy_ffmpeg_output_bytes_total"] = ("counter", ["operation"]),
        ["javbuddy_ffmpeg_input_bytes_total"] = ("counter", ["operation"]),
        ["javbuddy_ffmpeg_speed_ratio"] = ("histogram", ["operation"]),
        ["javbuddy_ffmpeg_failures_total"] = ("counter", ["operation", "reason"]),
        ["javbuddy_ffmpeg_kills_total"] = ("counter", ["operation"]),
        ["javbuddy_ffmpeg_priority_downgrade_failures_total"] = ("counter", []),
        ["javbuddy_ffmpeg_binary_available"] = ("gauge", []),
        ["javbuddy_ffmpeg_binary_info"] = ("gauge", ["version"]),
        ["javbuddy_ffmpeg_active_processes"] = ("gauge", ["gate"]),
        ["javbuddy_ffmpeg_gate_queue_depth"] = ("gauge", ["gate"]),
        ["javbuddy_last_backup_age_seconds"] = ("gauge", []),
        ["javbuddy_library_video_files_by_codec"] = ("gauge", ["codec"]),
        ["javbuddy_library_video_files_by_resolution"] = ("gauge", ["resolution_bucket"]),
        ["javbuddy_library_video_files_by_container"] = ("gauge", ["container"]),
        ["javbuddy_movies"] = ("gauge", ["status"]),
        ["javbuddy_actors"] = ("gauge", []),
    };

    /// <summary>Every value an <c>outcome</c> label may have. Dashboards share one query across series because of it, so
    /// a new way for something to end takes one of these words, not a synonym (<c>success</c>, <c>error</c>).</summary>
    private static readonly string[] Outcomes = ["cancelled", "failed", "succeeded"];

    [Fact]
    public async Task Metrics_OutcomeLabels_UseTheSameWordsOnEverySeries()
    {
        using var client = factory.CreateClient();
        Record(factory.Services.GetRequiredService<JavbuddyMetrics>());

        var body = await client.GetStringAsync("/metrics");

        var outcomes = body.Split('\n')
            .Where(l => l.StartsWith("javbuddy_", StringComparison.Ordinal))
            .Select(l => (Series: l[..l.IndexOfAny(['{', ' '])], Outcome: OutcomeValue().Match(l)))
            .Where(s => s.Outcome.Success)
            .GroupBy(s => s.Series, s => s.Outcome.Groups[1].Value)
            .ToDictionary(g => g.Key, g => g.Distinct().Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(
            Expected.Where(e => e.Value.Labels.Contains("outcome")).Select(e => e.Key).Order(StringComparer.Ordinal),
            outcomes.Keys.Order(StringComparer.Ordinal));
        Assert.All(outcomes, series => Assert.Equal(
            series.Key == "javbuddy_scheduled_task_runs_total" ? [.. Outcomes.Append("interrupted").Order(StringComparer.Ordinal)] : Outcomes,
            series.Value));
    }

    [Fact]
    public async Task Metrics_ExposesTheDocumentedJavbuddySeries()
    {
        using var client = factory.CreateClient();
        var metrics = factory.Services.GetRequiredService<JavbuddyMetrics>();
        // Counters and histograms only appear once recorded, so record one of each.
        Record(metrics);

        Dictionary<string, string> types = [];
        Dictionary<string, HashSet<string>> labels = [];
        for (var attempt = 0; attempt < 20; attempt++)
        {
            // The gauge refresh may replace these values with the (empty) test library's between scrapes.
            SetGauges(metrics);
            var body = await client.GetStringAsync("/metrics");
            (types, labels) = Parse(body);
            if (Expected.Keys.All(types.ContainsKey)) break;
            await Task.Delay(500);
        }

        var exposed = types.Keys.Where(n => n.StartsWith("javbuddy_", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(Expected.Keys.Order(StringComparer.Ordinal), exposed);
        foreach (var (name, (type, expectedLabels)) in Expected)
        {
            Assert.True(type == types[name], $"{name}: expected type {type}, got {types[name]}");
            var sampleLabels = labels.GetValueOrDefault(name) ?? [];
            foreach (var label in expectedLabels)
            {
                Assert.True(sampleLabels.Contains(label), $"{name} is missing label {label} (has {string.Join(", ", sampleLabels)})");
            }
        }
    }

    private static void Record(JavbuddyMetrics metrics)
    {
        static KeyValuePair<string, object?> Tag(string key, string value) => new(key, value);
        metrics.ExposeScheduledTaskOutcomes("test");
        metrics.RecordScheduledTaskDuration("test", TimeSpan.FromSeconds(1));
        foreach (var outcome in Enum.GetValues<MetricOutcome>())
        {
            metrics.RecordTorrentGrab(outcome);
            metrics.RecordVrMergeJob(outcome);
            metrics.RecordFfmpegRun("probe", outcome);
        }
        metrics.ImageCacheConversions.Add(1);
        metrics.FfmpegDurationSeconds.Record(1, Tag("operation", "probe"));
        metrics.FfmpegGateWaitSeconds.Record(1, Tag("gate", "short"));
        metrics.FfmpegInputMediaSeconds.Add(1, Tag("operation", "probe"));
        metrics.FfmpegOutputBytes.Add(1, Tag("operation", "still"));
        metrics.FfmpegInputBytes.Add(1, Tag("operation", "trickplay"));
        metrics.FfmpegSpeedRatio.Record(1, Tag("operation", "probe"));
        metrics.FfmpegFailures.Add(1, Tag("operation", "probe"), Tag("reason", "other"));
        metrics.FfmpegKills.Add(1, Tag("operation", "probe"));
        metrics.FfmpegPriorityDowngradeFailures.Add(1);
        metrics.RecordScheduledTaskSuccess("test", DateTime.UtcNow);
    }

    private static void SetGauges(JavbuddyMetrics metrics)
    {
        metrics.UpdateFfmpegBinary(true, "7.1");
        metrics.UpdateLastBackup(DateTime.UtcNow);
        metrics.UpdateLibraryComposition(
            new Dictionary<string, int> { ["hevc"] = 1 },
            new Dictionary<string, int> { ["1080p"] = 1 },
            new Dictionary<string, int> { ["mp4"] = 1 });
    }

    /// <summary>Each metric family's type (from <c># TYPE</c>) and the label names its samples carry; a histogram's
    /// <c>_bucket</c>/<c>_sum</c>/<c>_count</c> samples count towards the family.</summary>
    private static (Dictionary<string, string> Types, Dictionary<string, HashSet<string>> Labels) Parse(string body)
    {
        var types = new Dictionary<string, string>();
        var labels = new Dictionary<string, HashSet<string>>();
        foreach (var line in body.Split('\n'))
        {
            if (line.StartsWith("# TYPE ", StringComparison.Ordinal))
            {
                var parts = line.Split(' ');
                types[parts[2]] = parts[3];
                continue;
            }
            if (line.Length == 0 || line[0] == '#') continue;

            var match = SampleLine().Match(line);
            if (!match.Success) continue;
            var family = match.Groups["name"].Value;
            if (!types.ContainsKey(family))
            {
                var sample = family;
                family = types.Keys.FirstOrDefault(t => sample == t + "_bucket" || sample == t + "_sum" || sample == t + "_count") ?? family;
            }
            var set = labels.TryGetValue(family, out var existing) ? existing : labels[family] = [];
            foreach (Match label in LabelName().Matches(match.Groups["labels"].Value))
            {
                set.Add(label.Groups[1].Value);
            }
        }
        return (types, labels);
    }

    [GeneratedRegex(@"^(?<name>[a-zA-Z_:][a-zA-Z0-9_:]*)(\{(?<labels>.*)\})?\s")]
    private static partial Regex SampleLine();

    [GeneratedRegex(@"[{,]outcome=""([^""]*)""")]
    private static partial Regex OutcomeValue();

    [GeneratedRegex(@"([a-zA-Z_][a-zA-Z0-9_]*)=""")]
    private static partial Regex LabelName();
}
