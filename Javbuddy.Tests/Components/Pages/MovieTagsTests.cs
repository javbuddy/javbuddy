using Bunit;
using Javbuddy.Components.Pages;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Monitoring;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Nfo;
using Javbuddy.Services.Tags;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace Javbuddy.Tests.Components.Pages;

public class MovieTagsTests : BunitContext
{
    private static TagLibraryPassLauncher NewPassLauncher() =>
        new(new BackgroundJobRunner(new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(), Substitute.For<ILogger<BackgroundJobRunner>>()),
            new TaskActivityTracker(new ScheduledTaskChangeNotifier(), TimeProvider.System));

    [Fact]
    public void UntilTheTagsLoad_TheCountsAndListAreSlots_NotZeroOrNoTagsFound()
    {
        var pending = new TaskCompletionSource<IReadOnlyList<TagListItem>>();
        var tagService = Substitute.For<ITagService>();
        tagService.GetTagsAsync(Arg.Any<string?>(), Arg.Any<TagSortOrder>(), Arg.Any<CancellationToken>()).Returns(pending.Task);
        Services.AddSingleton(tagService);
        Services.AddSingleton(Substitute.For<ITagRuleService>());
        Services.AddSingleton(NewPassLauncher());
        Services.AddSingleton(Substitute.For<IActorTagService>());
        Services.AddSingleton(new MovieFilterNavigationState());

        var cut = Render<MovieTags>();

        Assert.All(cut.FindAll(".tags-rail-count"), count => Assert.NotNull(count.QuerySelector(".skeleton")));
        Assert.NotNull(cut.Find(".tags-panel-header .skeleton"));
        Assert.NotEmpty(cut.FindAll(".tags-panel [aria-busy] .skeleton"));
        Assert.DoesNotContain("No tags found.", cut.Markup);
        Assert.DoesNotContain("Loading…", cut.Markup);

        pending.SetResult([]);

        cut.WaitForAssertion(() => Assert.Contains("No tags found.", cut.Markup));
        Assert.Equal("0", cut.FindAll(".tags-rail-count")[0].TextContent);
        Assert.Empty(cut.FindAll(".skeleton"));
    }

    [Fact]
    public async Task DeletingATagWithSubtags_ShowsAnErrorInsteadOfThrowing()
    {
        using var factory = TestDbContextFactory.ForComponents();
        var tagService = new TagService(factory, Substitute.For<INfoSyncService>());
        var parent = await tagService.CreateTagAsync("Cosplay");
        await tagService.CreateTagAsync("ram", parent.Tag!.Id);
        Services.AddSingleton<ITagService>(tagService);
        Services.AddSingleton(Substitute.For<ITagRuleService>());
        Services.AddSingleton(NewPassLauncher());
        Services.AddSingleton(Substitute.For<IActorTagService>());
        Services.AddSingleton(new MovieFilterNavigationState());

        var cut = Render<MovieTags>();
        cut.WaitForState(() => cut.Markup.Contains("Select Cosplay"));
        cut.FindAll("tr").First(r => r.QuerySelector("input[aria-label='Select Cosplay']") is not null)
            .QuerySelector("button[title='Delete']")!.Click();
        cut.Find("button.btn-danger").Click();

        Assert.Contains("subtags", cut.Find(".alert-danger").TextContent);
        Assert.NotNull(await tagService.GetByIdAsync(parent.Tag.Id));
    }

    [Fact]
    public void TypingInTheSearchBox_ReloadsTheTagsOnceForTheFinalText()
    {
        var tagService = Substitute.For<ITagService>();
        tagService.GetTagsAsync(Arg.Any<string?>(), Arg.Any<TagSortOrder>(), Arg.Any<CancellationToken>()).Returns([]);
        Services.AddSingleton(tagService);
        Services.AddSingleton(Substitute.For<ITagRuleService>());
        Services.AddSingleton(NewPassLauncher());
        Services.AddSingleton(Substitute.For<IActorTagService>());
        Services.AddSingleton(new MovieFilterNavigationState());
        var cut = Render<MovieTags>();
        var input = cut.WaitForElement("input[placeholder='Search tags…']");
        tagService.ClearReceivedCalls();

        input.Input("c");
        input.Input("co");
        input.Input("cos");

        cut.WaitForAssertion(() => tagService.Received(1).GetTagsAsync("cos", Arg.Any<TagSortOrder>(), Arg.Any<CancellationToken>()));
        tagService.DidNotReceive().GetTagsAsync("c", Arg.Any<TagSortOrder>(), Arg.Any<CancellationToken>());
        tagService.DidNotReceive().GetTagsAsync("co", Arg.Any<TagSortOrder>(), Arg.Any<CancellationToken>());
    }
}
