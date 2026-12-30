using Bunit;
using Javbuddy.Components.Pages.SettingsConnectionSections;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Jellyfin;
using Javbuddy.Services.MediaServer;
using Javbuddy.Services.Settings;
using Javbuddy.Services.Trickplay;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Javbuddy.Tests.Components.Pages.SettingsConnectionSections;

public class JellyfinConnectionSectionConnectionTests : BunitContext
{
    private readonly TestDbContextFactory dbFactory = TestDbContextFactory.ForComponents();

    protected override void Dispose(bool disposing)
    {
        if (disposing) dbFactory.Dispose();
        base.Dispose(disposing);
    }

    private IJellyfinClient SetUpServices(IConfiguration? configuration = null)
    {
        Services.AddSingleton<IDbContextFactory<AppDbContext>>(dbFactory);
        Services.AddSingleton<IConnectionSettingsSaveService>(TestServices.ConnectionSettingsSaveService(dbFactory));
        var trickplaySettings = Substitute.For<ITrickplaySettingsService>();
        trickplaySettings.GetEffectiveAsync(Arg.Any<CancellationToken>()).Returns(new TrickplaySettings());
        Services.AddSingleton(trickplaySettings);
        Services.AddSingleton(configuration ?? TestConfig.Empty);

        Services.AddSingleton<IJellyfinLinkService>(TestServices.JellyfinLinkService(dbFactory));
        var jellyfinClient = Substitute.For<IJellyfinClient>();
        Services.AddSingleton(jellyfinClient);
        return jellyfinClient;
    }

    [Fact]
    public void WhenConnectionSucceeds_RendersVersionAndServerId()
    {
        var jellyfinClient = SetUpServices();
        jellyfinClient.TestConnectionAsync(Arg.Any<CancellationToken>())
            .Returns(new MediaServerTestResult(true, "Connected successfully.", "10.9.7", "server-abc-123"));

        var cut = Render<JellyfinConnectionSection>();
        var testButton = cut.FindAll("button").First(b => b.TextContent.Trim() == "Test connection");
        testButton.Click();

        cut.WaitForAssertion(() =>
        {
            var alert = cut.Find(".alert-success");
            Assert.Contains("Connected successfully.", alert.TextContent);
            Assert.Contains("Server version:", alert.TextContent);
            Assert.Contains("10.9.7", alert.TextContent);
            Assert.Contains("Server ID:", alert.TextContent);
            Assert.Contains("server-abc-123", alert.TextContent);
        });
    }

    [Fact]
    public void WhenConnectionSucceeds_WithoutVersionOrServerId_OnlyRendersSuccessMessage()
    {
        var jellyfinClient = SetUpServices();
        jellyfinClient.TestConnectionAsync(Arg.Any<CancellationToken>())
            .Returns(new MediaServerTestResult(true, "Connected successfully."));

        var cut = Render<JellyfinConnectionSection>();
        var testButton = cut.FindAll("button").First(b => b.TextContent.Trim() == "Test connection");
        testButton.Click();

        cut.WaitForAssertion(() =>
        {
            var alert = cut.Find(".alert-success");
            Assert.Contains("Connected successfully.", alert.TextContent);
            Assert.DoesNotContain("Server version:", alert.TextContent);
            Assert.DoesNotContain("Server ID:", alert.TextContent);
        });
    }

    [Fact]
    public void WhenConnectionFails_RendersDangerAlert_WithoutDetails()
    {
        var jellyfinClient = SetUpServices();
        jellyfinClient.TestConnectionAsync(Arg.Any<CancellationToken>())
            .Returns(new MediaServerTestResult(false, "Reached the server, but the API key was rejected."));

        var cut = Render<JellyfinConnectionSection>();
        var testButton = cut.FindAll("button").First(b => b.TextContent.Trim() == "Test connection");
        testButton.Click();

        cut.WaitForAssertion(() =>
        {
            var alert = cut.Find(".alert-danger");
            Assert.Contains("Reached the server, but the API key was rejected.", alert.TextContent);
            Assert.DoesNotContain("Server version:", cut.Markup);
            Assert.DoesNotContain("Server ID:", cut.Markup);
        });
    }

    [Fact]
    public void EnableCheckbox_WithNoEnvironmentOverride_IsEditable()
    {
        SetUpServices();

        var cut = Render<JellyfinConnectionSection>();

        cut.WaitForAssertion(() => Assert.False(cut.Find("#jellyfin-enabled").HasAttribute("disabled")));
    }

    [Fact]
    public void WhenTheConnectionComesFromEnvironment_OnlyThoseFieldsAreLocked()
    {
        // Each environment variable locks its own field; Enabled and the external URL stay editable and saveable.
        SetUpServices(TestConfig.Of(
            ("Jellyfin:BaseUrl", "http://jellyfin:8096"),
            ("Jellyfin:ApiKey", "key")));

        var cut = Render<JellyfinConnectionSection>();

        cut.WaitForAssertion(() =>
        {
            Assert.False(cut.Find("#jellyfin-enabled").HasAttribute("disabled"));
            var inputs = cut.FindAll("input.form-control");
            Assert.Equal([true, false, true], inputs.Select(i => i.HasAttribute("disabled")));
            Assert.False(cut.FindAll("button").First(b => b.TextContent.Trim() == "Save").HasAttribute("disabled"));
            Assert.Contains("Jellyfin__BaseUrl", cut.Find(".alert-info").TextContent);
            Assert.Contains("Jellyfin__ApiKey", cut.Find(".alert-info").TextContent);
        });
    }

    [Fact]
    public void EnableCheckbox_WhenSetByEnvironment_IsReadOnly()
    {
        SetUpServices(TestConfig.Of(("Jellyfin:Enabled", "off")));

        var cut = Render<JellyfinConnectionSection>();

        cut.WaitForAssertion(() =>
        {
            Assert.True(cut.Find("#jellyfin-enabled").HasAttribute("disabled"));
            Assert.All(cut.FindAll("input.form-control"), i => Assert.False(i.HasAttribute("disabled")));
        });
    }
}
