using System.Data.Common;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Api;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Tasks;
using Javbuddy.Tests.TestSupport;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;

namespace Javbuddy.Tests.Services.Tasks;

[Collection(Javbuddy.Tests.TestSupport.SqlitePoolCollection.Name)]
[Trait(SerialTests.Trait, SerialTests.Value)]
public sealed class DatabaseMaintenanceTaskTests : IDisposable
{
    private readonly DirectoryInfo dir = Directory.CreateTempSubdirectory("javbuddy-dbmaint-");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        dir.Delete(recursive: true);
    }

    [Fact]
    public async Task RunAsync_WritesPlannerStatistics_AndReclaimsFreePages()
    {
        // A file database in WAL mode, as the app runs it, so the vacuum also has to checkpoint the log back down.
        var dbPath = Path.Combine(dir.FullName, "test.db");
        var factory = new SqliteFileFactory($"Data Source={dbPath};Pooling=False", new SqlitePragmaInterceptor());
        long sizeWithFreePages;
        await using (var db = factory.CreateDbContext())
        {
            await db.Database.EnsureCreatedAsync();
            SqlitePragmaInterceptor.EnableWal(db.Database, NullLogger.Instance);
            db.Tags.AddRange(Enumerable.Range(0, 4000).Select(i => new Tag { Name = $"Tag {i} {new string('x', 150)}" }));
            await db.SaveChangesAsync();
            await db.Tags.Where(t => t.Id > 100).ExecuteDeleteAsync();
            sizeWithFreePages = await SqliteMaintenance.GetSizeBytesAsync(db.Database, CancellationToken.None);
        }

        var summary = await TestServices.DatabaseMaintenanceTask(factory).RunAsync(CancellationToken.None, new Progress<TaskProgress>());

        await using (var db = factory.CreateDbContext())
        {
            var size = await SqliteMaintenance.GetSizeBytesAsync(db.Database, CancellationToken.None);
            Assert.True(size < sizeWithFreePages / 2, $"vacuum should reclaim the deleted rows' pages ({sizeWithFreePages} → {size} bytes)");
            var statistics = await db.Database.SqlQueryRaw<string>("SELECT tbl AS \"Value\" FROM sqlite_stat1").ToListAsync();
            Assert.Contains("Tags", statistics);
        }
        Assert.True(new FileInfo(dbPath).Length < sizeWithFreePages / 2, "the space should be returned to the disk too");
        Assert.StartsWith("optimized statistics, vacuumed ", summary);
    }

    [Fact]
    public async Task ThroughTheRunner_WaitsForOtherBackgroundWork_ThenVacuums()
    {
        var dbPath = Path.Combine(dir.FullName, "busy.db");
        var factory = new SqliteFileFactory($"Data Source={dbPath};Pooling=False", new SqlitePragmaInterceptor());
        await using (var db = factory.CreateDbContext())
        {
            await db.Database.EnsureCreatedAsync();
            SqlitePragmaInterceptor.EnableWal(db.Database, NullLogger.Instance);
            db.Tags.AddRange(Enumerable.Range(0, 4000).Select(i => new Tag { Name = $"Tag {i} {new string('x', 150)}" }));
            await db.SaveChangesAsync();
            await db.Tags.Where(t => t.Id > 100).ExecuteDeleteAsync();
        }
        var gate = new DatabaseMaintenanceGate();
        using var metrics = TestServices.JavbuddyMetrics();
        var runner = new ScheduledTaskRunner(factory, metrics, TestServices.ScheduledTaskChangeNotifier(), new ScheduledTaskCancellationRegistry(),
            new ScheduledTaskRunTracker(TimeProvider.System), NullLogger<ScheduledTaskRunner>.Instance, gate, TimeProvider.System);
        var rescan = await gate.EnterSharedAsync();

        var notices = new List<bool>();
        gate.ExclusiveChanged += () => notices.Add(gate.IsExclusive);

        // The task's own run must not hold the shared access its vacuum waits on.
        var run = runner.RunAsync(new DatabaseMaintenanceTask(factory, gate), CancellationToken.None);
        await using (var db = factory.CreateDbContext())
        {
            await Poll.UntilAsync(
                () => db.ScheduledTaskRuns.AnyAsync(r => r.ProgressStage == "Waiting for other background work to finish"),
                TimeSpan.FromSeconds(30), intervalMs: 100, "the run to report that it's waiting");
            Assert.True(await SqliteMaintenance.GetFreeBytesAsync(db.Database, CancellationToken.None) > 0, "it must not vacuum while other work runs");
        }
        Assert.False(run.IsCompleted);
        Assert.Empty(notices); // saves still go through while it waits

        rescan.Dispose();
        await run.WaitAsync(TimeSpan.FromSeconds(30));

        await using var check = factory.CreateDbContext();
        var row = await check.ScheduledTaskRuns.SingleAsync();
        Assert.True(row.Success, row.ErrorMessage);
        Assert.StartsWith("optimized statistics, vacuumed ", row.ResultSummary);
        Assert.True(gate.EnterSharedAsync().IsCompletedSuccessfully, "the vacuum must release its access");
        Assert.Equal([true, false], notices);
    }

    [Fact]
    public async Task RunAsync_WithFewFreePages_SkipsTheVacuum()
    {
        var dbPath = Path.Combine(dir.FullName, "small.db");
        var factory = new SqliteFileFactory($"Data Source={dbPath};Pooling=False", new SqlitePragmaInterceptor());
        await using (var db = factory.CreateDbContext())
        {
            await db.Database.EnsureCreatedAsync();
            db.Tags.AddRange(Enumerable.Range(0, 2000).Select(i => new Tag { Name = $"Tag {i} {new string('x', 150)}" }));
            await db.SaveChangesAsync();
            await db.Tags.Where(t => t.Id <= 100).ExecuteDeleteAsync();
        }

        var gate = new DatabaseMaintenanceGate();
        var notices = 0;
        gate.ExclusiveChanged += () => notices++;

        var summary = await new DatabaseMaintenanceTask(factory, gate).RunAsync(CancellationToken.None, new Progress<TaskProgress>());

        Assert.Equal(0, notices); // optimizing alone blocks no saves worth a notice
        Assert.StartsWith("optimized statistics, skipped vacuum (", summary);
        await using (var db = factory.CreateDbContext())
            Assert.True(await SqliteMaintenance.GetFreeBytesAsync(db.Database, CancellationToken.None) > 0, "the free pages should be left alone");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunAsync_WithoutRoomForTheVacuum_SaysWhere_InQuotes_SoTheApiShowsNoPartOfThePath(bool compact)
    {
        var factory = new SqliteFileFactory($"Data Source={Path.Combine(dir.FullName, "full.db")};Pooling=False", new SqlitePragmaInterceptor());
        await using (var db = factory.CreateDbContext())
        {
            await db.Database.EnsureCreatedAsync();
            db.Tags.AddRange(Enumerable.Range(0, 2000).Select(i => new Tag { Name = $"Tag {i} {new string('x', 150)}" }));
            await db.SaveChangesAsync();
            await db.Tags.Where(t => t.Id > 100).ExecuteDeleteAsync();
        }
        var task = new DatabaseMaintenanceTask(factory, new DatabaseMaintenanceGate()) { Compact = compact, VolumeOf = _ => ("/srv/media library/Secret Folder", 0) };

        var run = new ScheduledTaskRun { TaskName = task.Name };
        if (compact) run.ErrorMessage = (await Assert.ThrowsAsync<InvalidOperationException>(() => task.RunAsync(CancellationToken.None, new Progress<TaskProgress>()))).Message;
        else run.ResultSummary = await task.RunAsync(CancellationToken.None, new Progress<TaskProgress>());

        Assert.Contains("free on \"/srv/media library/Secret Folder\", which has ", run.ResultSummary ?? run.ErrorMessage);
        var shown = ApiMappers.ToTaskRun(run, task.Slug);
        Assert.Contains("free on \"…\", which has ", shown.Summary ?? shown.Error);
    }

    [Theory]
    // Database and temp dir on one volume: the temp copy and the log both land there, so it needs the live size twice.
    [InlineData("/data", "/data", 250, null)]
    [InlineData("/data", "/data", 150, "/data")]
    // On separate volumes, each needs it once.
    [InlineData("/data", "/tmp", 150, null)]
    [InlineData("/data", "/tmp", 50, "/data")]
    public void FindDiskSpaceShortfall_NeedsTheLiveSizeOncePerUseOfEachVolume(string dbRoot, string tempRoot, long available, string? expected)
    {
        (string, long) Space(string path) => (path.StartsWith("/data/", StringComparison.Ordinal) ? dbRoot : tempRoot, available);

        var shortfall = DatabaseMaintenanceTask.FindDiskSpaceShortfall(100, "/data/javbuddy.db", "/tmp/", Space);

        Assert.Equal(expected, shortfall?.Root);
    }

    [Javbuddy.Tests.TestSupport.PostgresFact]
    public async Task RunAsync_OnPostgres_VacuumsAndAnalyzes()
    {
        var timeouts = new VacuumTimeouts();
        using var factory = new Javbuddy.Tests.TestSupport.TestDbContextFactory(timeouts);
        await factory.AddRangeAsync(Enumerable.Range(0, 50).Select(i => new Tag { Name = $"Tag {i}" }));

        var gate = new DatabaseMaintenanceGate();
        var notices = 0;
        gate.ExclusiveChanged += () => notices++;

        var summary = await new DatabaseMaintenanceTask(factory, gate).RunAsync(CancellationToken.None, new Progress<TaskProgress>());

        Assert.Equal(0, notices);
        Assert.StartsWith("vacuumed and analyzed the database (", summary);
        // 0: no limit, since a large database takes longer than the 30-second default.
        Assert.Equal([0], timeouts.Seconds);
        await using var check = factory.CreateDbContext();
        // VACUUM (ANALYZE) records when it last ran on each table.
        var analyzed = await check.Database
            .SqlQueryRaw<DateTime?>("SELECT last_analyze AS \"Value\" FROM pg_stat_user_tables WHERE relname = 'Tags'")
            .SingleAsync();
        Assert.NotNull(analyzed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AVacuumThatFailsOrIsCancelled_EndsTheNoticeToo(bool cancelled)
    {
        using var cts = new CancellationTokenSource();
        var factory = new SqliteFileFactory($"Data Source={Path.Combine(dir.FullName, "fails.db")};Pooling=False", new VacuumFailure(cancelled ? cts : null));
        await using (var db = factory.CreateDbContext())
        {
            await db.Database.EnsureCreatedAsync();
        }
        var gate = new DatabaseMaintenanceGate();
        var notices = new List<bool>();
        gate.ExclusiveChanged += () => notices.Add(gate.IsExclusive);

        var run = new DatabaseMaintenanceTask(factory, gate) { Compact = true }.RunAsync(cts.Token, new Progress<TaskProgress>());

        if (cancelled) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        else await Assert.ThrowsAsync<InvalidOperationException>(() => run);
        Assert.Equal([true, false], notices);
    }

    /// <summary>Fails the VACUUM, or with <paramref name="cancel"/> cancels the run as it starts.</summary>
    private sealed class VacuumFailure(CancellationTokenSource? cancel) : DbCommandInterceptor
    {
        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!command.CommandText.StartsWith("VACUUM", StringComparison.Ordinal)) return result;
            if (cancel is null) throw new InvalidOperationException("disk full");
            await cancel.CancelAsync();
            cancellationToken.ThrowIfCancellationRequested();
            return result;
        }
    }

    private sealed class VacuumTimeouts : DbCommandInterceptor
    {
        public List<int> Seconds { get; } = [];

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.StartsWith("VACUUM", StringComparison.Ordinal)) Seconds.Add(command.CommandTimeout);
            return ValueTask.FromResult(result);
        }
    }

    [Fact]
    public async Task Compact_RemovesADeletedSecretFromTheFiles_ThoughFewPagesAreFree()
    {
        const string secret = "apikey-marker-5f0c1f";
        var dbPath = Path.Combine(dir.FullName, "secret.db");
        var factory = new SqliteFileFactory($"Data Source={dbPath};Pooling=False", new SqlitePragmaInterceptor());
        // Kept open, as the app's connection pool does: SQLite would empty and delete the log when the last one closes.
        await using var open = factory.CreateDbContext();
        await open.Database.EnsureCreatedAsync();
        SqlitePragmaInterceptor.EnableWal(open.Database, NullLogger.Instance);
        await open.Database.OpenConnectionAsync();
        await using (var db = factory.CreateDbContext())
        {
            db.Tags.AddRange(Enumerable.Range(0, 2000).Select(i => new Tag { Name = $"Tag {i} {new string('x', 150)}" }));
            db.Tags.Add(new Tag { Name = $"http://prowlarr/download?{secret}" });
            await db.SaveChangesAsync();
            await db.Tags.Where(t => t.Name.Contains(secret)).ExecuteDeleteAsync();
        }
        Assert.True(FilesContain(dbPath, secret), "deleting the row alone should leave its bytes in the files, or this test shows nothing");

        // The weekly run leaves it there.
        var weekly = await TestServices.DatabaseMaintenanceTask(factory).RunAsync(CancellationToken.None, new Progress<TaskProgress>());
        Assert.StartsWith("optimized statistics, skipped vacuum (", weekly);
        Assert.True(FilesContain(dbPath, secret));

        var task = TestServices.DatabaseMaintenanceTask(factory);
        task.Compact = true;
        var summary = await task.RunAsync(CancellationToken.None, new Progress<TaskProgress>());

        Assert.StartsWith("optimized statistics, vacuumed ", summary);
        Assert.DoesNotContain("compact it again", summary);
        Assert.False(FilesContain(dbPath, secret), "neither the database nor its log may still hold the deleted text");
        Assert.True(File.Exists(dbPath + "-wal"), "the log should still have been there to look in");
    }

    [Fact]
    public async Task Compact_WhileTheDatabaseIsBeingRead_SaysDeletedDataCanStillBeThere()
    {
        var dbPath = Path.Combine(dir.FullName, "read.db");
        // Without the app's pragmas, so the checkpoint doesn't wait 5 s for the reader.
        var factory = new SqliteFileFactory($"Data Source={dbPath};Pooling=False");
        await using var reader = factory.CreateDbContext();
        await reader.Database.EnsureCreatedAsync();
        SqlitePragmaInterceptor.EnableWal(reader.Database, NullLogger.Instance);
        await factory.AddRangeAsync(Enumerable.Range(0, 200).Select(i => new Tag { Name = $"Tag {i}" }));
        await reader.Database.OpenConnectionAsync();
        await using var command = reader.Database.GetDbConnection().CreateCommand();
        command.CommandText = "SELECT * FROM \"Tags\"";
        await using var rows = await command.ExecuteReaderAsync();
        await rows.ReadAsync();

        var task = TestServices.DatabaseMaintenanceTask(factory);
        task.Compact = true;
        task.LogWait = TimeSpan.Zero;
        var summary = await task.RunAsync(CancellationToken.None, new Progress<TaskProgress>());

        Assert.EndsWith("deleted data can still be in its files: compact it again to remove it", summary);

        // A reader that finishes in time doesn't matter: the log is emptied at a later try.
        task.LogWait = TimeSpan.FromSeconds(30);
        var running = task.RunAsync(CancellationToken.None, new Progress<TaskProgress>());
        await Task.Delay(300);
        await rows.DisposeAsync();

        Assert.DoesNotContain("in use", await running);
        Assert.Equal(0, new FileInfo(dbPath + "-wal").Length);
    }

    private static bool FilesContain(string dbPath, string text) =>
        new[] { dbPath, dbPath + "-wal" }.Where(File.Exists).Any(path =>
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var bytes = new MemoryStream();
            file.CopyTo(bytes);
            return bytes.ToArray().AsSpan().IndexOf(System.Text.Encoding.UTF8.GetBytes(text)) >= 0;
        });
}
