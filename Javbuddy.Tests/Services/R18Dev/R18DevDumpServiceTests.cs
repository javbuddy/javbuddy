using Javbuddy.Models;
using Javbuddy.Services.R18Dev;
using Javbuddy.Tests.TestSupport;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Javbuddy.Tests.Services.R18Dev;

/// <summary>Deleting the r18.dev dump and the settings bookkeeping that goes with it, against a real
/// temp-dir sidecar file and the real settings table.</summary>
[Collection(SqlitePoolCollection.Name)]
public class R18DevDumpServiceTests : IDisposable
{
    private readonly string tempDir = Directory.CreateTempSubdirectory("r18devdumpservice").FullName;
    private readonly BeforeNextSave before = new();
    private readonly TestDbContextFactory factory;
    private readonly R18DevDumpStore store;
    private readonly R18DevSettingsService settingsService;
    private readonly R18DevDumpService service;
    private readonly string dumpPath;

    public R18DevDumpServiceTests()
    {
        factory = new TestDbContextFactory(before);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Default"] = $"Data Source={Path.Combine(tempDir, "Test.db")}"
            })
            .Build();
        dumpPath = R18DevDumpPaths.GetDbPath(configuration);
        store = new R18DevDumpStore(configuration);
        settingsService = new R18DevSettingsService(factory, new ConfigurationBuilder().Build());
        service = new R18DevDumpService(store, settingsService, NullLogger<R18DevDumpService>.Instance);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        factory.Dispose();
        Directory.Delete(tempDir, recursive: true);
    }

    private void CreateDump() => File.WriteAllText(dumpPath, "not a real dump");

    private static R18DevSettings ImportedSettings(bool enabled) => new()
    {
        Enabled = enabled,
        DumpSourceOverride = "/dumps/x.sql",
        LastImportedAt = DateTime.UtcNow,
        LastImportSourceDate = "2026-09-01",
        LastImportSummary = "10 rows",
        LastImportError = "boom",
    };

    [Fact]
    public void IsDumpAvailable_FollowsTheFileOnDisk()
    {
        Assert.False(service.IsDumpAvailable());

        CreateDump();

        Assert.True(service.IsDumpAvailable());
    }

    [Fact]
    public async Task DeleteDumpAsync_RemovesTheFile_ClearsTheSavedBookkeeping_AndKeepsTheRest()
    {
        CreateDump();
        await settingsService.SaveAsync(ImportedSettings(enabled: true));

        await service.DeleteDumpAsync();

        Assert.False(File.Exists(dumpPath));
        var loaded = await settingsService.GetStoredAsync();
        Assert.True(loaded.Enabled);
        Assert.Equal("/dumps/x.sql", loaded.DumpSourceOverride);
        Assert.Null(loaded.LastImportedAt);
        Assert.Null(loaded.LastImportSourceDate);
        Assert.Null(loaded.LastImportSummary);
        Assert.Null(loaded.LastImportError);
    }

    [Fact]
    public async Task SaveAsync_DisablingAnEnabledSource_DeletesTheDumpAndClearsTheBookkeeping()
    {
        CreateDump();
        var settings = ImportedSettings(enabled: false);

        await service.SaveAsync(settings, wasEnabled: true);

        Assert.False(File.Exists(dumpPath));
        var loaded = await settingsService.GetStoredAsync();
        Assert.False(loaded.Enabled);
        Assert.Null(loaded.LastImportedAt);
        Assert.Null(loaded.LastImportSummary);
        Assert.Null(loaded.LastImportError);
    }

    [Fact]
    public async Task SaveAsync_DisablingWithASavedRow_ClearsItsBookkeeping()
    {
        CreateDump();
        await settingsService.SaveAsync(ImportedSettings(enabled: true));
        var form = await settingsService.GetStoredAsync();
        form.Enabled = false;

        await service.SaveAsync(form, wasEnabled: true);

        var loaded = await settingsService.GetStoredAsync();
        Assert.False(loaded.Enabled);
        Assert.Null(loaded.LastImportedAt);
        Assert.Null(loaded.LastImportSourceDate);
        Assert.Null(loaded.LastImportSummary);
        Assert.Null(loaded.LastImportError);
    }

    [Fact]
    public async Task SaveAsync_DisablingFailsToSave_KeepsTheDumpAndItsBookkeeping()
    {
        CreateDump();
        await settingsService.SaveAsync(ImportedSettings(enabled: true));
        var form = await settingsService.GetStoredAsync();
        form.Enabled = false;
        before.Do(() => throw new InvalidOperationException("database is locked"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SaveAsync(form, wasEnabled: true));

        Assert.True(File.Exists(dumpPath));
        var loaded = await settingsService.GetStoredAsync();
        Assert.True(loaded.Enabled);
        Assert.Equal("10 rows", loaded.LastImportSummary);
    }

    [Fact]
    public async Task SaveAsync_TheDumpCannotBeDeleted_StaysSwitchedOffAndSaysSo_KeepingTheBookkeeping()
    {
        await settingsService.SaveAsync(ImportedSettings(enabled: true));
        var form = await settingsService.GetStoredAsync();
        form.Enabled = false;
        var stuck = Substitute.For<IR18DevDumpStore>();
        stuck.When(s => s.DeleteDump()).Do(_ => throw new IOException("The file is in use."));

        var message = await new R18DevDumpService(stuck, settingsService, NullLogger<R18DevDumpService>.Instance).SaveAsync(form, wasEnabled: true);

        Assert.Contains("The file is in use.", message);
        var loaded = await settingsService.GetStoredAsync();
        Assert.False(loaded.Enabled);
        Assert.Equal("10 rows", loaded.LastImportSummary);
        Assert.Equal("10 rows", form.LastImportSummary);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task SaveAsync_WithoutDisablingAnEnabledSource_KeepsTheDumpAndTheBookkeeping(bool wasEnabled, bool enabled)
    {
        CreateDump();
        var settings = ImportedSettings(enabled);

        await service.SaveAsync(settings, wasEnabled);

        Assert.True(File.Exists(dumpPath));
        var loaded = await settingsService.GetStoredAsync();
        Assert.Equal(enabled, loaded.Enabled);
        Assert.Equal("10 rows", loaded.LastImportSummary);
    }
}
