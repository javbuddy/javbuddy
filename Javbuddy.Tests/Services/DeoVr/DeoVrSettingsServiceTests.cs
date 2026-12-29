using Javbuddy.Models;
using Javbuddy.Services.DeoVr;
using Javbuddy.Tests.TestSupport;

namespace Javbuddy.Tests.Services.DeoVr;

public class DeoVrSettingsServiceTests : IDisposable
{
    private readonly TestDbContextFactory dbFactory = new();
    private readonly DeoVrEnabledCache cache = new();

    public void Dispose() => dbFactory.Dispose();

    private DeoVrSettingsService Service(Dictionary<string, string?>? env = null) =>
        new(dbFactory, TestConfig.Of(env ?? []), cache);

    [Fact]
    public async Task WithNothingSaved_IsOff() =>
        Assert.False((await Service().GetEffectiveAsync()).Enabled);

    [Fact]
    public async Task SaveAsync_StoresOneRow()
    {
        var service = Service();
        await service.SaveAsync(new DeoVrSettings { Enabled = true });
        await service.SaveAsync(new DeoVrSettings { Enabled = false });

        await using var db = await dbFactory.CreateDbContextAsync();
        Assert.False(Assert.Single(db.DeoVrSettings).Enabled);
    }

    [Fact]
    public async Task IsEnabledAsync_FollowsASaveOnAnotherCircuit_AndReadsTheDatabaseOnce()
    {
        var other = Service();
        Assert.False(await other.IsEnabledAsync());

        await Service().SaveAsync(new DeoVrSettings { Enabled = true });
        Assert.True(await other.IsEnabledAsync());

        await using var db = await dbFactory.CreateDbContextAsync();
        db.DeoVrSettings.RemoveRange(db.DeoVrSettings);
        await db.SaveChangesAsync();
        Assert.True(await other.IsEnabledAsync());
    }

    [Fact]
    public async Task TheEnabledEnvironmentVariable_OverridesTheSavedValue()
    {
        await Service().SaveAsync(new DeoVrSettings { Enabled = false });
        var service = Service(new() { ["DeoVr:Enabled"] = "true" });

        Assert.True((await service.GetEffectiveAsync()).Enabled);
        Assert.True(await service.IsEnabledAsync());
        Assert.False((await service.GetStoredAsync()).Enabled);
        Assert.True(service.IsSetByEnvironment(nameof(DeoVrSettings.Enabled)));
    }

    [Fact]
    public void AnEnabledValueThatIsNotABool_DoesNotCountAsSet() =>
        Assert.False(Service(new() { ["DeoVr:Enabled"] = "maybe" }).IsSetByEnvironment(nameof(DeoVrSettings.Enabled)));
}
