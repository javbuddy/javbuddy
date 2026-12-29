using Javbuddy.Models;
using Javbuddy.Services.Backups;
using Javbuddy.Services.Common;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Javbuddy.Tests.Services.Backups;

[Collection(Javbuddy.Tests.TestSupport.SqlitePoolCollection.Name)]
[Trait(SerialTests.Trait, SerialTests.Value)]
public sealed class BackupServiceTests : IDisposable
{
    private readonly BackupTestEnvironment env = new();

    public void Dispose() => env.Dispose();

    [Fact]
    public async Task CreateAsync_WritesAnArchiveWhoseManifestCountsTheData()
    {
        await env.AddTagsAsync(3);

        var entry = await env.Service.CreateAsync(BackupKind.Manual);

        Assert.Equal(BackupKind.Manual, entry.Kind);
        Assert.Equal(3, entry.Manifest.Tags);
        Assert.False(string.IsNullOrEmpty(entry.Manifest.MigrationId));
        Assert.Equal(env.Time.GetUtcNow().UtcDateTime, entry.Manifest.CreatedUtc);
        Assert.Equal(entry.FileName, Assert.Single(await env.Service.ListAsync()).FileName);
        // No scratch folder is left behind to be listed or to grow.
        Assert.Empty(Directory.GetDirectories(env.Location.Folder));
    }

    [Fact]
    public async Task CreateAsync_SnapshotsTheDataAsOfTheBackup()
    {
        await env.AddTagsAsync(2);
        var entry = await env.Service.CreateAsync(BackupKind.Manual);
        await env.AddTagsAsync(5);

        var extracted = Path.Combine(env.Location.Folder, "check.db");
        await BackupArchive.ExtractDatabaseAsync(Path.Combine(env.Location.Folder, entry.FileName), extracted, long.MaxValue, CancellationToken.None);

        Assert.Null(await BackupDatabase.ValidateAsync(extracted, CancellationToken.None));
        Assert.Equal(2, await env.TagCountAsync(extracted));
    }

    [Fact]
    public async Task CreateAsync_TwoBackupsInTheSameSecondGetDistinctFiles()
    {
        var first = await env.Service.CreateAsync(BackupKind.Manual);
        var second = await env.Service.CreateAsync(BackupKind.Manual);

        Assert.NotEqual(first.FileName, second.FileName);
        Assert.Equal(2, (await env.Service.ListAsync()).Count);
    }

    [Fact]
    public async Task ListAsync_SkipsFilesThatAreNotBackupsAndSortsNewestFirst()
    {
        await env.Service.CreateAsync(BackupKind.Manual);
        env.Time.Advance(TimeSpan.FromHours(1));
        var newest = await env.Service.CreateAsync(BackupKind.Auto);
        await File.WriteAllTextAsync(Path.Combine(env.Location.Folder, "javbuddy-manual-20200101-000000.zip"), "garbage");
        await File.WriteAllTextAsync(Path.Combine(env.Location.Folder, "notes.zip"), "garbage");

        var list = await env.Service.ListAsync();

        Assert.Equal(2, list.Count);
        Assert.Equal(newest.FileName, list[0].FileName);
    }

    [Fact]
    public async Task TryList_ListsLikeListAsync_ButGivesUpAtOnceWhileABackupOperationRuns()
    {
        var entry = await env.Service.CreateAsync(BackupKind.Manual);
        Assert.Equal(entry.FileName, Assert.Single(env.Service.TryList()!).FileName);

        // A prune holds the lock while it reads the settings, which here waits.
        var settings = Substitute.For<IBackupSettingsService>();
        var reading = new TaskCompletionSource<BackupSettings>();
        settings.GetEffectiveAsync(Arg.Any<CancellationToken>()).Returns(reading.Task);
        var service = TestServices.BackupService(env.Location, settings, env.Time, NullLogger<BackupService>.Instance);
        var prune = service.PruneAsync();
        Assert.Null(service.TryList());

        reading.SetResult(new BackupSettings());
        await prune;
        Assert.NotNull(service.TryList());
    }

    [Fact]
    public async Task PruneAsync_RemovesOnlyAutomaticBackupsPastRetention_AndKeepsTheNewestAutomatic()
    {
        await env.Settings.SaveAsync(new Javbuddy.Models.BackupSettings { RetentionDays = 5, FrequencyDays = 1 });
        var manual = await env.Service.CreateAsync(BackupKind.Manual);
        var preRestore = await env.Service.CreateAsync(BackupKind.PreRestore);
        var preUpgrade = await env.Service.CreateAsync(BackupKind.PreUpgrade);
        var old = await env.Service.CreateAsync(BackupKind.Auto);
        env.Time.Advance(TimeSpan.FromDays(3));
        var recent = await env.Service.CreateAsync(BackupKind.Auto);
        env.Time.Advance(TimeSpan.FromDays(4)); // old is now 7 days old, recent 4

        var removed = await env.Service.PruneAsync();

        Assert.Equal(1, removed);
        var names = (await env.Service.ListAsync()).Select(e => e.FileName).ToHashSet();
        Assert.DoesNotContain(old.FileName, names);
        Assert.Contains(recent.FileName, names);
        Assert.Contains(manual.FileName, names);
        Assert.Contains(preRestore.FileName, names);
        Assert.Contains(preUpgrade.FileName, names);
    }

    [Theory]
    [InlineData("99999")]
    [InlineData("99999999999")]
    public async Task PruneAsync_KeepsEveryBackup_WhenTheEnvironmentAsksForMoreDaysThanTheMaximum(string retentionDays)
    {
        // "Forever" must not fall back to the saved number of days, which would delete the old backups (#685).
        using var forever = new BackupTestEnvironment(new() { ["Backup:RetentionDays"] = retentionDays });
        await forever.Settings.SaveAsync(new Javbuddy.Models.BackupSettings { RetentionDays = 5, FrequencyDays = 1 });
        await forever.Service.CreateAsync(BackupKind.Auto);
        forever.Time.Advance(TimeSpan.FromDays(400));
        await forever.Service.CreateAsync(BackupKind.Auto);

        Assert.Equal(0, await forever.Service.PruneAsync());
        Assert.Equal(2, (await forever.Service.ListAsync()).Count);
    }

    [Fact]
    public async Task PruneAsync_KeepsTheNewestAutomaticBackupEvenWhenItIsPastRetention()
    {
        await env.Settings.SaveAsync(new Javbuddy.Models.BackupSettings { RetentionDays = 1, FrequencyDays = 1 });
        var only = await env.Service.CreateAsync(BackupKind.Auto);
        env.Time.Advance(TimeSpan.FromDays(30));

        Assert.Equal(0, await env.Service.PruneAsync());
        Assert.Equal(only.FileName, Assert.Single(await env.Service.ListAsync()).FileName);
    }

