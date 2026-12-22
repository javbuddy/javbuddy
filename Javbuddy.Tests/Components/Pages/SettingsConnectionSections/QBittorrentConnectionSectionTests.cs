using Bunit;
using Javbuddy.Components.Pages.SettingsConnectionSections;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.Settings;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Javbuddy.Tests.Components.Pages.SettingsConnectionSections;

public class QBittorrentConnectionSectionTests : BunitContext
{
    private async Task<TestDbContextFactory> ArrangeAsync(string envCategory)
    {
        var dbFactory = TestDbContextFactory.ForComponents();
        await using (var db = await dbFactory.CreateDbContextAsync())
        {
            db.QBittorrentSettings.Add(new QBittorrentSettings
            {
                BaseUrl = "http://localhost:8080",
                ApiKey = "key",
                Category = "saved"
            });
            await db.SaveChangesAsync();
        }

        Services.AddSingleton<IDbContextFactory<AppDbContext>>(dbFactory);
        Services.AddSingleton(Substitute.For<IQBittorrentClient>());
        Services.AddSingleton<IConnectionSettingsSaveService>(TestServices.ConnectionSettingsSaveService(dbFactory));
        Services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["QBittorrent:Category"] = envCategory }).Build());
        return dbFactory;
    }

    [Fact]
    public async Task DbConnectionWithEnvCategory_LockedFieldShowsTheEnvValue()
    {
        using var dbFactory = await ArrangeAsync("jav");

        var cut = Render<QBittorrentConnectionSection>();

        cut.WaitForAssertion(() =>
        {
            var field = cut.Find("input[placeholder='Javbuddy']");
            Assert.Equal("jav", field.GetAttribute("value"));
            Assert.True(field.HasAttribute("disabled"));
        });
    }

    [Fact]
    public async Task DbConnectionWithEnvCategory_SaveKeepsTheSavedCategoryButSavesTheOtherFields()
    {
        using var dbFactory = await ArrangeAsync("jav");

        var cut = Render<QBittorrentConnectionSection>();
        cut.WaitForAssertion(() => Assert.Equal("jav", cut.Find("input[placeholder='Javbuddy']").GetAttribute("value")));
        cut.Find("input[placeholder='http://localhost:8080']").Change("http://qbittorrent:8080");
        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Contains("Saved.", cut.Markup));
        await using var db = await dbFactory.CreateDbContextAsync();
        var row = await db.QBittorrentSettings.SingleAsync();
        Assert.Equal("saved", row.Category);
        Assert.Equal("http://qbittorrent:8080", row.BaseUrl);
    }
}
