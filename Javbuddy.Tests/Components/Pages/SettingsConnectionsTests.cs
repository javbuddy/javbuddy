using Bunit;
using Javbuddy.Components.Pages;
using Javbuddy.Services.Settings;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Javbuddy.Tests.Components.Pages;

public class SettingsConnectionsTests : InteractiveBunitContext
{
    private readonly IConnectionStatusService statuses = Substitute.For<IConnectionStatusService>();

    public SettingsConnectionsTests() => Services.AddSingleton(statuses);

    [Fact]
    public void UntilTheStatusesLoad_EachTileStandsWithSlots_NotNotConfigured()
    {
        var pending = new TaskCompletionSource<List<ConnectionStatus>>();
        statuses.GetStatusesAsync(Arg.Any<CancellationToken>()).Returns(pending.Task);

        var cut = Render<SettingsConnections>();

        Assert.Equal(6, cut.FindAll(".status-tile[aria-busy]").Count);
        Assert.Contains("Prowlarr", cut.Markup);
        Assert.DoesNotContain("Not configured", cut.Markup);
        Assert.DoesNotContain("Loading…", cut.Markup);

        pending.SetResult([new ConnectionStatus("prowlarr", true, false, "http://prowlarr:9696")]);

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".status-tile[aria-busy]")));
        Assert.Contains("http://prowlarr:9696", cut.Markup);
        Assert.Contains("Not configured", cut.Markup);
    }

    [Fact]
    public void ThePrerender_HandsOverTheStatuses()
    {
        Interactive = false;
        statuses.GetStatusesAsync(Arg.Any<CancellationToken>())
            .Returns([new ConnectionStatus("prowlarr", true, false, "http://prowlarr:9696")]);

        var cut = Render<SettingsConnections>();

        var status = Assert.Single(cut.Instance.PrerenderedStatuses!);
        Assert.Equal(("prowlarr", "http://prowlarr:9696"), (status.Key, status.Summary));
    }

    [Fact]
    public void TheHandedOverStatuses_RoundTripThroughJson()
    {
        List<ConnectionStatus> statuses = [new("jellyfin", true, false, "http://jellyfin:8096"), new("prowlarr", false, true, "Not configured")];

        var back = HandoverJson.RoundTrip(statuses);

        Assert.Equal(statuses, back);
    }
}
