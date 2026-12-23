using Javbuddy.Models;
using Javbuddy.Services.Scenes;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace Javbuddy.Tests.Services.Scenes;

public class ApexPlaybackSettingsServiceTests : IDisposable
{
    private readonly TestDbContextFactory dbFactory = new();

    public void Dispose() => dbFactory.Dispose();

    private ApexPlaybackSettingsService Service(Dictionary<string, string?>? env = null) =>
        new(dbFactory, new ConfigurationBuilder().AddInMemoryCollection(env ?? []).Build());

    [Fact]
    public async Task WithNothingSaved_PlaysFiveSecondsEitherSide()
    {
        Assert.Equal(new ApexWindow(5, 5), await Service().GetEffectiveAsync());
    }

    [Fact]
    public async Task SaveAsync_UpsertsTheSingleRow()
    {
        var service = Service();
        Assert.Null(await service.SaveAsync(leadInSeconds: 3));
        Assert.Null(await service.SaveAsync(tailSeconds: 10));

        await using var db = await dbFactory.CreateDbContextAsync();
        var row = Assert.Single(db.ApexPlaybackSettings);
        Assert.Equal((3d, 10d), (row.LeadInSeconds, row.TailSeconds));
        Assert.Equal(new ApexWindow(3, 10), await service.GetEffectiveAsync());
    }

    /// <summary>On Postgres a transaction doesn't keep the apexes it read from being changed (SQLite's does).</summary>
    [PostgresFact]
    public async Task RecomputeApexGroups_AnApexMovedMeanwhile_IsntGroupedByItsOldTime()
    {
        var before = new BeforeNextSave();
        using var factory = new TestDbContextFactory(before);
        var movie = new Movie { Code = "APEX-001", MediaDurationSeconds = 900 };
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.Movies.Add(movie);
            await db.SaveChangesAsync();
        }
        var settings = new ApexPlaybackSettingsService(factory, new ConfigurationBuilder().Build());
        var apexes = TestServices.MovieApexService(factory, playbackSettings: settings);
        await apexes.AddApexAsync(movie.Id, 100, []);
        var second = (await apexes.AddApexAsync(movie.Id, 104, [], groupWithPrevious: true)).ApexId!.Value;
        await using (var db = await factory.CreateDbContextAsync())
        {
            // So that the recompute has something to save.
            await db.MovieApexes.ExecuteUpdateAsync(s => s.SetProperty(a => a.GroupLeaderId, (int?)null));
        }

        Task? move = null;
        before.Do(async () =>
        {
            move = Task.Run(() => apexes.UpdateApexAsync(second, 500, []));
            // Time enough to save, were nothing holding it back.
            await Task.WhenAny(move, Task.Delay(500));
        });
        await settings.RecomputeApexGroupsAsync();
        await move!.WaitAsync(TimeSpan.FromSeconds(30));

        await using var check = await factory.CreateDbContextAsync();
        var moved = await check.MovieApexes.SingleAsync(a => a.Id == second);
        Assert.Equal((500d, null), (moved.Seconds, moved.GroupLeaderId));
    }

    [Fact]
    public async Task SaveAsync_RejectsAnInvalidWindow_WithoutSaving()
    {
        var service = Service();

        Assert.NotNull(await service.SaveAsync(leadInSeconds: -1));
        Assert.NotNull(await service.SaveAsync(tailSeconds: 0));

        await using var db = await dbFactory.CreateDbContextAsync();
        Assert.Empty(db.ApexPlaybackSettings);
    }

    [Fact]
    public async Task SaveAsync_WhenBothStoredSidesAreInvalid_EachCanStillBeCorrected()
    {
        await using (var db = await dbFactory.CreateDbContextAsync())
        {
            db.ApexPlaybackSettings.Add(new ApexPlaybackSettings { LeadInSeconds = -1, TailSeconds = 0 });
            await db.SaveChangesAsync();
        }
        var service = Service();

        Assert.Null(await service.SaveAsync(leadInSeconds: 3));
        Assert.Contains("tail", await service.SaveAsync(tailSeconds: 0));
        Assert.Null(await service.SaveAsync(tailSeconds: 10));

        Assert.Equal(new ApexWindow(3, 10), await service.GetEffectiveAsync());
    }

    [Fact]
    public async Task EachEnvironmentVariable_OverridesJustItsOwnField_AndAnInvalidOneIsIgnored()
    {
        await Service().SaveAsync(leadInSeconds: 3, tailSeconds: 10);

        var tail = Service(new() { ["ApexPlayback:TailSeconds"] = "7.5" });
        Assert.Equal(new ApexWindow(3, 7.5), await tail.GetEffectiveAsync());
        Assert.True(tail.IsSetByEnvironment(nameof(ApexPlaybackSettings.TailSeconds)));
        Assert.False(tail.IsSetByEnvironment(nameof(ApexPlaybackSettings.LeadInSeconds)));

        var invalid = Service(new() { ["ApexPlayback:LeadInSeconds"] = "-2", ["ApexPlayback:TailSeconds"] = "soon" });
        Assert.Equal(new ApexWindow(3, 10), await invalid.GetEffectiveAsync());
        Assert.False(invalid.IsSetByEnvironment(nameof(ApexPlaybackSettings.LeadInSeconds)));
    }
}
