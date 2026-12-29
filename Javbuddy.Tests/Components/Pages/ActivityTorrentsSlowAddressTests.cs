using Bunit;
using Javbuddy.Components.Pages;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.Torrents;
using Javbuddy.Tests.TestSupport;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using NSubstitute;

namespace Javbuddy.Tests.Components.Pages;

/// <summary>Activity &gt; Torrents' search box while the addresses its searches ask for take long to come back (#725).</summary>
public sealed class ActivityTorrentsSlowAddressTests : BunitContext
{
    // The browser of someone on a slow connection: it answers what the page asked for only when the test lets it, in order.
    private sealed class SlowBrowser : NavigationManager
    {
        private readonly Queue<(string Address, TaskCompletionSource Answer)> asked = new();
        private string? address;

        public SlowBrowser() => Initialize("http://localhost/", "http://localhost/activity/torrents");

        public int Asked => asked.Count;

        protected override void NavigateToCore(string uri, NavigationOptions options) => address = uri;

        // The page asks for an answer after each search; nothing else it calls is about addresses.
        public async Task<TValue> CallAsync<TValue>(string identifier)
        {
            if (identifier == "Promise.resolve")
            {
                var answer = new TaskCompletionSource();
                asked.Enqueue((address!, answer));
                await answer.Task;
            }
            return default!;
        }

        public void Answer()
        {
            Report(asked.Peek().Address);
            asked.Dequeue().Answer.SetResult();
        }

        /// <summary>The address isn't reported, as when it is the one the page already has.</summary>
        public void AnswerWithoutAddress() => asked.Dequeue().Answer.SetResult();

        public void LoseConnection() => asked.Dequeue().Answer.SetException(new JSDisconnectedException("lost"));

        /// <summary>A link, or Back and Forward.</summary>
        public void Report(string address)
        {
            Uri = ToAbsoluteUri(address).ToString();
            NotifyLocationChanged(false);
        }
    }

    private sealed class SlowJSRuntime(SlowBrowser browser) : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => new(browser.CallAsync<TValue>(identifier));

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            new(browser.CallAsync<TValue>(identifier));
    }

    private readonly SlowBrowser browser = new();

    public ActivityTorrentsSlowAddressTests()
    {
        var takeover = Substitute.For<ITorrentTakeoverService>();
        takeover.ListAsync(Arg.Any<CancellationToken>()).Returns(new ClientTorrentList(true, null,
            [new(new QBittorrentTorrentDto { Hash = "a", Name = "A", Progress = 1, SavePath = "/dl" }, null, null, null)]));
        Services.AddSingleton(takeover);
        Services.AddSingleton(Substitute.For<IQBittorrentClient>());
        Services.AddSingleton(TestServices.TorrentChangeNotifier());
        Services.AddSingleton<NavigationManager>(browser);
        Services.AddSingleton<IJSRuntime>(new SlowJSRuntime(browser));
    }

    private static void AssertSearchBox(string text, IRenderedComponent<ActivityTorrents> cut) =>
        cut.WaitForAssertion(() => Assert.Equal(text, cut.Find(".activity-filter-search").GetAttribute("value") ?? ""));

    private async Task SearchAsync(IRenderedComponent<ActivityTorrents> cut, string text)
    {
        var before = browser.Asked;
        cut.TypeInto(".activity-filter-search", text);
        // Not WaitForAssertion, which only looks again after a render.
        var giveUp = DateTime.UtcNow.AddSeconds(30);
        while (await cut.InvokeAsync(() => browser.Asked) == before && DateTime.UtcNow < giveUp) await Task.Delay(20);
        Assert.Equal(before + 1, await cut.InvokeAsync(() => browser.Asked));
    }

    [Fact]
    public async Task SearchesWhoseAddressesComeInLate_DoNotOverwriteTheBox_AlsoWhenTheLastEqualsTheFirst()
    {
        var cut = Render<ActivityTorrents>();
        await SearchAsync(cut, "x");
        await SearchAsync(cut, "xy");
        await SearchAsync(cut, "x");

        for (var i = 0; i < 3; i++)
        {
            await cut.InvokeAsync(browser.Answer);
            Assert.Equal("x", cut.Find(".activity-filter-search").GetAttribute("value"));
        }

        await cut.InvokeAsync(() => browser.Report("/activity/torrents?q=linked"));
        AssertSearchBox("linked", cut);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASearchWhoseAddressNeverComesIn_DoesNotKeepTheBoxFromFollowingLaterOnes(bool connectionLost)
    {
        var cut = Render<ActivityTorrents>();
        await SearchAsync(cut, "x");
        await cut.InvokeAsync(browser.Answer);
        await SearchAsync(cut, "x");
        await cut.InvokeAsync(connectionLost ? browser.LoseConnection : browser.AnswerWithoutAddress);
        AssertSearchBox("x", cut);

        await cut.InvokeAsync(() => browser.Report("/activity/torrents?q=linked"));
        AssertSearchBox("linked", cut);

        await cut.InvokeAsync(() => browser.Report("/activity/torrents"));
        AssertSearchBox("", cut);
    }

    [Fact]
    public async Task BackOrALinkWhileSearchesAreOnTheirWay_LeavesTheBoxWithTheLastAddress()
    {
        var cut = Render<ActivityTorrents>();
        await SearchAsync(cut, "y");
        await SearchAsync(cut, "yz");

        // Before the searches reached the browser: they replace it.
        await cut.InvokeAsync(() => browser.Report("/activity/torrents?q=linked"));
        await cut.InvokeAsync(browser.Answer);
        await cut.InvokeAsync(browser.Answer);
        Assert.EndsWith("?q=yz", browser.Uri);
        AssertSearchBox("yz", cut);

        // After the last one, but before its answer is in.
        await SearchAsync(cut, "z");
        await cut.InvokeAsync(() => browser.Report("/activity/torrents?q=back"));
        await cut.InvokeAsync(browser.AnswerWithoutAddress);
        AssertSearchBox("back", cut);
    }
}
