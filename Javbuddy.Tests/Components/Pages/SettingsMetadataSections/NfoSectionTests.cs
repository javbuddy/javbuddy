using AngleSharp.Html.Dom;
using Bunit;
using Javbuddy.Components.Pages.SettingsMetadataSections;
using Javbuddy.Models;
using Javbuddy.Services.Nfo;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;

namespace Javbuddy.Tests.Components.Pages.SettingsMetadataSections;

public class NfoSectionTests : BunitContext
{
    private readonly TestDbContextFactory dbFactory = TestDbContextFactory.ForComponents();

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) dbFactory.Dispose();
    }

    private NfoSettingsService UseSettings(string? env = null)
    {
        var service = new NfoSettingsService(dbFactory, TestConfig.Of(("Nfo:AutoResolveDrift", env)));
        Services.AddSingleton<INfoSettingsService>(service);
        return service;
    }

    private static string? Checked(IRenderedComponent<NfoSection> cut) =>
        cut.FindAll("input[type=radio]").Cast<IHtmlInputElement>().Single(r => r.IsChecked).Id;

    [Fact]
    public async Task StartsOnNever_AndSavesThePickedOption()
    {
        var service = UseSettings();
        var cut = Render<NfoSection>();
        Assert.Equal("nfo-auto-resolve-never", Checked(cut));

        cut.Find("#nfo-auto-resolve-import").Change("on");
        cut.Find("form").Submit();

        Assert.Equal(NfoAutoResolveMode.OnImport, (await service.GetEffectiveAsync()).AutoResolveDrift);
        Assert.Equal("nfo-auto-resolve-import", Checked(cut));
        Assert.Contains("Saved.", cut.Markup);
    }

    [Fact]
    public void WhenSetByItsEnvironmentVariable_ShowsThatValue_ReadOnly()
    {
        UseSettings("Always");

        var cut = Render<NfoSection>();

        Assert.Equal("nfo-auto-resolve-always", Checked(cut));
        Assert.True(cut.Find("fieldset").HasAttribute("disabled"));
        Assert.True(cut.Find("button[type=submit]").HasAttribute("disabled"));
        Assert.Contains("Nfo__AutoResolveDrift", cut.Markup);
    }
}