    [Fact]
    public async Task DeleteAsync_RemovesTheFile_AndRefusesAnUnknownOrTraversingName()
    {
        var entry = await env.Service.CreateAsync(BackupKind.Manual);
        var outside = Path.Combine(Path.GetDirectoryName(env.Location.Folder)!, "javbuddy-manual-20200101-000000.zip");
        await File.WriteAllTextAsync(outside, "keep me");

        Assert.False((await env.Service.DeleteAsync("../javbuddy-manual-20200101-000000.zip")).Success);
        Assert.False((await env.Service.DeleteAsync("javbuddy-manual-19990101-000000.zip")).Success);
        Assert.True(File.Exists(outside));

        Assert.True((await env.Service.DeleteAsync(entry.FileName)).Success);
        Assert.Empty(await env.Service.ListAsync());
    }

    [Fact]
    public async Task FindPath_ReturnsNullForTraversalAndUnknownNames()
    {
        var entry = await env.Service.CreateAsync(BackupKind.Manual);

        Assert.NotNull(env.Service.FindPath(entry.FileName));
        Assert.Null(env.Service.FindPath("../" + entry.FileName));
        Assert.Null(env.Service.FindPath(Path.Combine(env.Location.Folder, entry.FileName)));
        Assert.Null(env.Service.FindPath("javbuddy-manual-19990101-000000.zip"));
    }

    [Fact]
    public async Task ImportAsync_AddsAnExportedBackupAsAManualOne()
    {
        await env.AddTagsAsync(4);
        var exported = await env.Service.CreateAsync(BackupKind.Auto);
        using var other = new BackupTestEnvironment();

        await using var stream = File.OpenRead(Path.Combine(env.Location.Folder, exported.FileName));
        var result = await other.Service.ImportAsync(stream);

        Assert.True(result.Success, result.ErrorMessage);
        var imported = Assert.Single(await other.Service.ListAsync());
        Assert.Equal(BackupKind.Manual, imported.Kind);
        Assert.Equal(4, imported.Manifest.Tags);
        Assert.Equal(exported.Manifest.CreatedUtc, imported.Manifest.CreatedUtc);
    }

    [Fact]
    public async Task ImportAsync_RejectsAFileThatIsNotABackup_AndLeavesNothingBehind()
    {
        await using var stream = new MemoryStream("definitely not a zip"u8.ToArray());

        var result = await env.Service.ImportAsync(stream);

        Assert.False(result.Success);
        Assert.Empty(await env.Service.ListAsync());
        Assert.Empty(Directory.GetDirectories(env.Location.Folder));
    }

    [Fact]
    public async Task ImportAsync_RejectsADatabaseMigratedByANewerBuild()
    {
        var entry = await env.Service.CreateAsync(BackupKind.Manual);
        var zip = Path.Combine(env.Location.Folder, entry.FileName);
        var tampered = await WithNewerMigrationAsync(zip);

        await using var stream = File.OpenRead(tampered);
        var result = await env.Service.ImportAsync(stream);

        Assert.False(result.Success);
        Assert.Contains("newer version", result.ErrorMessage);
    }

    public enum BadDatabase { Garbage, Empty, OfAnotherApp, Damaged }

    /// <summary>The archive itself is fine and has a real manifest. Neither an import nor a restore of one copied into the
    /// backup folder may get past the check, since the next start would replace the library with it.</summary>
    [Theory]
    [InlineData(BadDatabase.Garbage, "readable SQLite database")]
    [InlineData(BadDatabase.Empty, "doesn't contain a Javbuddy database")] // SQLite opens it as a database without tables
    [InlineData(BadDatabase.OfAnotherApp, "doesn't contain a Javbuddy database")]
    [InlineData(BadDatabase.Damaged, "integrity check")]
    public async Task ABackupWithABadDatabase_IsNeitherImportedNorStaged(BadDatabase kind, string error)
    {
        await env.AddTagsAsync(3);
        var good = await env.Service.CreateAsync(BackupKind.Manual);
        var goodZip = Path.Combine(env.Location.Folder, good.FileName);
        using var elsewhere = new TempDirectory();
        var database = Path.Combine(elsewhere.Path, "bad.db");
        await WriteBadDatabaseAsync(kind, goodZip, database);
        var zip = Path.Combine(elsewhere.Path, "bad.zip");
        await BackupArchive.CreateAsync(zip, database, good.Manifest, CancellationToken.None);

        await using (var stream = File.OpenRead(zip))
        {
            var imported = await env.Service.ImportAsync(stream);
            Assert.False(imported.Success);
            Assert.Contains(error, imported.ErrorMessage);
        }
        Assert.Equal([goodZip], Directory.GetFileSystemEntries(env.Location.Folder));

        const string copied = "javbuddy-manual-20260101-000000.zip";
        File.Copy(zip, Path.Combine(env.Location.Folder, copied));
        var staged = await env.Service.StageRestoreAsync(copied);

        Assert.False(staged.Success);
        Assert.Contains(error, staged.ErrorMessage);
        Assert.False(env.Service.RestorePending);
        Assert.False(File.Exists(env.Location.PendingDatabasePath));
        Assert.False(await BackupRestoreApplier.ApplyPendingAsync(env.Location, env.Time, NullLogger.Instance));
        Assert.Equal(3, await env.TagCountAsync());
    }

