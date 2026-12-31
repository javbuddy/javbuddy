using Javbuddy.Models;
using Javbuddy.Services.Nfo;
using Javbuddy.Tests.TestSupport;

namespace Javbuddy.Tests.Services.Nfo;

public sealed class NfoSettingsServiceTests : IDisposable
{
    private readonly TestDbContextFactory dbFactory = new();

    public void Dispose() => dbFactory.Dispose();

    private NfoSettingsService Service(string? env = null) => new(dbFactory, TestConfig.Of(("Nfo:AutoResolveDrift", env)));

    [Fact]
    public async Task WithNothingSaved_DriftIsNeverResolvedAutomatically() =>
        Assert.Equal(NfoAutoResolveMode.Never, (await Service().GetEffectiveAsync()).AutoResolveDrift);

    [Fact]
    public async Task SaveAsync_UpsertsTheSingleRow()
    {
        await Service().SaveAsync(new NfoSettings { AutoResolveDrift = NfoAutoResolveMode.OnImport });
        await Service().SaveAsync(new NfoSettings { AutoResolveDrift = NfoAutoResolveMode.Always });

        await using var db = await dbFactory.CreateDbContextAsync();
        Assert.Equal(NfoAutoResolveMode.Always, Assert.Single(db.NfoSettings).AutoResolveDrift);
    }

    [Theory]
    [InlineData("always", NfoAutoResolveMode.Always, true)]
    [InlineData("sometimes", NfoAutoResolveMode.OnImport, false)]
    [InlineData("", NfoAutoResolveMode.OnImport, false)]
    public async Task TheEnvironmentVariable_OverridesTheSavedValue_WhenItParses(string env, NfoAutoResolveMode expected, bool locked)
    {
        await Service().SaveAsync(new NfoSettings { AutoResolveDrift = NfoAutoResolveMode.OnImport });
        var service = Service(env);

        Assert.Equal(expected, (await service.GetEffectiveAsync()).AutoResolveDrift);
        Assert.Equal(NfoAutoResolveMode.OnImport, (await service.GetStoredAsync()).AutoResolveDrift);
        Assert.Equal(locked, service.IsSetByEnvironment(nameof(NfoSettings.AutoResolveDrift)));
    }
}
