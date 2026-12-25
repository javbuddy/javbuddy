using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Tests.Services.Infrastructure;

public class SettingsRepositoryTests
{
    private static SingleRowSettingsRepository<JavinizerSettings> CreateRepository(TestDbContextFactory factory) =>
        new(
            factory,
            db => db.JavinizerSettings,
            x => x.Id,
            (existing, form) =>
            {
                existing.BaseUrl = form.BaseUrl;
                existing.ExternalUrl = form.ExternalUrl;
                existing.ApiToken = form.ApiToken;
            });

    [Fact]
    public async Task SaveAsync_NoExistingRow_InsertsFormModel()
    {
        using var factory = new TestDbContextFactory();
        var repository = CreateRepository(factory);

        await repository.SaveAsync(new JavinizerSettings { BaseUrl = "http://a.test", ApiToken = "tok" });

        await using var db = await factory.CreateDbContextAsync();
        var row = await db.JavinizerSettings.SingleAsync();
        Assert.Equal("http://a.test", row.BaseUrl);
        Assert.Equal("tok", row.ApiToken);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TwoFirstWritesAtOnce_ShareOneRow_AndTheLaterOneCounts(bool secondIsAnUpdate)
    {
        var before = new BeforeNextSave();
        using var factory = TestDbContextFactory.WithConnectionPerContext(before);
        Task? second = null;
        before.Do(async () =>
        {
            // From another circuit, so on its own repository. Without the lock it also finds no row and inserts one.
            second = secondIsAnUpdate
                ? CreateRepository(factory).UpdateAsync(() => new JavinizerSettings(), s => s.BaseUrl = "http://second.test")
                : CreateRepository(factory).SaveAsync(new JavinizerSettings { BaseUrl = "http://second.test" });
            await Task.WhenAny(second, Task.Delay(TimeSpan.FromSeconds(1)));
        });

        await CreateRepository(factory).SaveAsync(new JavinizerSettings { BaseUrl = "http://first.test" });
        await second!;

        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal("http://second.test", (await db.JavinizerSettings.SingleAsync()).BaseUrl);
    }

    [Fact]
    public async Task AFailedWrite_DoesNotBlockTheNext()
    {
        using var factory = new TestDbContextFactory();
        var repository = CreateRepository(factory);

        await Assert.ThrowsAsync<InvalidOperationException>(() => repository.UpdateAsync(() => new JavinizerSettings(), _ => throw new InvalidOperationException()));
        await repository.SaveAsync(new JavinizerSettings { BaseUrl = "http://a.test" }).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal("http://a.test", (await repository.GetAsync(() => new JavinizerSettings())).BaseUrl);
    }

    [Fact]
    public async Task SaveAsync_ExistingRow_CopiesFieldsOntoIt_PreservingId()
    {
        using var factory = new TestDbContextFactory();
        int existingId;
        await using (var db = await factory.CreateDbContextAsync())
        {
            var row = new JavinizerSettings { BaseUrl = "http://old.test", ApiToken = "old-tok" };
            db.JavinizerSettings.Add(row);
            await db.SaveChangesAsync();
            existingId = row.Id;
        }

        var repository = CreateRepository(factory);
        await repository.SaveAsync(new JavinizerSettings { BaseUrl = "http://new.test", ExternalUrl = "http://ext.test", ApiToken = "new-tok" });

        await using var readDb = await factory.CreateDbContextAsync();
        var row2 = await readDb.JavinizerSettings.SingleAsync();
        Assert.Equal(existingId, row2.Id);
        Assert.Equal("http://new.test", row2.BaseUrl);
        Assert.Equal("http://ext.test", row2.ExternalUrl);
        Assert.Equal("new-tok", row2.ApiToken);
    }
}