    private static async Task WriteBadDatabaseAsync(BadDatabase kind, string goodZip, string path)
    {
        switch (kind)
        {
            case BadDatabase.Garbage:
                await File.WriteAllTextAsync(path, string.Concat(Enumerable.Repeat("not a database ", 1000)));
                break;
            case BadDatabase.Empty:
                await File.WriteAllBytesAsync(path, []);
                break;
            case BadDatabase.OfAnotherApp:
                await using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path};Pooling=False"))
                {
                    await connection.OpenAsync();
                    await using var command = connection.CreateCommand();
                    command.CommandText = "CREATE TABLE Movies (Id INTEGER PRIMARY KEY, Title TEXT); INSERT INTO Movies (Title) VALUES ('Something')";
                    await command.ExecuteNonQueryAsync();
                }
                break;
            case BadDatabase.Damaged:
                await BackupArchive.ExtractDatabaseAsync(goodZip, path, long.MaxValue, CancellationToken.None);
                // The start of the file, with the header and the list of tables, stays as it was, so it opens like a good one.
                await using (var file = new FileStream(path, FileMode.Open))
                {
                    file.Position = file.Length / 2;
                    await file.WriteAsync(Enumerable.Repeat((byte)0xA5, 8192).ToArray());
                }
                break;
        }
    }

    [Fact]
    public async Task ImportAsync_RejectsABackupInANewerFormat()
    {
        var entry = await env.Service.CreateAsync(BackupKind.Manual);
        var zip = Path.Combine(env.Location.Folder, entry.FileName);
        var database = Path.Combine(env.Location.Folder, "newer-format.db");
        await BackupArchive.ExtractDatabaseAsync(zip, database, long.MaxValue, CancellationToken.None);
        var newer = Path.Combine(env.Location.Folder, "newer-format.zip");
        await BackupArchive.CreateAsync(newer, database, entry.Manifest with { FormatVersion = BackupManifest.CurrentFormatVersion + 1 }, CancellationToken.None);

        await using var stream = File.OpenRead(newer);
        var result = await env.Service.ImportAsync(stream);

        Assert.False(result.Success);
        Assert.Contains("newer backup format", result.ErrorMessage);
        Assert.Single(await env.Service.ListAsync());
    }

    [Fact]
    public async Task StageRestoreAsync_ThenApply_ReplacesTheDatabaseAndKeepsAPreRestoreBackup()
    {
        await env.AddTagsAsync(2);
        var backup = await env.Service.CreateAsync(BackupKind.Manual);
        await env.AddTagsAsync(6); // changes made after the backup, lost by the restore

        var staged = await env.Service.StageRestoreAsync(backup.FileName);
        Assert.True(staged.Success, staged.ErrorMessage);
        Assert.True(env.Service.RestorePending);
        Assert.Equal(8, await env.TagCountAsync()); // nothing changes until the restart

        var applied = await BackupRestoreApplier.ApplyPendingAsync(env.Location, env.Time, NullLogger.Instance);

        Assert.True(applied);
        Assert.False(env.Service.RestorePending);
        Assert.Equal(2, await env.TagCountAsync());
        var preRestore = Assert.Single(await env.Service.ListAsync(), e => e.Kind == BackupKind.PreRestore);
        Assert.Equal(8, preRestore.Manifest.Tags);
        Assert.False(File.Exists(env.Location.DatabasePath + ".restoring"));
    }

    [Fact]
    public async Task ARestoredBackup_NeverGivesOutADeletedRowsKeyAgain()
    {
        await env.AddTagsAsync(4);
        await using (var db = env.Factory.CreateDbContext())
        {
            await db.Tags.Where(t => t.Id > 2).ExecuteDeleteAsync();
        }
        var backup = await env.Service.CreateAsync(BackupKind.Manual);

        Assert.True((await env.Service.StageRestoreAsync(backup.FileName)).Success);
        Assert.True(await BackupRestoreApplier.ApplyPendingAsync(env.Location, env.Time, NullLogger.Instance));

        await using var restored = env.Factory.CreateDbContext();
        var tag = new Tag { Name = "New" };
        restored.Tags.Add(tag);
        await restored.SaveChangesAsync();
        Assert.Equal(5, tag.Id);
    }

    [Fact]
    public async Task StageRestoreAsync_RefusesAnUnknownBackup_AndStagesNothing()
    {
        var result = await env.Service.StageRestoreAsync("javbuddy-manual-19990101-000000.zip");

        Assert.False(result.Success);
        Assert.False(env.Service.RestorePending);
    }

    [Fact]
    public async Task StageRestoreAsync_RefusesABackupInANewerFormat_AndStagesNothing()
    {
        var entry = await env.Service.CreateAsync(BackupKind.Manual);
        var zip = Path.Combine(env.Location.Folder, entry.FileName);
        var database = Path.Combine(env.Location.Folder, "newer-format.db");
        await BackupArchive.ExtractDatabaseAsync(zip, database, long.MaxValue, CancellationToken.None);
        // Written over the listed backup, as a newer build's backup copied into the folder would be.
        File.Delete(zip);
        await BackupArchive.CreateAsync(zip, database, entry.Manifest with { FormatVersion = BackupManifest.CurrentFormatVersion + 1 }, CancellationToken.None);

        var result = await env.Service.StageRestoreAsync(entry.FileName);

        Assert.False(result.Success);
        Assert.Contains("newer backup format", result.ErrorMessage);
        Assert.False(env.Service.RestorePending);
    }

    private BackupService ServiceWith(long? maxImportBytes = null, Func<string, (string Root, long Available)>? volumeOf = null) =>
        TestServices.BackupService(env.Location, env.Settings, env.Time, NullLogger<BackupService>.Instance,
            maxImportBytes: maxImportBytes, volumeOf: volumeOf);

    private long DatabaseSizeOf(BackupEntry entry) => BackupArchive.ReadDatabaseSize(Path.Combine(env.Location.Folder, entry.FileName));

    [Fact]
    public async Task ABackupOverTheImportLimit_IsStillCreatedListedAndRestored()
    {
        await env.AddTagsAsync(2);
        var service = ServiceWith(maxImportBytes: 1000);

        var backup = await service.CreateAsync(BackupKind.Manual);
        await env.AddTagsAsync(3);
        Assert.True(DatabaseSizeOf(backup) > 1000);
        Assert.Single(await service.ListAsync());

        var staged = await service.StageRestoreAsync(backup.FileName);

        Assert.True(staged.Success, staged.ErrorMessage);
        Assert.True(await BackupRestoreApplier.ApplyPendingAsync(env.Location, env.Time, NullLogger.Instance));
        Assert.Equal(2, await env.TagCountAsync());
    }

    [Theory]
    [InlineData(false)] // the zip fits, the database in it doesn't
    [InlineData(true)] // the zip itself doesn't fit
    public async Task ImportAsync_OverTheLimit_IsRefused_AndSaysToCopyTheFile_WhichThenRestores(bool zipTooLarge)
    {
        await env.AddTagsAsync(4);
        var exported = await env.Service.CreateAsync(BackupKind.Manual);
        var exportedPath = Path.Combine(env.Location.Folder, exported.FileName);
        using var other = new BackupTestEnvironment();
        var service = TestServices.BackupService(other.Location, other.Settings, other.Time, NullLogger<BackupService>.Instance,
            maxImportBytes: zipTooLarge ? exported.SizeBytes - 1 : DatabaseSizeOf(exported) - 1);

        OperationResult result;
        await using (var stream = File.OpenRead(exportedPath))
        {
            result = await service.ImportAsync(stream);
        }

        Assert.False(result.Success);
        Assert.Contains("Imports are limited to", result.ErrorMessage);
        Assert.Contains(other.Location.Folder, result.ErrorMessage);
        Assert.Empty(await service.ListAsync());
        Assert.Empty(Directory.GetDirectories(other.Location.Folder));

        // The route the message names, under the name it gives.
        var name = System.Text.RegularExpressions.Regex.Match(result.ErrorMessage!, @"javbuddy-\S+\.zip").Value;
        File.Copy(exportedPath, Path.Combine(other.Location.Folder, name));
        Assert.Equal(BackupKind.Manual, Assert.Single(await service.ListAsync()).Kind);
        var staged = await service.StageRestoreAsync(name);
        Assert.True(staged.Success, staged.ErrorMessage);
        Assert.True(await BackupRestoreApplier.ApplyPendingAsync(other.Location, other.Time, NullLogger.Instance));
        Assert.Equal(4, await other.TagCountAsync());
    }

    [Fact]
    public async Task ImportAsync_AtTheLimit_IsAccepted()
    {
        var exported = await env.Service.CreateAsync(BackupKind.Manual);
        var service = ServiceWith(maxImportBytes: DatabaseSizeOf(exported));

        await using var stream = File.OpenRead(Path.Combine(env.Location.Folder, exported.FileName));
        var result = await service.ImportAsync(stream);

        Assert.True(result.Success, result.ErrorMessage);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnArchiveThatUnpacksToMoreThanItDeclares_IsRefused(bool import)
    {
        var backup = await env.Service.CreateAsync(BackupKind.Manual);
        var path = Path.Combine(env.Location.Folder, backup.FileName);
        DeclareDatabaseSize(path, 1000);
        Assert.Equal(1000, DatabaseSizeOf(backup));

        OperationResult result;
        if (import)
        {
            await using var stream = File.OpenRead(path);
            result = await ServiceWith(maxImportBytes: 500_000).ImportAsync(stream);
        }
        else
        {
            result = await env.Service.StageRestoreAsync(backup.FileName);
        }

        Assert.False(result.Success);
        Assert.False(env.Service.RestorePending);
        Assert.Single(await env.Service.ListAsync());
        Assert.Empty(Directory.GetDirectories(env.Location.Folder, ".tmp-*"));
    }

    /// <summary>Overwrites the uncompressed size in the zip's central directory entry of the database.</summary>
    private static void DeclareDatabaseSize(string zipPath, uint size)
    {
        var bytes = File.ReadAllBytes(zipPath);
        var entry = bytes.AsSpan().IndexOf("PK\u0001\u0002"u8);
        Assert.Equal(BackupArchive.DatabaseEntryName, System.Text.Encoding.ASCII.GetString(bytes, entry + 46, BackupArchive.DatabaseEntryName.Length));
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(entry + 24), size);
        File.WriteAllBytes(zipPath, bytes);
    }

    [Fact]
    public async Task StageRestoreAsync_WithoutRoomForTheWholeRestore_IsRefusedBeforeWritingAnything()
    {
        var backup = await env.Service.CreateAsync(BackupKind.Manual);
        var size = DatabaseSizeOf(backup);
        var current = new[] { "", "-wal" }.Select(suffix => new FileInfo(env.Location.DatabasePath + suffix))
            .Where(file => file.Exists).Sum(file => file.Length);

        // One volume: the staged database, then the larger of the pre-restore snapshot and the copy next to the database.
        var needed = size + Math.Max(size, current);
        var refused = await ServiceWith(volumeOf: _ => ("/data", needed - 1)).StageRestoreAsync(backup.FileName);
        Assert.False(refused.Success);
        Assert.Contains("Not enough free disk space", refused.ErrorMessage);
        Assert.False(env.Service.RestorePending);
        Assert.Empty(Directory.GetDirectories(env.Location.Folder));

        // Two volumes: each is checked for its own part.
        Func<string, (string, long)> Volumes(long backups, long database) =>
            path => path == env.Location.Folder ? ("/backups", backups) : ("/data", database);
        Assert.Contains("/backups", (await ServiceWith(volumeOf: Volumes(size + current - 1, size)).StageRestoreAsync(backup.FileName)).ErrorMessage);
        Assert.Contains("/data", (await ServiceWith(volumeOf: Volumes(size + current, size - 1)).StageRestoreAsync(backup.FileName)).ErrorMessage);
        Assert.True((await ServiceWith(volumeOf: Volumes(size + current, size)).StageRestoreAsync(backup.FileName)).Success);

        Assert.True((await ServiceWith(volumeOf: _ => ("/data", needed)).StageRestoreAsync(backup.FileName)).Success);
    }

    [Fact]
    public async Task StageRestoreAsync_OverAnEarlierStagedRestore_CountsTheSpaceThatFrees()
    {
        var backup = await env.Service.CreateAsync(BackupKind.Manual);
        var size = DatabaseSizeOf(backup);
        Assert.True((await env.Service.StageRestoreAsync(backup.FileName)).Success);
        var current = new[] { "", "-wal" }.Select(suffix => new FileInfo(env.Location.DatabasePath + suffix))
            .Where(file => file.Exists).Sum(file => file.Length);

        // The new one is unpacked before it replaces the staged one, whose space the start can then use.
        var needed = size + Math.Max(size, current) - size;
        Assert.False((await ServiceWith(volumeOf: _ => ("/data", needed - 1)).StageRestoreAsync(backup.FileName)).Success);
        var staged = await ServiceWith(volumeOf: _ => ("/data", needed)).StageRestoreAsync(backup.FileName);
        Assert.True(staged.Success, staged.ErrorMessage);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // the first backup makes the folder
    public void TheSpaceCheck_MeasuresTheDiskAFolderAboveIsLinkedTo(bool exists)
    {
        if (OperatingSystem.IsWindows()) return; // Making a link takes a privilege there.

        var root = Directory.CreateTempSubdirectory("javbuddy-links-");
        try
        {
            var disk = root.CreateSubdirectory("disk");
            if (exists) disk.CreateSubdirectory("backups");
            var link = Path.Combine(root.FullName, "data");
            Directory.CreateSymbolicLink(link, disk.FullName);

            var measured = "";
            BackupRestoreApplier.ThrowIfNoRoomForSqliteBackup(
                env.Location with { Folder = Path.Combine(link, "backups") }, path => (measured = path, long.MaxValue));

            // EndsWith: the temp folder itself is behind a link on macOS.
            Assert.EndsWith(Path.Combine(root.Name, "disk", "backups"), measured);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ImportAsync_WithoutRoomToUnpackTheDatabase_IsRefused()
    {
        var exported = await env.Service.CreateAsync(BackupKind.Manual);
        var size = DatabaseSizeOf(exported);

        await using var stream = File.OpenRead(Path.Combine(env.Location.Folder, exported.FileName));
        var result = await ServiceWith(volumeOf: _ => ("/data", size - 1)).ImportAsync(stream);

        Assert.False(result.Success);
        Assert.Contains("Not enough free disk space", result.ErrorMessage);
        Assert.Single(await env.Service.ListAsync());
    }

    [Fact]
    public async Task ApplyPendingAsync_WithoutRoom_KeepsTheDatabaseAndTheStagedRestore_WithoutAnotherBackup()
    {
        await env.AddTagsAsync(2);
        var backup = await env.Service.CreateAsync(BackupKind.Manual);
        await env.AddTagsAsync(3);
        Assert.True((await env.Service.StageRestoreAsync(backup.FileName)).Success);
        // What a start killed partway left behind mustn't use up the room for good.
        var leftover = Directory.CreateDirectory(Path.Combine(env.Location.Folder, ".tmp-killed"));
        await File.WriteAllTextAsync(env.Location.DatabasePath + ".restoring", "half a copy");

        Assert.False(await BackupRestoreApplier.ApplyPendingAsync(env.Location, env.Time, NullLogger.Instance, _ => ("/data", 1000)));

        Assert.True(env.Service.RestorePending);
        Assert.Equal(5, await env.TagCountAsync());
        Assert.Single(await env.Service.ListAsync());
        Assert.False(leftover.Exists && Directory.Exists(leftover.FullName));
        Assert.False(File.Exists(env.Location.DatabasePath + ".restoring"));

        Assert.True(await BackupRestoreApplier.ApplyPendingAsync(env.Location, env.Time, NullLogger.Instance));
        Assert.Equal(2, await env.TagCountAsync());
    }

    [Fact]
    public async Task ApplyPendingAsync_DoesNothingWithoutAStagedRestore()
    {
        await env.AddTagsAsync(1);

        Assert.False(await BackupRestoreApplier.ApplyPendingAsync(env.Location, env.Time, NullLogger.Instance));
        Assert.Equal(1, await env.TagCountAsync());
        Assert.Empty(await env.Service.ListAsync());
    }

    [Theory]
    [InlineData("garbage")]
    [InlineData("")] // SQLite opens an empty file as a database without tables
    public async Task ApplyPendingAsync_WithAnUnreadableStagedFile_KeepsTheCurrentDatabase(string content)
    {
        await env.AddTagsAsync(3);
        Directory.CreateDirectory(env.Location.PendingFolder);
        await File.WriteAllTextAsync(env.Location.PendingDatabasePath, content);

        Assert.False(await BackupRestoreApplier.ApplyPendingAsync(env.Location, env.Time, NullLogger.Instance));

        Assert.Equal(3, await env.TagCountAsync());
        Assert.False(File.Exists(env.Location.SwapDatabasePath));
        // Tried again at every start until it is cancelled, so it mustn't leave a backup each time.
        Assert.Empty(await env.Service.ListAsync());
        Assert.True(env.Service.RestorePending);
        Assert.True((await env.Service.CancelRestoreAsync()).Success);
        Assert.False(env.Service.RestorePending);
    }

    private async Task<BackupEntry> StageAsync(int tagsInBackup, int tagsNow)
    {
        await env.AddTagsAsync(tagsInBackup);
        var backup = await env.Service.CreateAsync(BackupKind.Manual);
        await env.AddTagsAsync(tagsNow - tagsInBackup);
        Assert.True((await env.Service.StageRestoreAsync(backup.FileName)).Success);
        return backup;
    }

    [Fact]
    public async Task CancelRestoreAsync_DropsTheStagedRestore_AndTheNextStartKeepsTheDatabase()
    {
        await StageAsync(tagsInBackup: 2, tagsNow: 5);

        Assert.True((await env.Service.CancelRestoreAsync()).Success);

        Assert.False(env.Service.RestorePending);
        Assert.False(Directory.Exists(env.Location.PendingFolder));
        Assert.False(await BackupRestoreApplier.ApplyPendingAsync(env.Location, env.Time, NullLogger.Instance));
        Assert.Equal(5, await env.TagCountAsync());
        Assert.Single(await env.Service.ListAsync());
        Assert.True((await env.Service.CancelRestoreAsync()).Success); // twice, as from a second tab
    }

    /// <summary>A start stopped between its claim and the swap left a copy as large as the database next to it.</summary>
    [Fact]
    public async Task CancelRestoreAsync_OfAnUnfinishedRestore_AlsoDeletesItsCopy()
    {
        await StageAsync(tagsInBackup: 2, tagsNow: 5);
        File.Copy(env.Location.PendingDatabasePath, env.Location.SwapDatabasePath);
        File.Move(env.Location.PendingDatabasePath, env.Location.ClaimedDatabasePath);
        Assert.True(env.Service.RestorePending);

        Assert.True((await env.Service.CancelRestoreAsync()).Success);

        Assert.False(env.Service.RestorePending);
        Assert.False(File.Exists(env.Location.SwapDatabasePath));
        Assert.Equal(5, await env.TagCountAsync());
    }

    /// <summary>A stop halfway through staging another backup mustn't leave the first one under the other's name.</summary>
    [Fact]
    public async Task StageRestoreAsync_ThatStopsBeforeTheDatabaseIsMoved_LeavesNoName()
    {
        var backup = await StageAsync(tagsInBackup: 2, tagsNow: 5);
        var name = Path.Combine(env.Location.PendingFolder, "backup-name.txt");
        Assert.Equal(backup.FileName, await File.ReadAllTextAsync(name));
        // A folder in its place: the database can't be moved there.
        File.Delete(env.Location.PendingDatabasePath);
        Directory.CreateDirectory(env.Location.PendingDatabasePath);

        var error = await Record.ExceptionAsync(() => env.Service.StageRestoreAsync(backup.FileName));

        Assert.True(error is IOException or UnauthorizedAccessException, error?.ToString());
        Assert.False(File.Exists(name));
    }

    /// <summary>A folder Javbuddy may read but not change.</summary>
    private sealed class ReadOnlyFolder : IDisposable
    {
        private const UnixFileMode ReadOnly = UnixFileMode.UserRead | UnixFileMode.UserExecute;
        private readonly string path;

        public ReadOnlyFolder(string path)
        {
            this.path = path;
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, ReadOnly);
        }

        /// <summary>Not on Windows, nor as root, who may change it anyway.</summary>
        public static bool Supported => !OperatingSystem.IsWindows() && !Environment.IsPrivilegedProcess;

        public void Dispose()
        {
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, ReadOnly | UnixFileMode.UserWrite);
        }
    }

    [Fact]
    public async Task AStagedRestoreThatCannotBeCleared_IsNotApplied_AndCancellingSaysSo()
    {
        if (!ReadOnlyFolder.Supported) return;

        await StageAsync(tagsInBackup: 2, tagsNow: 5);
        using (new ReadOnlyFolder(env.Location.PendingFolder))
        {
            for (var start = 0; start < 2; start++)
            {
                Assert.False(await BackupRestoreApplier.ApplyPendingAsync(env.Location, env.Time, NullLogger.Instance));
                Assert.Equal(5 + start, await env.TagCountAsync());
                await env.AddTagsAsync(1);
            }
            Assert.Single(await env.Service.ListAsync());

            var cancelled = await env.Service.CancelRestoreAsync();
            Assert.False(cancelled.Success);
            Assert.Contains(env.Location.PendingFolder, cancelled.ErrorMessage);
            Assert.True(env.Service.RestorePending);
        }

        Assert.True(await BackupRestoreApplier.ApplyPendingAsync(env.Location, env.Time, NullLogger.Instance));
        Assert.Equal(2, await env.TagCountAsync());
    }

    /// <summary>The staged file is renamed before the swap and the rest of the folder can't be deleted after it.</summary>
    [Fact]
    public async Task AnAppliedRestoreWhoseFilesStay_IsNotAppliedAgain()
    {
        await StageAsync(tagsInBackup: 2, tagsNow: 5);
        var staged = await File.ReadAllBytesAsync(env.Location.PendingDatabasePath);
        Assert.True(await BackupRestoreApplier.ApplyPendingAsync(env.Location, env.Time, NullLogger.Instance));
        Directory.CreateDirectory(env.Location.PendingFolder);
        await File.WriteAllBytesAsync(env.Location.ClaimedDatabasePath, staged);
        await env.AddTagsAsync(4);

        Assert.False(env.Service.RestorePending);
        Assert.False(await BackupRestoreApplier.ApplyPendingAsync(env.Location, env.Time, NullLogger.Instance));

        Assert.Equal(6, await env.TagCountAsync());
        Assert.False(Directory.Exists(env.Location.PendingFolder));
    }

    [Theory]
    [InlineData(false)] // stopped before the database moved aside
    [InlineData(true)] // stopped after
    public async Task ARestoreStoppedBetweenItsClaimAndTheSwap_IsAppliedAtTheNextStart(bool databaseMoved)
    {
        await StageAsync(tagsInBackup: 2, tagsNow: 5);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        File.Copy(env.Location.PendingDatabasePath, env.Location.SwapDatabasePath);
        File.Move(env.Location.PendingDatabasePath, env.Location.ClaimedDatabasePath);
        if (databaseMoved)
        {
            foreach (var suffix in DatabaseFileSuffixes.Where(suffix => File.Exists(env.Location.DatabasePath + suffix)))
            {
                File.Move(env.Location.DatabasePath + suffix, env.Location.DatabasePath + ".replaced" + suffix);
            }
        }
        Assert.True(env.Service.RestorePending);

        Assert.True(await BackupRestoreApplier.ApplyPendingAsync(env.Location, env.Time, NullLogger.Instance));

        Assert.Equal(2, await env.TagCountAsync());
        Assert.False(env.Service.RestorePending);
        Assert.Equal(5, Assert.Single(await env.Service.ListAsync(), e => e.Kind == BackupKind.PreRestore).Manifest.Tags);
        await env.AddTagsAsync(1);
        Assert.False(await BackupRestoreApplier.ApplyPendingAsync(env.Location, env.Time, NullLogger.Instance));
        Assert.Equal(3, await env.TagCountAsync());
    }

    /// <summary>Something in the way of moving the database aside: from the start, or only once that was checked, so that the
    /// swap itself fails after the restore is claimed.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ApplyPendingAsync_WhenTheDatabaseCantBeSetAside_KeepsIt_AndTheRestoreStaysStaged(bool failsAfterTheClaim)
    {
        await StageAsync(tagsInBackup: 2, tagsNow: 5);
        var blocked = env.Location.DatabasePath + ".replaced";
        if (!failsAfterTheClaim) Directory.CreateDirectory(blocked);
        var logger = new ListLogger<BackupServiceTests>();

        Assert.False(await BackupRestoreApplier.ApplyPendingAsync(env.Location, env.Time, logger, volumeOf: _ =>
        {
            // Asked after the check for leftovers and before the claim.
            Directory.CreateDirectory(blocked);
            return ("/", long.MaxValue);
        }));

        var error = Assert.Single(logger.Entries, e => e.Level == LogLevel.Error).Exception!.Message;
        Assert.Equal(!failsAfterTheClaim, error.Contains("are in the way"));
        // Refused at once, it mustn't leave a backup at every start.
        Assert.Equal(failsAfterTheClaim ? 1 : 0, (await env.Service.ListAsync()).Count(e => e.Kind == BackupKind.PreRestore));
        Assert.Equal(5, await env.TagCountAsync());
        Assert.True(File.Exists(env.Location.PendingDatabasePath));
        Assert.False(File.Exists(env.Location.ClaimedDatabasePath));
        Assert.False(File.Exists(env.Location.SwapDatabasePath));

        Directory.Delete(blocked);
        Assert.True(await BackupRestoreApplier.ApplyPendingAsync(env.Location, env.Time, NullLogger.Instance));
        Assert.Equal(2, await env.TagCountAsync());
    }

    /// <summary>A folder where the copy next to the database goes: only found out after the pre-restore backup.</summary>
    private string BlockTheSwap() => Directory.CreateDirectory(env.Location.SwapDatabasePath).FullName;

    private async Task<List<string>> PreRestoreBackupsAsync() =>
        [.. (await env.Service.ListAsync()).Where(e => e.Kind == BackupKind.PreRestore).Select(e => e.FileName)];

    [Fact]
    public async Task ARestoreThatKeepsFailingAtTheSwap_KeepsOnePreRestoreBackup()
    {
        await StageAsync(tagsInBackup: 2, tagsNow: 5);
        var blocked = BlockTheSwap();
        for (var start = 0; start < 3; start++)
        {
            Assert.False(await BackupRestoreApplier.ApplyPendingAsync(env.Location, env.Time, NullLogger.Instance));
            env.Time.Advance(TimeSpan.FromMinutes(1));
        }
        var kept = Assert.Single(await PreRestoreBackupsAsync());

        Directory.Delete(blocked);
        Assert.True(await BackupRestoreApplier.ApplyPendingAsync(env.Location, env.Time, NullLogger.Instance));

        Assert.Equal(2, await env.TagCountAsync());
        Assert.Equal(kept, Assert.Single(await PreRestoreBackupsAsync()));
        Assert.Equal(5, BackupArchive.ReadManifest(Path.Combine(env.Location.Folder, kept))!.Tags);
        // The note that names the backups to use if the restored database can't be upgraded.
        Assert.Contains(kept, await File.ReadAllTextAsync(Path.Combine(env.Location.Folder, ".last-restore.json")), StringComparison.Ordinal);
    }

    /// <summary>Whatever makes the earlier backup not certainly this restore's copy of the data there is now.</summary>
    [Theory]
    [InlineData("database changed")]
    [InlineData("backup deleted")]
    [InlineData("backup damaged")]
    [InlineData("staged again")]
    [InlineData("note damaged")]
    public async Task ARetriedRestore_MakesANewPreRestoreBackup_WhenTheEarlierOneMightNotDo(string reason)
    {
        var backup = await StageAsync(tagsInBackup: 2, tagsNow: 5);
        var blocked = BlockTheSwap();
        Assert.False(await BackupRestoreApplier.ApplyPendingAsync(env.Location, env.Time, NullLogger.Instance));
        var first = Assert.Single(await PreRestoreBackupsAsync());
        var firstPath = Path.Combine(env.Location.Folder, first);
        env.Time.Advance(TimeSpan.FromMinutes(1));
        switch (reason)
        {
            case "database changed":
                // The same number of rows, and the same size.
                await using (var db = env.Factory.CreateDbContext())
                {
                    var tag = await db.Tags.OrderBy(t => t.Id).FirstAsync();
                    tag.Name = "X" + tag.Name[1..];
                    await db.SaveChangesAsync();
                }
                break;
            case "backup deleted":
                File.Delete(firstPath);
                break;
            case "backup damaged":
                var bytes = await File.ReadAllBytesAsync(firstPath);
                bytes.AsSpan(bytes.Length / 2, 16).Fill(0xFF);
                await File.WriteAllBytesAsync(firstPath, bytes);
                break;
            case "staged again":
                Assert.True((await env.Service.CancelRestoreAsync()).Success);
                Assert.True((await env.Service.StageRestoreAsync(backup.FileName)).Success);
                break;
            case "note damaged":
                await File.WriteAllTextAsync(Path.Combine(env.Location.PendingFolder, "kept-backup.txt"), "..");
                break;
        }

        Directory.CreateDirectory(blocked);
        Assert.False(await BackupRestoreApplier.ApplyPendingAsync(env.Location, env.Time, NullLogger.Instance));

        var second = Assert.Single(await PreRestoreBackupsAsync(), name => name != first);
        Assert.Equal(5, BackupArchive.ReadManifest(Path.Combine(env.Location.Folder, second))!.Tags);
    }

    /// <summary>Where SQLite can't snapshot the current database, the plain copy of its files is used again too.</summary>
    [Fact]
    public async Task ARestoreThatKeepsFailing_WithoutASnapshot_CopiesTheDatabaseAgainOnlyWhenItChanged()
    {
        await StageAsync(tagsInBackup: 2, tagsNow: 5);
        BlockTheSwap();
        var location = env.Location with { ConnectionString = $"Data Source={Path.Combine(env.Location.Folder, "missing", "x.db")}" };
        async Task<int> CopiesAfterAStartAsync()
        {
            Assert.False(await BackupRestoreApplier.ApplyPendingAsync(location, env.Time, NullLogger.Instance));
            env.Time.Advance(TimeSpan.FromMinutes(1));
            return Directory.GetDirectories(env.Location.Folder, "pre-restore-files-*").Length;
        }

        Assert.Equal(1, await CopiesAfterAStartAsync());
        Assert.Equal(1, await CopiesAfterAStartAsync());
        await env.AddTagsAsync(1);
        Assert.Equal(2, await CopiesAfterAStartAsync());
    }

    /// <summary>A database too damaged to be recognised as one is only the same when every byte of its files is.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)] // SQLite moves the log into the database when the snapshot's connection closes
    [InlineData(true, true)] // SQLite can't open the database, so the log stays
    public async Task ARestoreThatKeepsFailing_OverADamagedDatabase_CopiesItAgainOnlyWhenAByteChanged(bool withLog, bool logStays)
    {
        await StageAsync(tagsInBackup: 2, tagsNow: 5);
        BlockTheSwap();
        var database = env.Location.DatabasePath;
        // Closing the last connection empties the log; while this one is open it holds the update, which leaves the first
        // page out of it (SQLite would read that page from the log instead of the damaged one, and could make a snapshot).
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        await using (var open = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={database};Pooling=False"))
        {
            await open.OpenAsync();
            await using var update = open.CreateCommand();
            update.CommandText = "UPDATE Tags SET Name = 'Gat 1' WHERE Name = 'Tag 1'";
            Assert.Equal(1, await update.ExecuteNonQueryAsync());
            File.Copy(database + "-wal", database + ".log");
        }
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        File.Delete(database + "-wal");
        File.Delete(database + "-shm");
        if (withLog) File.Move(database + ".log", database + "-wal");
        await ChangeAsync(database, 0, new byte[4096]);
        var location = logStays
            ? env.Location with { ConnectionString = $"Data Source={Path.Combine(env.Location.Folder, "missing", "x.db")}" }
            : env.Location;
        async Task<int> CopiesAfterAStartAsync()
        {
            Assert.False(await BackupRestoreApplier.ApplyPendingAsync(location, env.Time, NullLogger.Instance));
            env.Time.Advance(TimeSpan.FromMinutes(1));
            return Directory.GetDirectories(env.Location.Folder, "pre-restore-files-*").Length;
        }

        Assert.Equal(1, await CopiesAfterAStartAsync());
        Assert.Equal(logStays, new FileInfo(database + "-wal") is { Exists: true, Length: > 0 });
        Assert.Equal(1, await CopiesAfterAStartAsync());
        Assert.Equal(1, await CopiesAfterAStartAsync());
        var changed = logStays ? database + "-wal" : database;
        await ChangeAsync(changed, new FileInfo(changed).Length - 1, [0xA5]);
        Assert.Equal(2, await CopiesAfterAStartAsync());
    }

    private static async Task ChangeAsync(string path, long offset, byte[] bytes)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Write);
        file.Position = offset;
        await file.WriteAsync(bytes);
    }

    [Fact]
    public async Task StageRestoreAsync_OverAnUnfinishedEarlierOne_AppliesTheNewOne_AndCancelDropsBoth()
    {
        var backup = await StageAsync(tagsInBackup: 2, tagsNow: 5);
        File.Move(env.Location.PendingDatabasePath, env.Location.ClaimedDatabasePath);
        await File.WriteAllTextAsync(env.Location.SwapDatabasePath, "a copy");
        Assert.True(env.Service.RestorePending);

        Assert.True((await env.Service.StageRestoreAsync(backup.FileName)).Success);
        Assert.False(File.Exists(env.Location.ClaimedDatabasePath));

        await File.WriteAllTextAsync(env.Location.ClaimedDatabasePath, "unfinished");
        Assert.True((await env.Service.CancelRestoreAsync()).Success);
        Assert.False(env.Service.RestorePending);
    }

    /// <summary>Copies <paramref name="zipPath"/> with an extra, unknown migration recorded in its database.</summary>
    private async Task<string> WithNewerMigrationAsync(string zipPath)
    {
        var database = Path.Combine(env.Location.Folder, "tamper.db");
        await BackupArchive.ExtractDatabaseAsync(zipPath, database, long.MaxValue, CancellationToken.None);
        await using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={database};Pooling=False"))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "INSERT INTO __EFMigrationsHistory (MigrationId, ProductVersion) VALUES ('99999999999999_FromTheFuture', '99.0.0')";
            await command.ExecuteNonQueryAsync();
        }

        var output = Path.Combine(env.Location.Folder, "tampered.zip");
        await BackupArchive.CreateAsync(output, database, BackupArchive.ReadManifest(zipPath)!, CancellationToken.None);
        return output;
    }

    [Fact]
    public async Task ApplyPendingAsync_WhenTheCurrentDatabaseIsUnreadable_StillRestores_AndKeepsAPlainCopyOfIt()
    {
        await env.AddTagsAsync(2);
        var backup = await env.Service.CreateAsync(BackupKind.Manual);
        await env.Service.StageRestoreAsync(backup.FileName);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        File.Delete(env.Location.DatabasePath + "-wal");
        File.Delete(env.Location.DatabasePath + "-shm");
        await File.WriteAllTextAsync(env.Location.DatabasePath, "this is not a database, just damaged bytes");

        var applied = await BackupRestoreApplier.ApplyPendingAsync(env.Location, env.Time, NullLogger.Instance);

        Assert.True(applied);
        Assert.Equal(2, await env.TagCountAsync());
        var copy = Assert.Single(Directory.GetDirectories(env.Location.Folder, "pre-restore-files-*"));
        Assert.Equal("this is not a database, just damaged bytes", await File.ReadAllTextAsync(Path.Combine(copy, "Javbuddy.db")));
        Assert.False(Directory.Exists(env.Location.PendingFolder));
    }

    [Fact]
    public async Task ApplyPendingAsync_WhenTheSwapFails_KeepsTheDatabaseAndTheStagedRestore()
    {
        await env.AddTagsAsync(2);
        var backup = await env.Service.CreateAsync(BackupKind.Manual);
        await env.AddTagsAsync(3);
        await env.Service.StageRestoreAsync(backup.FileName);
        // A directory where the swap file goes makes the copy into place fail.
        Directory.CreateDirectory(env.Location.DatabasePath + ".restoring");

        var applied = await BackupRestoreApplier.ApplyPendingAsync(env.Location, env.Time, NullLogger.Instance);

        Assert.False(applied);
        Assert.True(env.Service.RestorePending);
        Assert.Equal(5, await env.TagCountAsync());
    }

    [Fact]
    public async Task SwapIn_WhenTheNewDatabaseCannotMoveIn_PutsTheDatabaseAndItsLogBack()
    {
        var path = env.Location.DatabasePath;
        await WriteFilesAsync(path, "main", "wal", "shm");

        Assert.ThrowsAny<IOException>(() => BackupRestoreApplier.SwapIn(path + ".missing", path, NullLogger.Instance));

        Assert.Equal(["main", "wal", "shm"], await ReadFilesAsync(path));
        Assert.Equal([null, null, null], await ReadFilesAsync(path + ".replaced"));
    }

    [Fact]
    public async Task SwapIn_LeavesOnlyTheNewDatabase()
    {
        var path = env.Location.DatabasePath;
        await WriteFilesAsync(path, "main", "wal", "shm");
        await File.WriteAllTextAsync(path + ".new", "new");

        BackupRestoreApplier.SwapIn(path + ".new", path, NullLogger.Instance);

        Assert.Equal(["new", null, null], await ReadFilesAsync(path));
        Assert.Equal([null, null, null], await ReadFilesAsync(path + ".replaced"));
    }

    [Theory]
    [InlineData(false)] // killed after moving the main file aside
    [InlineData(true)] // killed after moving its log too
    public async Task ApplyPendingAsync_AfterARestoreKilledBeforeTheNewDatabaseArrived_PutsTheOldOneBack(bool logMovedToo)
    {
        var path = env.Location.DatabasePath;
        await WriteFilesAsync(path, null, logMovedToo ? null : "wal", null);
        await WriteFilesAsync(path + ".replaced", "main", logMovedToo ? "wal" : null, null);

        Assert.False(await BackupRestoreApplier.ApplyPendingAsync(env.Location, env.Time, NullLogger.Instance));

        Assert.Equal(["main", "wal", null], await ReadFilesAsync(path));
        Assert.Equal([null, null, null], await ReadFilesAsync(path + ".replaced"));
    }

    [Fact]
    public async Task ApplyPendingAsync_AfterARestoreKilledOnceTheNewDatabaseArrived_KeepsItAndNeverGivesItTheOldLog()
    {
        var path = env.Location.DatabasePath;
        await WriteFilesAsync(path, "new", null, null);
        await WriteFilesAsync(path + ".replaced", "main", "wal", "shm");

        Assert.False(await BackupRestoreApplier.ApplyPendingAsync(env.Location, env.Time, NullLogger.Instance));

        Assert.Equal(["new", null, null], await ReadFilesAsync(path));
        Assert.Equal([null, null, null], await ReadFilesAsync(path + ".replaced"));
    }

    [Fact]
    public async Task PrepareAsync_WhenTheDatabaseCannotBePutBack_RefusesToStart_AndLeavesEveryFile()
    {
        var path = env.Location.DatabasePath;
        // A log beside the missing database blocks putting back the one that was set aside with it.
        await WriteFilesAsync(path, null, "other wal", null);
        await WriteFilesAsync(path + ".replaced", "main", "wal", null);

        Assert.False(await DatabaseStartup.PrepareAsync(env.Factory, env.Location, env.Time, NullLogger.Instance));

        Assert.Equal([null, "other wal", null], await ReadFilesAsync(path));
        Assert.Equal(["main", "wal", null], await ReadFilesAsync(path + ".replaced"));
    }

    private static readonly string[] DatabaseFileSuffixes = ["", "-wal", "-shm"];

    /// <summary>Makes the database, -wal and -shm files at <paramref name="path"/> hold these texts; null for no file.</summary>
    private static async Task WriteFilesAsync(string path, params string?[] contents)
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var (suffix, content) in DatabaseFileSuffixes.Zip(contents))
        {
            File.Delete(path + suffix);
            if (content is not null) await File.WriteAllTextAsync(path + suffix, content);
        }
    }

    private static async Task<List<string?>> ReadFilesAsync(string path)
    {
        var contents = new List<string?>();
        foreach (var suffix in DatabaseFileSuffixes)
        {
            contents.Add(File.Exists(path + suffix) ? await File.ReadAllTextAsync(path + suffix) : null);
        }
        return contents;
    }

    [Fact]
    public async Task ImportAsync_WhileTheUploadIsStillArriving_LetsABackupRun_AndSurvivesItsPrune()
    {
        await env.AddTagsAsync(3);
        var exported = await env.Service.CreateAsync(BackupKind.Manual);
        var bytes = await File.ReadAllBytesAsync(Path.Combine(env.Location.Folder, exported.FileName));
        using var upload = new PausedStream(bytes);

        var import = env.Service.ImportAsync(upload);
        await upload.FirstRead.WaitAsync(TimeSpan.FromSeconds(30));
        // Creating a backup also removes leftover scratch folders, which the import's isn't.
        await env.Service.CreateAsync(BackupKind.Auto).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.False(import.IsCompleted);
        upload.Resume();
        var result = await import.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(3, (await env.Service.ListAsync()).Count);
        Assert.Empty(Directory.GetDirectories(env.Location.Folder, ".tmp-*"));
    }

    /// <summary>Gives its first half at once and the rest only after <see cref="Resume"/>, like a slow upload.</summary>
    private sealed class PausedStream(byte[] bytes) : MemoryStream(bytes)
    {
        private readonly TaskCompletionSource paused = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource resumed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task FirstRead => paused.Task;

        public void Resume() => resumed.TrySetResult();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var half = Length / 2;
            if (Position < half) return Read(buffer.Span[..(int)Math.Min(buffer.Length, half - Position)]);
            paused.TrySetResult();
            await resumed.Task.WaitAsync(cancellationToken);
            return Read(buffer.Span);
        }
    }

    [Fact]
    public async Task PruneAsync_RemovesScratchFoldersAndLeftoverFromACrashedBackup()
    {
        var leftover = Directory.CreateDirectory(Path.Combine(env.Location.Folder, ".tmp-deadbeef"));
        await File.WriteAllTextAsync(Path.Combine(leftover.FullName, "Javbuddy.db"), "partial");
        var pending = Directory.CreateDirectory(env.Location.PendingFolder); // not scratch: a staged restore

        await env.Service.PruneAsync();

        Assert.False(leftover.Exists || Directory.Exists(leftover.FullName));
        Assert.True(Directory.Exists(pending.FullName));
    }
}
