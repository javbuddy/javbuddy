using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Tests.Services.Infrastructure;

/// <summary>Real file databases with another connection holding the write lock, as the vacuum does. A command waits 1 s for it
/// here rather than 30.</summary>
public sealed class DatabaseMaintenanceInterceptorTests : IDisposable
{
    private readonly DirectoryInfo dir = Directory.CreateTempSubdirectory("maintenance-interceptor-");
    private readonly DatabaseMaintenanceGate gate = new();
    private readonly DbContextOptions<AppDbContext> options;
    private readonly string connectionString;

    public DatabaseMaintenanceInterceptorTests()
    {
        connectionString = $"Data Source={Path.Combine(dir.FullName, "test.db")};Pooling=False;Default Timeout=1";
        options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connectionString, JavbuddyDatabase.ConfigureSqlite)
            .AddInterceptors(new DatabaseMaintenanceInterceptor(gate))
            .Options;
        using var db = new AppDbContext(options);
        db.Database.EnsureCreated();
        db.Database.ExecuteSqlRaw("PRAGMA journal_mode=WAL;");
    }

    public void Dispose() => dir.Delete(recursive: true);

    private SqliteConnection HoldWriteLock()
    {
        var connection = new SqliteConnection(connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "BEGIN IMMEDIATE;";
        command.ExecuteNonQuery();
        return connection;
    }

    // Each way the app writes: one statement, several (which start a transaction), a bulk update, an explicit transaction.
    private static async Task WriteAsync(AppDbContext db, string way)
    {
        switch (way)
        {
            case "save one":
                db.Tags.Add(new Tag { Name = "One" });
                await db.SaveChangesAsync();
                break;
            case "save several":
                db.Tags.AddRange(new Tag { Name = "One" }, new Tag { Name = "Two" });
                await db.SaveChangesAsync();
                break;
            case "save synchronously":
                db.Tags.Add(new Tag { Name = "One" });
                db.SaveChanges();
                break;
            case "bulk":
                await db.Tags.ExecuteUpdateAsync(s => s.SetProperty(t => t.Name, "x"));
                break;
            case "transaction":
                await using (await db.Database.BeginTransactionAsync())
                {
                }
                break;
        }
    }

    [Theory]
    [InlineData("save one")]
    [InlineData("save several")]
    [InlineData("save synchronously")]
    [InlineData("bulk")]
    [InlineData("transaction")]
    public async Task AWriteTheVacuumKeepsWaiting_SaysMaintenanceIsRunning_AndGoesThroughAfterIt(string way)
    {
        await using var db = new AppDbContext(options);
        using (await gate.EnterExclusiveAsync())
        await using (HoldWriteLock())
        {
            var refused = await Assert.ThrowsAsync<DatabaseMaintenanceException>(() => WriteAsync(db, way));

            Assert.Equal(DatabaseMaintenanceException.UserMessage, refused.Message);
            Assert.IsType<SqliteException>(refused.InnerException);
        }

        // Neither a pending change nor the connection is lost: the same context can save now.
        if (way.StartsWith("save", StringComparison.Ordinal)) await db.SaveChangesAsync();
        else await WriteAsync(db, way);
        await using var check = new AppDbContext(options);
        Assert.Equal(way switch { "save several" => 2, "save one" or "save synchronously" => 1, _ => 0 }, await check.Tags.CountAsync());
    }

    [Theory]
    [InlineData("save one")]
    [InlineData("save several")]
    [InlineData("bulk")]
    [InlineData("transaction")]
    public async Task AnyOtherLock_StaysALockError(string way)
    {
        // A vacuum that ended before the write began isn't why it had to wait, and neither is one still waiting its turn.
        (await gate.EnterExclusiveAsync()).Dispose();
        using var otherWork = await gate.EnterSharedAsync();
        using var cts = new CancellationTokenSource();
        var waiting = gate.EnterExclusiveAsync(cts.Token);
        await Task.Delay(50);
        await using var db = new AppDbContext(options);
        await using (HoldWriteLock())
        {
            var failure = await Record.ExceptionAsync(() => WriteAsync(db, way));

            Assert.NotNull(failure);
            Assert.IsNotType<DatabaseMaintenanceException>(failure);
            var locked = Assert.IsType<SqliteException>(failure as SqliteException ?? failure.InnerException);
            Assert.Contains("locked", locked.Message);
        }
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
    }

    [Fact]
    public async Task AVacuumThatEndsDuringTheWait_StillCounts()
    {
        var vacuum = await gate.EnterExclusiveAsync();
        await using var held = HoldWriteLock();
        await using var db = new AppDbContext(options);
        var write = Task.Run(() => WriteAsync(db, "save one"));
        await Task.Delay(300);
        vacuum.Dispose();

        await Assert.ThrowsAsync<DatabaseMaintenanceException>(() => write);
    }

    [Fact]
    public async Task TheVacuumsOwnLockError_StaysOne()
    {
        using var vacuum = await gate.EnterExclusiveAsync();
        await using var held = HoldWriteLock();
        await using var db = new AppDbContext(options);

        await Assert.ThrowsAsync<SqliteException>(() => SqliteMaintenance.VacuumAsync(db.Database, TimeSpan.Zero, CancellationToken.None));
    }

    [Fact]
    public async Task OtherErrors_DuringMaintenance_StayWhatTheyAre()
    {
        using var vacuum = await gate.EnterExclusiveAsync();
        await using var db = new AppDbContext(options);
        db.Tags.AddRange(new Tag { Name = "Same" }, new Tag { Name = "Same" });

        var failure = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());

        Assert.True(DbConstraintErrors.IsDuplicateKey(failure));
    }

    [Fact]
    public async Task ReadsKeepWorking()
    {
        using var vacuum = await gate.EnterExclusiveAsync();
        await using var held = HoldWriteLock();
        await using var db = new AppDbContext(options);

        Assert.Equal(0, await db.Tags.CountAsync());
        Assert.True(await db.Database.CanConnectAsync());
    }
}
