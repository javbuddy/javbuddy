using Javbuddy.Services.Playback;
using Javbuddy.Tests.TestSupport;

namespace Javbuddy.Tests.Services.Playback;

public sealed class WatchHistorySettingsServiceTests : IDisposable
{
    private readonly TestDbContextFactory factory = new();
    private readonly WatchHistoryEnabledCache cache = new();

    public void Dispose() => factory.Dispose();

    private WatchHistorySettingsService Service(string? environment = null) =>
        new(factory, TestConfig.Of(("WatchHistory:Enabled", environment)), cache);

    [Fact]
    public async Task IsOnUntilTurnedOff_ForEveryCircuit()
    {
        var other = Service();
        Assert.True(await other.IsEnabledAsync());

        await Service().SaveAsync(false);

        Assert.False(await other.IsEnabledAsync());
        await using var db = await factory.CreateDbContextAsync();
        Assert.False(Assert.Single(db.WatchHistorySettings).Enabled);
    }

    [Theory]
    [InlineData("false", false, true)]
    [InlineData("on", true, true)]
    [InlineData("maybe", true, false)]
    public async Task TheEnvironmentVariable_OverridesTheSavedValue(string value, bool enabled, bool isSet)
    {
        await Service().SaveAsync(!isSet || !enabled);

        Assert.Equal((enabled, isSet), (await Service(value).IsEnabledAsync(), Service(value).IsSetByEnvironment));
    }
}
