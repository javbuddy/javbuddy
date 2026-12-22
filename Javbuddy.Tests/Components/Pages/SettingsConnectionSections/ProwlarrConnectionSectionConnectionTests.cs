using Bunit;
using Javbuddy.Components.Pages.SettingsConnectionSections;
using Javbuddy.Data;
using Javbuddy.Services.Prowlarr;
using Javbuddy.Services.Settings;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Javbuddy.Tests.Components.Pages.SettingsConnectionSections;

public class ProwlarrConnectionSectionConnectionTests : BunitContext
{
    private IProwlarrClient SetUpServices(IConfiguration? configuration = null)
    {
        var dbFactory = TestDbContextFactory.ForComponents();
        Services.AddSingleton<IDbContextFactory<AppDbContext>>(dbFactory);
        Services.AddSingleton<IConnectionSettingsSaveService>(TestServices.ConnectionSettingsSaveService(dbFactory));
        Services.AddSingleton(configuration ?? new ConfigurationBuilder().Build());

        var prowlarrClient = Substitute.For<IProwlarrClient>();
        Services.AddSingleton(prowlarrClient);
        return prowlarrClient;
    }

    [Fact]
    public void WhenConnectionSucceeds_RendersVersion()
    {
        var prowlarrClient = SetUpServices();
        prowlarrClient.TestConnectionAsync(Arg.Any<CancellationToken>())
            .Returns(new ProwlarrTestResult(true, "Connected successfully.", "1.24.3.4754"));

        var cut = Render<ProwlarrConnectionSection>();
        var testButton = cut.FindAll("button").First(b => b.TextContent.Trim() == "Test connection");
        testButton.Click();

        cut.WaitForAssertion(() =>
        {
            var alert = cut.Find(".alert-success");
            Assert.Contains("Connected successfully.", alert.TextContent);
            Assert.Contains("Server version:", alert.TextContent);
            Assert.Contains("1.24.3.4754", alert.TextContent);
        });
    }

    [Fact]
    public void WhenConnectionSucceeds_WithoutVersion_OnlyRendersSuccessMessage()
    {
        var prowlarrClient = SetUpServices();
        prowlarrClient.TestConnectionAsync(Arg.Any<CancellationToken>())
            .Returns(new ProwlarrTestResult(true, "Connected successfully."));

        var cut = Render<ProwlarrConnectionSection>();
        var testButton = cut.FindAll("button").First(b => b.TextContent.Trim() == "Test connection");
        testButton.Click();

        cut.WaitForAssertion(() =>
        {
            var alert = cut.Find(".alert-success");
            Assert.Contains("Connected successfully.", alert.TextContent);
            Assert.DoesNotContain("Server version:", alert.TextContent);
        });
    }

    [Fact]
    public void WhenConnectionFails_RendersDangerAlert_WithoutDetails()
    {
        var prowlarrClient = SetUpServices();
        prowlarrClient.TestConnectionAsync(Arg.Any<CancellationToken>())
            .Returns(new ProwlarrTestResult(false, "Reached the server, but the API key was rejected."));

        var cut = Render<ProwlarrConnectionSection>();
        var testButton = cut.FindAll("button").First(b => b.TextContent.Trim() == "Test connection");
        testButton.Click();

        cut.WaitForAssertion(() =>
        {
            var alert = cut.Find(".alert-danger");
            Assert.Contains("Reached the server, but the API key was rejected.", alert.TextContent);
            Assert.DoesNotContain("Server version:", cut.Markup);
        });
    }

    [Fact]
    public async Task WhenEnvConfigured_TestConnection_DoesNotPersistTheEnvValuesToTheDatabase()
    {
        var dbFactory = TestDbContextFactory.ForComponents();
        Services.AddSingleton<IDbContextFactory<AppDbContext>>(dbFactory);
        Services.AddSingleton<IConnectionSettingsSaveService>(TestServices.ConnectionSettingsSaveService(dbFactory));
        Services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Prowlarr:BaseUrl"] = "http://env:9696",
            ["Prowlarr:ApiKey"] = "env-secret",
        }).Build());
        var prowlarrClient = Substitute.For<IProwlarrClient>();
        prowlarrClient.TestConnectionAsync(Arg.Any<CancellationToken>()).Returns(new ProwlarrTestResult(true, "Connected successfully.", "1.0"));
        Services.AddSingleton(prowlarrClient);

        var cut = Render<ProwlarrConnectionSection>();
        cut.FindAll("button").First(b => b.TextContent.Trim() == "Test connection").Click();

        cut.WaitForAssertion(() => Assert.Contains("Connected successfully.", cut.Markup));
        // The editable external URL is saved first; the env-locked fields are not.
        await using var db = await dbFactory.CreateDbContextAsync();
        var row = await db.ProwlarrSettings.SingleOrDefaultAsync();
        Assert.Null(row?.BaseUrl);
        Assert.Null(row?.ApiKey);
    }

    [Fact]
    public async Task WhenOnlyTheApiKeyComesFromTheEnvironment_TheUrlIsSavedAndTheKeyIsNot()
    {
        var dbFactory = TestDbContextFactory.ForComponents();
        Services.AddSingleton<IDbContextFactory<AppDbContext>>(dbFactory);
        Services.AddSingleton<IConnectionSettingsSaveService>(TestServices.ConnectionSettingsSaveService(dbFactory));
        Services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Prowlarr:ApiKey"] = "env-secret",
        }).Build());
        Services.AddSingleton(Substitute.For<IProwlarrClient>());

        var cut = Render<ProwlarrConnectionSection>();
        var inputs = cut.FindAll("input.form-control");
        Assert.Equal([false, false, true], inputs.Select(i => i.HasAttribute("disabled")));
        Assert.DoesNotContain("env-secret", cut.Markup);
        cut.FindAll("input.form-control")[0].Change("http://prowlarr:9696");
        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Contains("Saved.", cut.Markup));
        await using var db = await dbFactory.CreateDbContextAsync();
        var row = await db.ProwlarrSettings.SingleAsync();
        Assert.Equal(("http://prowlarr:9696", null), (row.BaseUrl, row.ApiKey));
    }

    [Fact]
    public void WhenTheClientThrows_TestingIsCleared()
    {
        var prowlarrClient = SetUpServices();
        prowlarrClient.TestConnectionAsync(Arg.Any<CancellationToken>()).Returns<ProwlarrTestResult>(_ => throw new InvalidOperationException("boom"));

        var cut = Render<ProwlarrConnectionSection>();
        try { cut.FindAll("button").First(b => b.TextContent.Trim() == "Test connection").Click(); } catch (InvalidOperationException) { }

        Assert.DoesNotContain("Testing…", cut.Markup);
    }
}
