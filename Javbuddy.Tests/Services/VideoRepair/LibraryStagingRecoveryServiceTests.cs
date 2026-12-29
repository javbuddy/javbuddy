using Javbuddy.Services.Movies;
using Javbuddy.Services.SceneRemoval;
using Javbuddy.Services.VideoRepair;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace Javbuddy.Tests.Services.VideoRepair;

/// <summary>What runs at startup after an interrupted rewrite: the files first (see LibraryStagingJournalTests), then the
/// scene removals, again every five minutes.</summary>
public sealed class LibraryStagingRecoveryServiceTests : IDisposable
{
    private static readonly TimeSpan Retry = TimeSpan.FromMinutes(5);

    private readonly TempDirectory root = new();
    private readonly string journalDir;
    private readonly string target;
    private readonly string backup;
    private readonly SignalingFakeTimeProvider clock = new();
    private readonly ISceneRemovalFinisher finisher = Substitute.For<ISceneRemovalFinisher>();
    private readonly ListLogger<LibraryStagingRecoveryService> logger = new();
    private readonly LibraryStagingRecoveryService service;
    private readonly ServiceProvider services;

    public LibraryStagingRecoveryServiceTests()
    {
        journalDir = Path.Combine(root.Path, "journal");
        target = Path.Combine(root.AddMovieFolder("ABC-123"), "ABC-123.mkv");
        backup = VideoFileReplacer.BackupPath(target);
        services = new ServiceCollection().AddScoped(_ => finisher).BuildServiceProvider();
        service = new LibraryStagingRecoveryService(
            TestServices.LibraryStagingJournal(journalDir), services.GetRequiredService<IServiceScopeFactory>(), logger, clock);
    }

    public void Dispose()
    {
        service.Dispose();
        services.Dispose();
        root.Dispose();
    }

    /// <summary>A run that was killed after it had moved the original aside.</summary>
    private void InterruptARewrite()
    {
        var staging = Path.Combine(Path.GetDirectoryName(target)!, $"ABC-123{MovieVersionParser.RepairStagingMarker}{Guid.NewGuid():N}.mkv");
        _ = TestServices.LibraryStagingJournal(journalDir).Begin(new LibraryStagingEntry(target, staging, backup));
        File.WriteAllText(backup, "original");
    }

    // Limited, so that a wait that ignores the stop fails the test instead of hanging the run.
    private Task StopAsync() => service.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));

    private int Passes => finisher.ReceivedCalls().Count();

    [Fact]
    public async Task Start_PutsTheOriginalBack_BeforeItLooksAtSceneRemovals()
    {
        InterruptARewrite();
        string? seen = null;
        finisher.FinishAllAsync(Arg.Any<CancellationToken>()).Returns(_ =>
        {
            seen = File.Exists(target) ? File.ReadAllText(target) : "no video";
            return 0;
        });

        await service.StartAsync(CancellationToken.None);
        await clock.WaitForTimerAsync();

        Assert.Equal("original", seen);
        Assert.Equal([target], Directory.GetFiles(Path.GetDirectoryName(target)!));
        await StopAsync();
    }

    [Fact]
    public async Task ARecoveryThatFails_DoesNotKeepSceneRemovalsFromFinishing()
    {
        if (!RestrictedFolder.Applies) return;
        InterruptARewrite();
        using (new RestrictedFolder(journalDir, UnixFileMode.None))
        {
            await service.StartAsync(CancellationToken.None);
            await clock.WaitForTimerAsync();
        }

        Assert.Equal(1, Passes);
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Error && e.Message == "Cleaning up after interrupted video rewrites failed");
        // Left for the next start.
        Assert.Equal("original", File.ReadAllText(backup));
        Assert.Single(Directory.GetFiles(journalDir));
        await StopAsync();
    }

    [Fact]
    public async Task SceneRemovals_AreTriedAgainEveryFiveMinutes_AlsoAfterAnError()
    {
        finisher.FinishAllAsync(Arg.Any<CancellationToken>()).Returns(_ => 2, _ => throw new IOException("share is gone"), _ => 2, _ => 1, _ => 0);

        await service.StartAsync(CancellationToken.None);
        await clock.WaitForTimerAsync();
        clock.Advance(Retry - TimeSpan.FromSeconds(1));
        Assert.Equal(1, Passes);
        clock.Advance(TimeSpan.FromSeconds(1));
        for (var pass = 2; pass <= 5; pass++)
        {
            await clock.WaitForTimerAsync();
            Assert.Equal(pass, Passes);
            clock.Advance(Retry);
        }

        // Said once for as long as the number stays the same.
        Assert.Equal(["2 scene", "1 scene"], logger.Entries.Where(e => e.Level == LogLevel.Warning).Select(e => e.Message[..7]));
        Assert.Single(logger.Entries, e => e.Level == LogLevel.Error);
        await StopAsync();
    }

    [Fact]
    public async Task Stop_EndsTheWait()
    {
        await service.StartAsync(CancellationToken.None);
        await clock.WaitForTimerAsync();

        await StopAsync();

        Assert.True(service.ExecuteTask!.IsCompletedSuccessfully);
        clock.Advance(Retry);
        Assert.Equal(1, Passes);
    }
}
