using Javbuddy.Services.Ffmpeg;
using Javbuddy.Services.Movies;
using Javbuddy.Services.VideoRepair;
using Javbuddy.Services.VrMerge;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Javbuddy.Tests.Services.VideoRepair;

/// <summary>The journal lives in a temp "data folder", the videos in a temp "library" folder; an
/// interrupted run is simulated by recording an entry and never disposing it, then recovering with
/// a fresh journal instance, as the next process start would.</summary>
public sealed class LibraryStagingJournalTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("javbuddy-staging-journal-").FullName;
    private readonly string journalDir;
    private readonly string library;
    private readonly string target;

    public LibraryStagingJournalTests()
    {
        journalDir = Path.Combine(root, "data", "file-operations");
        library = Path.Combine(root, "library", "ABC-123");
        Directory.CreateDirectory(library);
        target = Path.Combine(library, "ABC-123.mkv");
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private string Staging(string marker = MovieVersionParser.RepairStagingMarker) =>
        Path.Combine(library, $"ABC-123{marker}{Guid.NewGuid():N}.mkv");

    private static string Write(string path, string content)
    {
        File.WriteAllText(path, content);
        return path;
    }

    /// <summary>Records an entry the way a run does, then "crashes" (never disposes it).</summary>
    private void Interrupted(LibraryStagingEntry entry) => _ = TestServices.LibraryStagingJournal(journalDir).Begin(entry);

    private Task<int> RecoverOnNextStartAsync() => TestServices.LibraryStagingJournal(journalDir).RecoverAsync();

    private string[] JournalEntries() => Directory.Exists(journalDir) ? Directory.GetFiles(journalDir) : [];

    [Fact]
    public async Task Recover_KilledAfterTheOriginalWasParked_RestoresItAndDeletesTheStagingFile()
    {
        var backup = VideoFileReplacer.BackupPath(target);
        var staging = Staging();
        Interrupted(new LibraryStagingEntry(target, staging, backup));
        Write(backup, "original");
        Write(staging, "rewritten");

        Assert.Equal(1, await RecoverOnNextStartAsync());

        Assert.Equal("original", File.ReadAllText(target));
        Assert.Equal([target], Directory.GetFiles(library));
        Assert.Empty(JournalEntries());
    }

    /// <summary>Records an entry, commits it with <paramref name="committedLength"/> (as a run does
    /// right before parking the original), then "crashes".</summary>
    private void InterruptedAfterCommit(LibraryStagingEntry entry, long committedLength) =>
        TestServices.LibraryStagingJournal(journalDir).Begin(entry).Commit(committedLength);

    [Fact]
    public async Task Recover_KilledAfterTheSwapCompleted_DeletesTheParkedOriginal()
    {
        var backup = VideoFileReplacer.BackupPath(target);
        InterruptedAfterCommit(new LibraryStagingEntry(target, Staging(), backup), "rewritten".Length);
        Write(target, "rewritten");
        Write(backup, "original");

        Assert.Equal(1, await RecoverOnNextStartAsync());

        Assert.Equal("rewritten", File.ReadAllText(target));
        Assert.Equal([target], Directory.GetFiles(library));
        Assert.Empty(JournalEntries());
    }

    [Fact]
    public async Task Recover_TargetAndBackupBothThereWithoutACommit_KeepsBoth()
    {
        // Nothing proves the file at the target is the finished new one (the run never committed).
        var backup = VideoFileReplacer.BackupPath(target);
        Interrupted(new LibraryStagingEntry(target, Staging(), backup));
        Write(target, "something");
        Write(backup, "original");

        Assert.Equal(0, await RecoverOnNextStartAsync());

        Assert.Equal("original", File.ReadAllText(backup));
        Assert.Equal("something", File.ReadAllText(target));
        Assert.Single(JournalEntries());
    }

    [Fact]
    public async Task Recover_TargetLengthDiffersFromTheCommittedOne_KeepsTheParkedOriginal()
    {
        // E.g. a power cut after the rename left the new file empty or short.
        var backup = VideoFileReplacer.BackupPath(target);
        InterruptedAfterCommit(new LibraryStagingEntry(target, Staging(), backup), "rewritten".Length);
        Write(target, "");
        Write(backup, "original");

        Assert.Equal(0, await RecoverOnNextStartAsync());

        Assert.Equal("original", File.ReadAllText(backup));
        Assert.Single(JournalEntries());
    }

    [Fact]
    public async Task Recover_StagingStillThereNextToTargetAndBackup_KeepsTheParkedOriginal()
    {
        // The staging file would have become the target; with it still there, the target isn't it.
        var backup = VideoFileReplacer.BackupPath(target);
        var staging = Staging();
        InterruptedAfterCommit(new LibraryStagingEntry(target, staging, backup), "rewritten".Length);
        Write(target, "rewritten");
        Write(backup, "original");
        Write(staging, "rewritten");

        Assert.Equal(0, await RecoverOnNextStartAsync());

        Assert.Equal("original", File.ReadAllText(backup));
        Assert.True(File.Exists(staging));
    }

    [Fact]
    public async Task Recover_FolderUnreachable_TouchesNothingAndKeepsTheEntry_ThenRestoresOnceItsBack()
    {
        // Simulates an unmounted share: the movie's folder isn't there at the first start.
        var backup = VideoFileReplacer.BackupPath(target);
        var staging = Staging();
        Interrupted(new LibraryStagingEntry(target, staging, backup));
        var parked = Path.Combine(root, "parked");
        Directory.Move(library, parked);

        Assert.Equal(0, await RecoverOnNextStartAsync());
        Assert.Single(JournalEntries());

        Directory.Move(parked, library);
        Write(backup, "original");
        Assert.Equal(1, await RecoverOnNextStartAsync());

        Assert.Equal("original", File.ReadAllText(target));
        Assert.Empty(JournalEntries());
    }

    [Fact]
    public async Task Recover_NothingVisible_KeepsTheEntryForALaterStart()
    {
        // The folder exists (say an empty mount point) but none of the run's files can be seen.
        Interrupted(new LibraryStagingEntry(target, Staging(), VideoFileReplacer.BackupPath(target)));

        Assert.Equal(0, await RecoverOnNextStartAsync());

        Assert.Single(JournalEntries());
    }

    [Fact]
    public async Task Recover_NothingVisibleForLongerThanTheRetention_DropsTheEntry()
    {
        Interrupted(new LibraryStagingEntry(target, Staging(), VideoFileReplacer.BackupPath(target)));
        File.SetLastWriteTimeUtc(Assert.Single(JournalEntries()), DateTime.UtcNow - LibraryStagingJournal.NothingVisibleRetention - TimeSpan.FromDays(1));

        Assert.Equal(1, await RecoverOnNextStartAsync());

        Assert.Empty(JournalEntries());
    }

    [Fact]
    public async Task Recover_KilledWhileProducing_DeletesTheStagingFileAndKeepsTheOriginal()
    {
        var staging = Staging();
        Interrupted(new LibraryStagingEntry(target, staging, VideoFileReplacer.BackupPath(target)));
        Write(target, "original");
        Write(staging, "half");

        await RecoverOnNextStartAsync();

        Assert.Equal("original", File.ReadAllText(target));
        Assert.Equal([target], Directory.GetFiles(library));
    }

    [Fact]
    public async Task Recover_KilledMidMerge_DeletesTheMergeStagingFile()
    {
        var output = Path.Combine(library, "ABC-123.mp4");
        var staging = Path.Combine(library, $"ABC-123{MovieVersionParser.MergeStagingMarker}{Guid.NewGuid():N}.mp4");
        var part = Write(Path.Combine(library, "ABC-123_1.mp4"), "part");
        Interrupted(new LibraryStagingEntry(output, staging, BackupPath: null));
        Write(staging, "half");

        await RecoverOnNextStartAsync();

        Assert.Equal([part], Directory.GetFiles(library));
    }

    [Fact]
    public async Task Recover_OriginalAndBackupBothMissing_KeepsTheStagingFileAndTheEntry()
    {
        var staging = Staging();
        Interrupted(new LibraryStagingEntry(target, staging, VideoFileReplacer.BackupPath(target)));
        Write(staging, "maybe the only copy");

        Assert.Equal(0, await RecoverOnNextStartAsync());

        Assert.Equal("maybe the only copy", File.ReadAllText(staging));
        Assert.Single(JournalEntries());
    }

    [Fact]
    public async Task Recover_NeverTouchesAUsersOwnBakFile()
    {
        var usersBak = Write(target + ".bak", "user's backup");
        Interrupted(new LibraryStagingEntry(target, Staging(), VideoFileReplacer.BackupPath(target)));

        await RecoverOnNextStartAsync();

        Assert.Equal("user's backup", File.ReadAllText(usersBak));
        Assert.False(File.Exists(target));
    }

    [Theory]
    [InlineData("staging-without-marker")]
    [InlineData("backup-not-ours")]
    [InlineData("staging-elsewhere")]
    public async Task Recover_AnEntryWhosePathsArentJavbuddyNames_TouchesNothing(string tamper)
    {
        var staging = tamper switch
        {
            "staging-without-marker" => Path.Combine(library, "ABC-123-extra.mkv"),
            "staging-elsewhere" => Path.Combine(root, "elsewhere" + MovieVersionParser.RepairStagingMarker + "x.mkv"),
            _ => Staging(),
        };
        var backup = tamper == "backup-not-ours" ? target + ".bak" : VideoFileReplacer.BackupPath(target);
        Interrupted(new LibraryStagingEntry(target, staging, backup));
        Write(staging, "keep");
        Write(backup, "keep too");

        await RecoverOnNextStartAsync();

        Assert.Equal("keep", File.ReadAllText(staging));
        Assert.Equal("keep too", File.ReadAllText(backup));
        Assert.False(File.Exists(target));
        Assert.Empty(JournalEntries());
    }

    [Fact]
    public async Task Recover_SkipsARunStillGoingInThisProcess()
    {
        var journal = TestServices.LibraryStagingJournal(journalDir);
        var staging = Staging();
        Write(target, "original");
        using var running = journal.Begin(new LibraryStagingEntry(target, staging, VideoFileReplacer.BackupPath(target)));
        Write(staging, "being written");

        Assert.Equal(0, await journal.RecoverAsync());

        Assert.True(File.Exists(staging));
        Assert.Single(JournalEntries());
    }

    [Fact]
    public void Dispose_KeepsTheEntryWhileAStagingFileIsLeftOver()
    {
        var journal = TestServices.LibraryStagingJournal(journalDir);
        var staging = Staging();

        using (journal.Begin(new LibraryStagingEntry(target, staging, null)))
        {
            Write(staging, "stuck");
        }

        Assert.Single(JournalEntries());
    }

    [Fact]
    public async Task VideoFileReplacer_RecordsTheRunWhileItGoes_AndRemovesTheRecordAfterwards()
    {
        Write(target, "original");
        var journal = TestServices.LibraryStagingJournal(journalDir);
        var ffmpeg = Substitute.For<IFfmpegClient>();
        ffmpeg.ProbeAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new FfprobeMediaInfo { DurationSeconds = 100, VideoStreamCount = 1, AudioStreamCount = 1 });
        string[] duringRun = [];

        var result = await VideoFileReplacer.ReplaceAsync(
            target,
            ffmpeg,
            async (staging, _) =>
            {
                duringRun = JournalEntries();
                await File.WriteAllTextAsync(staging, "rewritten");
                return FfmpegRunResult.Ok();
            },
            _ => null,
            NullLogger.Instance,
            journal,
            CancellationToken.None);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Single(duringRun);
        Assert.Empty(JournalEntries());
        Assert.Equal([target], Directory.GetFiles(library));
    }

    [Fact]
    public async Task VideoFileReplacer_CommitsOnlyAfterTheNewFileIsVerified()
    {
        // Until verification passes the record carries no committed length, so a crash then can
        // never lead recovery to delete a parked original.
        Write(target, "original");
        var journal = TestServices.LibraryStagingJournal(journalDir);
        var ffmpeg = Substitute.For<IFfmpegClient>();
        ffmpeg.ProbeAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new FfprobeMediaInfo { DurationSeconds = 100, VideoStreamCount = 1, AudioStreamCount = 1 });
        LibraryStagingEntry? beforeCommit = null;

        var result = await VideoFileReplacer.ReplaceAsync(
            target,
            ffmpeg,
            async (staging, _) =>
            {
                await File.WriteAllTextAsync(staging, "rewritten!");
                return FfmpegRunResult.Ok();
            },
            _ =>
            {
                beforeCommit = System.Text.Json.JsonSerializer.Deserialize<LibraryStagingEntry>(File.ReadAllText(Assert.Single(JournalEntries())));
                return null;
            },
            NullLogger.Instance,
            journal,
            CancellationToken.None);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Null(beforeCommit!.CommittedLength);
        Assert.Empty(JournalEntries());
    }

    [Fact]
    public void Commit_RecordsTheLengthInTheEntry()
    {
        var record = TestServices.LibraryStagingJournal(journalDir).Begin(new LibraryStagingEntry(target, Staging(), VideoFileReplacer.BackupPath(target)));

        record.Commit(10);

        var stored = System.Text.Json.JsonSerializer.Deserialize<LibraryStagingEntry>(File.ReadAllText(Assert.Single(JournalEntries())));
        Assert.Equal(10, stored!.CommittedLength);
        Assert.Equal(target, stored.TargetPath);
    }

    [Fact]
    public async Task VrMergeService_RecordsTheRunWhileItGoes_AndRemovesTheRecordAfterwards()
    {
        var parts = new[] { "ABC-123_1.mp4", "ABC-123_2.mp4" }
            .Select(name => Write(Path.Combine(library, name), "part"))
            .ToList();
        var journal = TestServices.LibraryStagingJournal(journalDir);
        var ffmpeg = Substitute.For<IFfmpegClient>();
        string[] duringRun = [];
        ffmpeg.ConcatWithChaptersAsync(Arg.Any<FfmpegConcatRequest>(), Arg.Any<IProgress<FfmpegProgress>>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                duringRun = JournalEntries();
                File.WriteAllText(call.Arg<FfmpegConcatRequest>().OutputPath, "half");
                return Task.FromResult(FfmpegRunResult.Failed("ffmpeg died"));
            });

        await new VrMergeService(ffmpeg, journal).MergeAsync(
            new VrMergeRequest
            {
                FolderPath = library,
                CodeBase = "ABC-123",
                OrderedParts = parts.Select(p => new VrMergeCandidatePart { Path = p, Name = Path.GetFileName(p), SizeBytes = 4, DurationSeconds = 10, ChapterTitle = "x", MediaStreams = [new MediaStream(0, "video", "hevc")] }).ToList(),
            },
            progress: null);

        Assert.Single(duringRun);
        Assert.Empty(JournalEntries());
        Assert.Equal(parts.Order(), Directory.GetFiles(library).Order());
    }
}
