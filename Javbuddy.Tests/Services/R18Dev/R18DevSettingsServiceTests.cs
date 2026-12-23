using Javbuddy.Models;
using Javbuddy.Services.R18Dev;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace Javbuddy.Tests.Services.R18Dev;

public class R18DevSettingsServiceTests
{
    [Fact]
    public async Task GetAsync_EmptyTable_ReturnsUnsavedDefaults()
    {
        using var factory = new TestDbContextFactory();

        var settings = await new R18DevSettingsService(factory, new ConfigurationBuilder().Build()).GetStoredAsync();

        Assert.Equal(0, settings.Id);
        Assert.False(settings.Enabled);
        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(0, await db.R18DevSettings.CountAsync());
    }

    [Fact]
    public async Task SaveAsync_FirstSaveInserts_AndAssignsIdToTheModel()
    {
        using var factory = new TestDbContextFactory();
        var service = new R18DevSettingsService(factory, new ConfigurationBuilder().Build());
        var settings = new R18DevSettings { Enabled = true, DumpSourceOverride = "/dumps/x.sql" };

        await service.SaveAsync(settings);

        Assert.NotEqual(0, settings.Id);
        var loaded = await service.GetStoredAsync();
        Assert.True(loaded.Enabled);
        Assert.Equal("/dumps/x.sql", loaded.DumpSourceOverride);
    }

    [Fact]
    public async Task SaveAsync_AFormOpenedBeforeAnImport_WritesItsSettingsAndKeepsTheImportsBookkeeping()
    {
        using var factory = new TestDbContextFactory();
        var service = new R18DevSettingsService(factory, new ConfigurationBuilder().Build());
        await service.SaveAsync(new R18DevSettings { Enabled = true, LastImportSummary = "old", LastImportError = "boom" });
        var form = await service.GetStoredAsync();

        var importedAt = new DateTime(2026, 11, 24, 0, 0, 0, DateTimeKind.Utc);
        await using (var db = await factory.CreateDbContextAsync())
        {
            await db.R18DevSettings.ExecuteUpdateAsync(s => s
                .SetProperty(r => r.LastImportedAt, importedAt)
                .SetProperty(r => r.LastImportSourceDate, "2026-11-24")
                .SetProperty(r => r.LastImportSummary, "new")
                .SetProperty(r => r.LastImportError, (string?)null));
        }
        form.DumpSourceOverride = "/dumps/x.sql";
        await service.SaveAsync(form);

        var loaded = await service.GetStoredAsync();
        Assert.Equal("/dumps/x.sql", loaded.DumpSourceOverride);
        Assert.Equal((importedAt, "2026-11-24", "new", null),
            (loaded.LastImportedAt, loaded.LastImportSourceDate, loaded.LastImportSummary, loaded.LastImportError));
        await using var check = await factory.CreateDbContextAsync();
        Assert.Equal(1, await check.R18DevSettings.CountAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TwoFirstWritesAtOnce_ShareOneRow(bool secondIsAnImport)
    {
        var before = new BeforeNextSave();
        using var factory = TestDbContextFactory.WithConnectionPerContext(before);
        Task? second = null;
        before.Do(async () =>
        {
            // Without the lock it also finds no row and inserts one, before the first save does.
            second = secondIsAnImport
                ? Service(factory).RecordImportAsync(new R18DevImportResult(true, null, "2026-11-24", 10, 2))
                : Service(factory).SaveAsync(new R18DevSettings { Enabled = true, DumpSourceOverride = "/dumps/second.sql" });
            await Task.WhenAny(second, Task.Delay(TimeSpan.FromSeconds(1)));
        });

        await Service(factory).SaveAsync(new R18DevSettings { Enabled = true, DumpSourceOverride = "/dumps/first.sql" });
        await second!;

        await using var db = await factory.CreateDbContextAsync();
        var row = await db.R18DevSettings.SingleAsync();
        Assert.Equal(
            secondIsAnImport ? ("/dumps/first.sql", "10 movies, 2 actresses") : ("/dumps/second.sql", null),
            (row.DumpSourceOverride, row.LastImportSummary));
    }

    private static R18DevSettingsService Service(TestDbContextFactory factory, string? enabledEnv = null) =>
        new(factory, new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["R18Dev:Enabled"] = enabledEnv }).Build());

    [Fact]
    public async Task TheEnabledEnvironmentVariable_OverridesTheSavedValue_WithoutChangingTheStoredRow()
    {
        using var factory = new TestDbContextFactory();
        await Service(factory).SaveAsync(new R18DevSettings { Enabled = false });
        var service = Service(factory, "true");

        Assert.True((await service.GetEffectiveAsync()).Enabled);
        Assert.False((await service.GetStoredAsync()).Enabled);
        Assert.True(service.IsEnabledSetByEnvironment);
    }

    [Fact]
    public async Task TheEnabledEnvironmentVariable_CanSwitchTheSourceOff()
    {
        using var factory = new TestDbContextFactory();
        await Service(factory).SaveAsync(new R18DevSettings { Enabled = true });

        Assert.False((await Service(factory, "false").GetEffectiveAsync()).Enabled);
    }

    [Fact]
    public async Task WithoutTheEnvironmentVariable_EffectiveIsTheSavedValue()
    {
        using var factory = new TestDbContextFactory();
        var service = Service(factory);
        await service.SaveAsync(new R18DevSettings { Enabled = true });

        Assert.True((await service.GetEffectiveAsync()).Enabled);
        Assert.False(service.IsEnabledSetByEnvironment);
    }

    [Fact]
    public void AnEnabledValueThatIsNotABool_DoesNotCountAsSet() =>
        Assert.False(Service(new TestDbContextFactory(), "maybe").IsEnabledSetByEnvironment);
}
