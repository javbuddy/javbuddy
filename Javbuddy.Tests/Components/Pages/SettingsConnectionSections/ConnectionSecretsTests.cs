using Bunit;
using Javbuddy.Components.Pages.SettingsConnectionSections;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Jellyfin;
using Javbuddy.Services.Prowlarr;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.Settings;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Javbuddy.Tests.Components.Pages.SettingsConnectionSections;

/// <summary>Stored and environment API keys are write-only in Settings › Connections: never rendered, kept on a blank
/// save, replaced by a typed value, removable.</summary>
public class ConnectionSecretsTests : BunitContext
{
    private const string StoredSecret = "stored-secret-123";
    private const string EnvSecret = "env-secret-456";

    private async Task<(TestDbContextFactory Db, IProwlarrClient Client)> ArrangeProwlarrAsync(Dictionary<string, string?>? env = null, string? storedKey = StoredSecret)
    {
        var dbFactory = TestDbContextFactory.ForComponents();
        await using (var db = await dbFactory.CreateDbContextAsync())
        {
            db.ProwlarrSettings.Add(new ProwlarrSettings { BaseUrl = "http://localhost:9696", ApiKey = storedKey });
            await db.SaveChangesAsync();
        }
        Services.AddSingleton<IDbContextFactory<AppDbContext>>(dbFactory);
        Services.AddSingleton<IConnectionSettingsSaveService>(TestServices.ConnectionSettingsSaveService(dbFactory));
        Services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(env ?? []).Build());
        var client = Substitute.For<IProwlarrClient>();
        Services.AddSingleton(client);
        return (dbFactory, client);
    }

    private static async Task<string?> StoredKeyAsync(IDbContextFactory<AppDbContext> dbFactory)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        return (await db.ProwlarrSettings.SingleAsync()).ApiKey;
    }

    [Fact]
    public async Task StoredKey_IsNeverRendered_AndThePlaceholderSaysItIsSaved()
    {
        using var _ = (await ArrangeProwlarrAsync()).Db;

        var cut = Render<ProwlarrConnectionSection>();

        Assert.DoesNotContain(StoredSecret, cut.Markup);
        var input = cut.Find("#prowlarr-api-key");
        Assert.Equal("(saved — leave blank to keep)", input.GetAttribute("placeholder"));
        Assert.Null(input.GetAttribute("value"));
    }

    [Fact]
    public async Task EnvKey_IsNeverRendered_AndTheHintNamesTheVariable()
    {
        using var _ = (await ArrangeProwlarrAsync(new() { ["Prowlarr:ApiKey"] = EnvSecret })).Db;

        var cut = Render<ProwlarrConnectionSection>();

        Assert.DoesNotContain(EnvSecret, cut.Markup);
        Assert.DoesNotContain(StoredSecret, cut.Markup);
        var input = cut.Find("#prowlarr-api-key");
        Assert.True(input.HasAttribute("disabled"));
        Assert.Contains("Prowlarr__ApiKey", cut.Find(".mb-3:has(#prowlarr-api-key) .form-text").TextContent);
    }

    [Fact]
    public async Task EveryFieldLabel_PointsAtItsField()
    {
        using var _ = (await ArrangeProwlarrAsync()).Db;

        var cut = Render<ProwlarrConnectionSection>();

        var labels = cut.FindAll("label.form-label");
        Assert.Equal(3, labels.Count);
        Assert.All(labels, label => Assert.NotNull(cut.Find($"input#{label.GetAttribute("for")}")));
    }

    [Fact]
    public async Task BlankSave_KeepsTheStoredKey()
    {
        using var db = (await ArrangeProwlarrAsync()).Db;

        var cut = Render<ProwlarrConnectionSection>();
        cut.FindAll("input.form-control")[1].Change("https://prowlarr.example.com");
        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Contains("Saved.", cut.Markup));
        Assert.Equal(StoredSecret, await StoredKeyAsync(db));
        Assert.DoesNotContain(StoredSecret, cut.Markup);

        // A second blank save still keeps it.
        cut.Find("form").Submit();
        cut.WaitForAssertion(() => Assert.Contains("Saved.", cut.Markup));
        Assert.Equal(StoredSecret, await StoredKeyAsync(db));
    }

    [Fact]
    public async Task TypedKey_ReplacesTheStoredKey_ThenLaterBlankSavesKeepTheNewOne()
    {
        using var db = (await ArrangeProwlarrAsync()).Db;

        var cut = Render<ProwlarrConnectionSection>();
        cut.Find("#prowlarr-api-key").Change("new-key");
        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Contains("Saved.", cut.Markup));
        Assert.Equal("new-key", await StoredKeyAsync(db));
        Assert.DoesNotContain("new-key", cut.Markup);
        Assert.Equal("(saved — leave blank to keep)", cut.Find("#prowlarr-api-key").GetAttribute("placeholder"));

        cut.Find("form").Submit();
        cut.WaitForAssertion(() => Assert.Contains("Saved.", cut.Markup));
        Assert.Equal("new-key", await StoredKeyAsync(db));
    }

    [Fact]
    public async Task EnvKey_IsNeverSaved_AndTheStoredKeyIsKept()
    {
        using var db = (await ArrangeProwlarrAsync(new() { ["Prowlarr:ApiKey"] = EnvSecret })).Db;

        var cut = Render<ProwlarrConnectionSection>();
        cut.FindAll("input.form-control")[1].Change("https://prowlarr.example.com");
        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Contains("Saved.", cut.Markup));
        Assert.Equal(StoredSecret, await StoredKeyAsync(db));
    }

    [Fact]
    public async Task BlankSave_KeepsAKeySavedMeanwhileFromAnotherTab()
    {
        using var db = (await ArrangeProwlarrAsync(storedKey: null)).Db;

        var cut = Render<ProwlarrConnectionSection>();
        // Another tab saves a key after this form opened.
        await using (var ctx = await db.CreateDbContextAsync())
        {
            (await ctx.ProwlarrSettings.SingleAsync()).ApiKey = "other-tab-key";
            await ctx.SaveChangesAsync();
        }
        cut.FindAll("input.form-control")[1].Change("https://prowlarr.example.com");
        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Contains("Saved.", cut.Markup));
        Assert.Equal("other-tab-key", await StoredKeyAsync(db));
        Assert.DoesNotContain("other-tab-key", cut.Markup);
    }

    [Fact]
    public async Task ClearSavedValue_RemovesTheStoredKeyOnSave()
    {
        using var db = (await ArrangeProwlarrAsync()).Db;

        var cut = Render<ProwlarrConnectionSection>();
        cut.FindAll("button").First(b => b.TextContent.Trim() == "Clear saved value").Click();
        Assert.Contains("removed when you save", cut.Markup);
        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Contains("Saved.", cut.Markup));
        Assert.Null(await StoredKeyAsync(db));
        Assert.Equal("…", cut.Find("#prowlarr-api-key").GetAttribute("placeholder"));
    }

    [Fact]
    public async Task TestConnection_WithABlankField_SavesWithoutLosingTheStoredKey_AndTestsServerSide()
    {
        var (db, client) = await ArrangeProwlarrAsync();
        using var _ = db;
        client.TestConnectionAsync(Arg.Any<CancellationToken>()).Returns(new ProwlarrTestResult(true, "Connected successfully."));

        var cut = Render<ProwlarrConnectionSection>();
        cut.FindAll("button").First(b => b.TextContent.Trim() == "Test connection").Click();

        cut.WaitForAssertion(() => Assert.Contains("Connected successfully.", cut.Markup));
        await client.Received(1).TestConnectionAsync(Arg.Any<CancellationToken>());
        Assert.Equal(StoredSecret, await StoredKeyAsync(db));
    }

    [Theory]
    [InlineData("192.168.1.5:9696")]
    [InlineData("localhost:9696")]
    [InlineData("ftp://prowlarr")]
    public async Task SchemelessOrNonHttpBaseUrl_ShowsAnInlineError_AndIsNotSaved(string url)
    {
        var (db, client) = await ArrangeProwlarrAsync();
        using var _ = db;

        var cut = Render<ProwlarrConnectionSection>();
        cut.FindAll("input.form-control")[0].Change(url);
        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Contains("Base URL must be an absolute http:// or https:// address", cut.Find(".alert-danger").TextContent));
        Assert.DoesNotContain("Saved.", cut.Markup);
        await using var ctx = await db.CreateDbContextAsync();
        Assert.Equal("http://localhost:9696", (await ctx.ProwlarrSettings.SingleAsync()).BaseUrl);

        // Test connection stops at the same error instead of calling the client.
        cut.FindAll("button").First(b => b.TextContent.Trim() == "Test connection").Click();
        cut.WaitForAssertion(() => Assert.Contains("Base URL must be", cut.Find(".alert-danger").TextContent));
        await client.DidNotReceive().TestConnectionAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Javinizer_QBittorrent_Jellyfin_NeverRenderStoredOrEnvSecrets()
    {
        var dbFactory = TestDbContextFactory.ForComponents();
        await using (var db = await dbFactory.CreateDbContextAsync())
        {
            db.JavinizerSettings.Add(new JavinizerSettings { BaseUrl = "http://j:1", ApiToken = "jav-stored" });
            db.QBittorrentSettings.Add(new QBittorrentSettings { BaseUrl = "http://q:1", ApiKey = "qb-stored" });
            db.JellyfinSettings.Add(new JellyfinSettings { BaseUrl = "http://f:1", ApiKey = "jf-stored" });
            await db.SaveChangesAsync();
        }
        Services.AddSingleton<IDbContextFactory<AppDbContext>>(dbFactory);
        Services.AddSingleton<IConnectionSettingsSaveService>(TestServices.ConnectionSettingsSaveService(dbFactory));
        Services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Javinizer:ApiToken"] = "jav-env",
            ["QBittorrent:ApiKey"] = "qb-env",
        }).Build());
        Services.AddSingleton(Substitute.For<IJavinizerClient>());
        Services.AddSingleton(Substitute.For<IQBittorrentClient>());
        Services.AddSingleton(Substitute.For<IJellyfinClient>());

        var markup = new[]
        {
            Render<JavinizerConnectionSection>().Markup,
            Render<QBittorrentConnectionSection>().Markup,
            Render<JellyfinConnectionSection>().Markup,
        };

        foreach (var secret in new[] { "jav-stored", "jav-env", "qb-stored", "qb-env", "jf-stored" })
            Assert.All(markup, m => Assert.DoesNotContain(secret, m));
    }
}
