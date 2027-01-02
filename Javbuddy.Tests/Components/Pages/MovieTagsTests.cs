using System.Text.RegularExpressions;
using AngleSharp.Dom;
using Bunit;
using Javbuddy.Components.Pages;
using Javbuddy.Components.Pages.MovieTagsSections;
using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Monitoring;
using Javbuddy.Services.Nfo;
using Javbuddy.Services.Tags;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace Javbuddy.Tests.Components.Pages;

public class MovieTagsTests : InteractiveBunitContext
{
    public MovieTagsTests() => Services.AddSingleton(TimeProvider.System);

    private static TagLibraryPassLauncher NewPassLauncher() =>
        new(TestServices.BackgroundJobRunner(new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(), Substitute.For<ILogger<BackgroundJobRunner>>()),
            new TaskActivityTracker(TestServices.ScheduledTaskChangeNotifier(), TimeProvider.System));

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
        Services.AddSingleton(TestServices.MovieFilterNavigationState());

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
        var tagService = TestServices.TagService(factory, Substitute.For<INfoSyncService>());
        var parent = await tagService.CreateTagAsync("Cosplay");
        await tagService.CreateTagAsync("ram", parent.Tag!.Id);
        Services.AddSingleton<ITagService>(tagService);
        Services.AddSingleton(Substitute.For<ITagRuleService>());
        Services.AddSingleton(NewPassLauncher());
        Services.AddSingleton(Substitute.For<IActorTagService>());
        Services.AddSingleton(TestServices.MovieFilterNavigationState());

        var cut = Render<MovieTags>();
        cut.WaitForState(() => cut.Markup.Contains("Select Cosplay"));
        cut.FindAll("tr").First(r => r.QuerySelector("input[aria-label='Select Cosplay']") is not null)
            .QuerySelector("button[title='Delete']")!.Click();
        cut.WaitForElement("button.btn-danger").Click();

        // The delete waits for the process-wide tag catalog lock, which a test running alongside may hold.
        cut.WaitForAssertion(() => Assert.Contains("subtags", cut.Find(".alert-danger").TextContent));
        Assert.NotNull(await tagService.GetByIdAsync(parent.Tag.Id));
    }

    // The status line is outside the panel whose button was clicked, so the page has to render again by itself.
    [Fact]
    public void ADeleteThatFailsAfterAWait_StillShowsItsErrorOnThePage()
    {
        var deleting = new TaskCompletionSource<TagOperationResult>();
        var tagService = RegisterServices([Item(1, "Solo")]);
        tagService.DeleteAsync(1, Arg.Any<CancellationToken>()).Returns(deleting.Task);
        var cut = Render<MovieTags>();
        cut.WaitForElement("tbody tr");
        RowButton(cut, "Solo", "Delete").Click();
        cut.WaitForElement("tbody .btn-danger").Click();
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("tbody .btn-danger")));
        Assert.Empty(cut.FindAll(".alert"));

        deleting.SetResult(TagOperationResult.Fail("It has subtags."));

        cut.WaitForAssertion(() => Assert.Equal("It has subtags.", cut.Find(".alert-danger").TextContent));
    }

    private static readonly DateTime Day = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static TagListItem Item(int id, string name, int movies = 0, bool review = false, string? parent = null) =>
        new(id, name, movies, review, Day.AddDays(id), parent is null ? null : 99, parent);

    private ITagService RegisterServices(IReadOnlyList<TagListItem> catalog, ITagRuleService? ruleService = null)
    {
        var tagService = Substitute.For<ITagService>();
        tagService.GetTagsAsync(Arg.Any<string?>(), Arg.Any<TagSortOrder>(), Arg.Any<CancellationToken>()).Returns(catalog);
        var rules = ruleService ?? Substitute.For<ITagRuleService>();
        rules.GetReplacementRulesAsync(Arg.Any<CancellationToken>()).Returns([]);
        rules.GetIgnoredTagsAsync(Arg.Any<CancellationToken>()).Returns([]);
        var actorTags = Substitute.For<IActorTagService>();
        actorTags.GetCountedActorTagsAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns([]);
        Services.AddSingleton(tagService);
        Services.AddSingleton(rules);
        Services.AddSingleton(NewPassLauncher());
        Services.AddSingleton(actorTags);
        Services.AddSingleton(TestServices.MovieFilterNavigationState());
        return tagService;
    }

    private static string RuleTargetLabel(IRenderedComponent<MovieTags> cut) =>
        Regex.Replace(cut.Find(".tags-rule-target").ParentElement!.QuerySelector("label")!.TextContent, @"\s+", " ");

    private static IEnumerable<string> RowNames(IRenderedComponent<MovieTags> cut) =>
        cut.FindAll("tbody tr input[type=checkbox]").Select(c => c.GetAttribute("aria-label")!.Substring("Select ".Length));

    [Fact]
    public void TheSearchAndSortControls_HaveAccessibleNames()
    {
        RegisterServices([Item(1, "Solo")]);

        var cut = Render<MovieTags>();
        cut.WaitForElement("tbody tr");

        Assert.Equal("Search tags", cut.Find("input[placeholder='Search tags…']").GetAttribute("aria-label"));
        Assert.Equal("Sort tags", cut.Find("select.form-select").GetAttribute("aria-label"));

        cut.FindAll(".tags-rail-item").Single(b => b.TextContent.Contains("Actor Tags")).Click();

        cut.WaitForAssertion(() => Assert.Equal("Search actor tags", cut.Find("input[placeholder='Search tags…']").GetAttribute("aria-label")));
        Assert.Equal("Sort actor tags", cut.Find("select.form-select").GetAttribute("aria-label"));
    }

    [Fact]
    public async Task ActorTags_ShowHowManyMoviesHaveThem_AndSortByIt()
    {
        using var factory = TestDbContextFactory.ForComponents();
        var movie = await factory.AddAsync(new Movie { Code = "TAGS-1" });
        var actor = await factory.AddAsync(new Actor { FirstName = "Mei" });
        await factory.AddAsync(new MovieActor { MovieId = movie.Id, ActorId = actor.Id });
        await factory.AddAsync(new Tag { Name = "Blonde", IsActorTag = true });
        var tattoo = await factory.AddAsync(new Tag { Name = "Tattoo", IsActorTag = true });
        await factory.AddAsync(new MovieActorTag { MovieId = movie.Id, ActorId = actor.Id, TagId = tattoo.Id });
        JSInterop.AllowModalShell();
        RegisterServices([]);
        Services.AddSingleton<IActorTagService>(TestServices.ActorTagService(factory));
        var cut = Render<MovieTags>();
        cut.FindAll(".tags-rail-item").Single(b => b.TextContent.Contains("Actor Tags")).Click();

        string Rows() => string.Join(", ", cut.FindAll("tbody tr").Select(r => $"{r.QuerySelector("td span")!.TextContent} {r.QuerySelector("td .rounded-pill")!.TextContent}"));

        cut.WaitForAssertion(() => Assert.Equal("Blonde 0, Tattoo 1", Rows()));
        cut.Find("select[aria-label='Sort actor tags']").Change(TagSortOrder.UsageDesc.ToString());
        cut.WaitForAssertion(() => Assert.Equal("Tattoo 1, Blonde 0", Rows()));

        // The parents to pick from in the create dialog have the same count.
        cut.FindAll("button").Single(b => b.TextContent == "Create Tag").Click();
        cut.WaitForElement("#new-tag-parent").Input("tatt");
        cut.WaitForAssertion(() => Assert.Equal("1 movie", cut.Find(".tag-parent-suggestion-item .text-muted").TextContent));
    }

    [Fact]
    public void TheCatalogIsLoadedOnce_NotOncePerList()
    {
        var tagService = RegisterServices([Item(1, "Solo"), Item(2, "Cosplay")]);

        var cut = Render<MovieTags>();
        cut.WaitForElement("tbody tr");

        tagService.Received(1).GetTagsAsync(Arg.Any<string?>(), Arg.Any<TagSortOrder>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void TypingInTheSearchBox_FiltersTheLoadedTagsWithoutQueryingAgain()
    {
        var tagService = RegisterServices([Item(1, "Solo"), Item(2, "Cosplay"), Item(3, "ram", parent: "Cosplay")]);
        var cut = Render<MovieTags>();
        cut.WaitForElement("input[placeholder='Search tags…']");
        tagService.ClearReceivedCalls();

        cut.TypeInto("input[placeholder='Search tags…']", "cos");

        cut.WaitForAssertion(() => Assert.Equal(["Cosplay", "ram"], RowNames(cut)));
        cut.TypeInto("input[placeholder='Search tags…']", "zzz");
        cut.WaitForAssertion(() => Assert.Contains("No tags found.", cut.Markup));
        tagService.DidNotReceiveWithAnyArgs().GetTagsAsync();
    }

    [Fact]
    public void ChangingTheSort_ReordersTheLoadedTagsWithoutQueryingAgain()
    {
        var tagService = RegisterServices([Item(1, "A", movies: 1), Item(2, "B", movies: 9), Item(3, "C", movies: 5)]);
        var cut = Render<MovieTags>();
        cut.WaitForElement("tbody tr");
        Assert.Equal(["A", "B", "C"], RowNames(cut));
        tagService.ClearReceivedCalls();

        cut.Find("select.form-select").Change(TagSortOrder.UsageDesc.ToString());

        cut.WaitForAssertion(() => Assert.Equal(["B", "C", "A"], RowNames(cut)));
        tagService.DidNotReceiveWithAnyArgs().GetTagsAsync();
    }

    [Fact]
    public void TheNeedsReviewRailItem_ShowsOnlyTagsAwaitingReview()
    {
        RegisterServices([Item(1, "Solo"), Item(2, "Discovered", review: true)]);
        var cut = Render<MovieTags>();
        cut.WaitForElement("tbody tr");

        cut.FindAll(".tags-rail-item").First(b => b.TextContent.Contains("Needs Review")).Click();

        cut.WaitForAssertion(() => Assert.Equal(["Discovered"], RowNames(cut)));
    }

    [Fact]
    // bUnit gives Virtualize a default viewport (about 130 rows here), so this only pins that it is windowed.
    public void ALargeCatalog_RendersOnlyAWindowOfRows()
    {
        RegisterServices([.. Enumerable.Range(1, 600).Select(i => Item(i, $"Tag {i:D4}"))]);

        var cut = Render<MovieTags>();
        cut.WaitForElement("tbody tr");

        var rendered = cut.FindAll("tbody tr input[type=checkbox]").Count;
        Assert.True(rendered is >= 1 and < 300, $"rendered {rendered} rows");
        Assert.Contains("600 tags total", cut.Markup);
        Assert.Equal("600", cut.FindAll(".tags-rail-count")[0].TextContent);
    }

    [Fact]
    public void TheRowActions_ReferenceOneSharedIconSet_InsteadOfInliningEachIcon()
    {
        RegisterServices([Item(1, "Solo", review: true), Item(2, "Cosplay")]);

        var cut = Render<MovieTags>();
        cut.WaitForElement("tbody tr");

        Assert.Empty(cut.FindAll("tbody path"));
        var used = cut.FindAll("tbody button svg use").Select(u => u.GetAttribute("href")!).Distinct().ToList();
        Assert.NotEmpty(used);
        foreach (var href in used)
        {
            Assert.Single(cut.FindAll($"symbol[id='{href.TrimStart('#')}']"));
        }
    }

    [Fact]
    public void TheRulesTargetPicker_IsTheTagSearch_NotAListOfEveryTagName()
    {
        var rules = Substitute.For<ITagRuleService>();
        rules.AddReplacementRuleAsync(Arg.Any<string>(), Arg.Any<TagMatchMode>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(TagOperationResult.Ok(new Tag { Id = 1, Name = "x" }));
        var tagService = RegisterServices([Item(1, "Solo"), Item(2, "Cosplay")], rules);
        var cut = Render<MovieTags>();
        cut.WaitForElement("tbody tr");
        cut.FindAll(".tags-rail-item").First(b => b.TextContent.Contains("Replacement Rules")).Click();

        Assert.Empty(cut.FindAll("datalist"));
        cut.Find("input[placeholder='e.g. Solowork']").Input("Solowork");
        cut.Find(".tag-search-input").Input("sol");
        cut.WaitForElement(".tag-search-candidate");
        cut.FindAll(".tag-search-candidate").First(c => c.TextContent.Contains("Solo")).Click();
        // Picking a candidate and clicking Add Rule can each finish after the call returns, so wait
        // for their effects rather than checking at once.
        cut.WaitForAssertion(() => Assert.Contains("Target tag: Solo", RuleTargetLabel(cut)));
        cut.FindAll("button").First(b => b.TextContent.Trim() == "Add Rule").Click();

        cut.WaitForAssertion(() =>
            rules.Received(1).AddReplacementRuleAsync("Solowork", TagMatchMode.CaseInsensitive, 1, Arg.Any<CancellationToken>()));
    }

    [Fact]
    // As with the datalist it replaced, a tag still awaiting review can be a rule's target.
    public void TheRulesTargetPicker_OffersTagsAwaitingReview()
    {
        var rules = Substitute.For<ITagRuleService>();
        rules.AddReplacementRuleAsync(Arg.Any<string>(), Arg.Any<TagMatchMode>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(TagOperationResult.Ok(new Tag { Id = 2, Name = "x" }));
        RegisterServices([Item(1, "Solo"), Item(2, "Solowork", review: true)], rules);
        var cut = Render<MovieTags>();
        cut.WaitForElement("tbody tr");
        cut.FindAll(".tags-rail-item").First(b => b.TextContent.Contains("Replacement Rules")).Click();

        cut.Find("input[placeholder='e.g. Solowork']").Input("Solo work");
        cut.Find(".tag-search-input").Input("solow");
        cut.WaitForElement(".tag-search-candidate");
        cut.FindAll(".tag-search-candidate").First(c => c.TextContent.Trim() == "Solowork").Click();
        cut.WaitForAssertion(() => Assert.Contains("Target tag: Solowork", RuleTargetLabel(cut)));
        cut.FindAll("button").First(b => b.TextContent.Trim() == "Add Rule").Click();

        cut.WaitForAssertion(() =>
            rules.Received(1).AddReplacementRuleAsync("Solo work", TagMatchMode.CaseInsensitive, 2, Arg.Any<CancellationToken>()));
    }

    [Fact]
    public void AddingARuleWithoutPickingATarget_ShowsAnErrorAndAddsNothing()
    {
        var rules = Substitute.For<ITagRuleService>();
        RegisterServices([Item(1, "Solo")], rules);
        var cut = Render<MovieTags>();
        cut.WaitForElement("tbody tr");
        cut.FindAll(".tags-rail-item").First(b => b.TextContent.Contains("Replacement Rules")).Click();

        cut.FindAll("button").First(b => b.TextContent.Trim() == "Add Rule").Click();

        cut.WaitForAssertion(() => Assert.Contains("pick it from the results", cut.Find(".alert-danger").TextContent));
        rules.DidNotReceiveWithAnyArgs().AddReplacementRuleAsync(default!, default, default);
    }

    private static IElement RowButton(IRenderedComponent<MovieTags> cut, string tag, string title) =>
        cut.FindAll("tbody tr").First(r => r.QuerySelector($"input[aria-label='Select {tag}']") is not null)
            .QuerySelector($"button[title='{title}']")!;

    private static void SwitchRail(IRenderedComponent<MovieTags> cut, string item) =>
        cut.FindAll(".tags-rail-item").Single(b => b.TextContent.Contains(item)).Click();

    [Theory]
    [InlineData("Approve")]
    [InlineData("Ignore")]
    [InlineData("Delete")]
    [InlineData("Rename")]
    public void ChangingATag_ReadsTheCatalogOnce_AndUpdatesTheRailAndTheTable(string action)
    {
        var tagService = RegisterServices([Item(1, "Solo", review: true), Item(2, "Cosplay")]);
        tagService.ApproveAsync(1, Arg.Any<CancellationToken>()).Returns(TagOperationResult.Ok(new Tag { Id = 1, Name = "Solo" }));
        tagService.IgnoreAsync(1, Arg.Any<CancellationToken>()).Returns(TagOperationResult.Ok(new Tag { Id = 1, Name = "Solo" }));
        tagService.DeleteAsync(1, Arg.Any<CancellationToken>()).Returns(TagOperationResult.Ok(new Tag { Id = 1, Name = "Solo" }));
        tagService.RenameAsync(1, Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(TagOperationResult.Ok(new Tag { Id = 1, Name = "Solo" }));
        var cut = Render<MovieTags>();
        cut.WaitForElement("tbody tr");
        tagService.ClearReceivedCalls();
        tagService.GetTagsAsync(Arg.Any<string?>(), Arg.Any<TagSortOrder>(), Arg.Any<CancellationToken>()).Returns([Item(2, "Cosplay")]);

        RowButton(cut, "Solo", action).Click();
        if (action == "Rename") cut.FindAll("tbody button").First(b => b.TextContent == "Save").Click();
        else if (action != "Approve") cut.Find("tbody .btn-danger").Click();

        cut.WaitForAssertion(() =>
        {
            Assert.Equal(["Cosplay"], RowNames(cut));
            Assert.Equal("1", cut.FindAll(".tags-rail-count")[0].TextContent);
            Assert.NotNull(cut.Find(".alert-success"));
        });
        tagService.Received(1).GetTagsAsync(Arg.Any<string?>(), Arg.Any<TagSortOrder>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void CreatingAnIgnoredTag_SaysThatTheIgnoreIsLifted_AndUpdatesTheRail()
    {
        var rules = Substitute.For<ITagRuleService>();
        var tagService = RegisterServices([Item(1, "Solo")], rules);
        rules.GetIgnoredTagsAsync(Arg.Any<CancellationToken>()).Returns([new IgnoredTagItem(1, "Cosplay", TagMatchMode.CaseInsensitive, Day)]);
        JSInterop.AllowModalShell();
        tagService.CreateTagAsync("Cosplay", Arg.Any<CancellationToken>())
            .Returns(TagOperationResult.Ok(new Tag { Id = 2, Name = "Cosplay" }) with { IgnoreLifted = true, Warning = "Metadata won't add this tag: a rule." });
        var cut = Render<MovieTags>();
        cut.WaitForElement("tbody tr");
        string IgnoredCount() => cut.FindAll(".tags-rail-item").Single(b => b.TextContent.Contains("Ignored")).QuerySelector(".tags-rail-count")!.TextContent;
        Assert.Equal("1", IgnoredCount());

        cut.FindAll("button").First(b => b.TextContent.Trim() == "Create Tag").Click();
        cut.Find("#new-tag-name").Input("Cosplay");
        rules.GetIgnoredTagsAsync(Arg.Any<CancellationToken>()).Returns([]);
        cut.FindAll("button").Last(b => b.TextContent.Trim() == "Create").Click();

        cut.WaitForAssertion(() =>
        {
            Assert.Equal("Tag \"Cosplay\" created. Its name was on the ignore list and has been taken off it. Metadata won't add this tag: a rule.", cut.Find(".alert-success").TextContent);
            Assert.Equal("0", IgnoredCount());
        });
    }

    [Fact]
    public void SwitchingPanels_KeepsWhatWasTypedInThem_ButClearsTheSelection()
    {
        RegisterServices([Item(1, "Solo"), Item(2, "Cosplay")]);
        var cut = Render<MovieTags>();
        cut.WaitForElement("tbody tr");
        cut.Find("input[aria-label='Search tags']").Input("cos");
        cut.Find("input[aria-label='Select Cosplay']").Change(true);
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".tags-bulk-bar")));

        SwitchRail(cut, "Replacement Rules");
        cut.Find("input[placeholder='e.g. Solowork']").Input("half a rule");
        SwitchRail(cut, "Ignored Tags");
        cut.Find("input[placeholder='e.g. Sample']").Input("half a value");
        SwitchRail(cut, "All Tags");

        cut.WaitForAssertion(() => Assert.Equal("cos", cut.Find("input[aria-label='Search tags']").GetAttribute("value")));
        Assert.Equal(["Cosplay"], RowNames(cut));
        Assert.Empty(cut.FindAll(".tags-bulk-bar"));
        SwitchRail(cut, "Replacement Rules");
        cut.WaitForAssertion(() => Assert.Equal("half a rule", cut.Find("input[placeholder='e.g. Solowork']").GetAttribute("value")));
        SwitchRail(cut, "Ignored Tags");
        cut.WaitForAssertion(() => Assert.Equal("half a value", cut.Find("input[placeholder='e.g. Sample']").GetAttribute("value")));
    }

    [Fact]
    public void WhileAnIgnoredTagIsBeingAdded_TheButtonsAreDisabled_AndAFailureShowsInTheStatusLine()
    {
        var adding = new TaskCompletionSource<OperationResult>();
        var rules = Substitute.For<ITagRuleService>();
        rules.AddIgnoredTagAsync(Arg.Any<string>(), Arg.Any<TagMatchMode>(), Arg.Any<CancellationToken>()).Returns(adding.Task);
        RegisterServices([Item(1, "Solo")], rules);
        var cut = Render<MovieTags>();
        cut.WaitForElement("tbody tr");
        SwitchRail(cut, "Ignored Tags");

        cut.FindAll("button").First(b => b.TextContent.Trim() == "Add").Click();

        cut.WaitForAssertion(() => Assert.True(cut.FindAll("button").First(b => b.TextContent.Trim() == "Add").HasAttribute("disabled")));
        adding.SetException(new InvalidOperationException("database is locked"));
        cut.WaitForAssertion(() => Assert.Contains("database is locked", cut.Find(".alert-danger").TextContent));
        Assert.False(cut.FindAll("button").First(b => b.TextContent.Trim() == "Add").HasAttribute("disabled"));
    }

    /// <summary>Somebody else, over the API perhaps, removed it first: the list just loads without it.</summary>
    [Theory]
    [InlineData("Replacement Rules")]
    [InlineData("Ignored Tags")]
    public void DeletingARuleThatIsGoneAlready_IsNoError(string panel)
    {
        var rules = Substitute.For<ITagRuleService>();
        RegisterServices([Item(1, "Solo")], rules);
        rules.GetReplacementRulesAsync(Arg.Any<CancellationToken>()).Returns([new TagReplacementRuleItem(4, "Solowork", TagMatchMode.Exact, 1, "Solo", Day)]);
        rules.GetIgnoredTagsAsync(Arg.Any<CancellationToken>()).Returns([new IgnoredTagItem(4, "Sample", TagMatchMode.Exact, Day)]);
        rules.DeleteReplacementRuleAsync(4, Arg.Any<CancellationToken>()).Returns((TagRuleRow?)null);
        rules.RemoveIgnoredTagAsync(4, Arg.Any<CancellationToken>()).Returns((TagRuleRow?)null);
        var cut = Render<MovieTags>();
        cut.WaitForElement("tbody tr");
        SwitchRail(cut, panel);

        var delete = cut.WaitForElement(".tags-panel tbody button");
        rules.GetReplacementRulesAsync(Arg.Any<CancellationToken>()).Returns([]);
        rules.GetIgnoredTagsAsync(Arg.Any<CancellationToken>()).Returns([]);
        delete.Click();

        cut.WaitForAssertion(() => Assert.Contains("yet.", cut.Find(".tags-panel p.text-muted").TextContent));
        Assert.Empty(cut.FindAll(".alert"));
    }

    [Fact]
    public void WithNoRulesOrIgnoredTags_ThePanelsSaySo()
    {
        RegisterServices([Item(1, "Solo")]);
        var cut = Render<MovieTags>();
        cut.WaitForElement("tbody tr");

        SwitchRail(cut, "Replacement Rules");
        cut.WaitForAssertion(() => Assert.Equal("No replacement rules yet.", cut.Find(".tags-panel p.text-muted").TextContent));
        SwitchRail(cut, "Ignored Tags");
        cut.WaitForAssertion(() => Assert.Equal("No ignored tags yet.", cut.Find(".tags-panel p.text-muted").TextContent));
    }

    [Fact]
    public void TheRenameBox_HasAnAccessibleName()
    {
        RegisterServices([Item(1, "Solo")]);
        var cut = Render<MovieTags>();
        cut.WaitForElement("tbody tr");

        RowButton(cut, "Solo", "Rename").Click();

        cut.WaitForAssertion(() => Assert.Equal("New name for Solo", cut.Find("tbody input[type=text]").GetAttribute("aria-label")));
    }

    [Fact]
    public void ThePrerender_ShowsTheFirstRows_AndHandsOverTheLists()
    {
        Interactive = false;
        RegisterServices([.. Enumerable.Range(1, 300).Select(i => Item(i, $"Tag {i:000}", movies: i, review: i == 1))]);

        var cut = Render<MovieTags>();

        Assert.Equal(Enumerable.Range(1, 50).Select(i => $"Tag {i:000}"), RowNames(cut).Take(50));
        var handedOver = CompressedJson.FromBytes<TagsPageState.FirstScreen>(cut.Instance.PrerenderedFirstScreen!)!;
        Assert.Equal(300, handedOver.AllTags.Count);
        Assert.Equal(Item(1, "Tag 001", movies: 1, review: true), handedOver.AllTags[0]);
    }

    [Fact]
    public void TheListsHandedOverByThePrerender_ShowAtOnce_WithoutLoadingThemAgain()
    {
        var tagService = RegisterServices([]);
        var screen = new TagsPageState.FirstScreen(
            [Item(1, "Solo"), Item(2, "Cosplay", review: true) with { SceneCount = 4 }],
            [new ActorTagListItem(3, "Blonde", 2) { CreatedAt = Day }],
            [new TagReplacementRuleItem(4, "solo work", TagMatchMode.Exact, 1, "Solo", Day)],
            [new IgnoredTagItem(5, "Sale", TagMatchMode.Exact, Day), new IgnoredTagItem(6, "HD", TagMatchMode.Exact, Day)],
            true);
        HandoverJson.RoundTrip(screen);
        // bUnit doesn't supply [PersistentState] values, so the component starts with them.
        ComponentFactories.Add(() => new MovieTags { PrerenderedFirstScreen = CompressedJson.ToBytes(screen) });

        var cut = Render<MovieTags>();

        Assert.Equal(["Cosplay", "Solo"], RowNames(cut));
        Assert.Equal(["2", "1", "1", "1", "2"], cut.FindAll(".tags-rail-count").Select(c => c.TextContent.Trim()));
        Assert.Contains("4 scenes", cut.Markup);
        Assert.Empty(cut.FindAll(".skeleton"));
        Assert.Empty(tagService.ReceivedCalls());
    }

    // 3,000 tags with names that don't compress, over the handover's budget.
    private static List<TagListItem> LargeCatalog() =>
        [.. Enumerable.Range(1, 3000).Select(i => Item(i, $"{i:0000} {Guid.NewGuid():N}{Guid.NewGuid():N}", movies: i, review: i % 3 == 0))];

    private IRenderedComponent<MovieTags> RenderWithTheFirstRowsHandedOver(List<TagListItem> catalog, out TaskCompletionSource<IReadOnlyList<TagListItem>> loading)
    {
        var pending = loading = new TaskCompletionSource<IReadOnlyList<TagListItem>>();
        var state = new TagsPageState(RegisterServices(catalog), Services.GetRequiredService<ITagRuleService>(), Services.GetRequiredService<IActorTagService>(),
            Services.GetRequiredService<TagLibraryPassLauncher>(), Substitute.For<ILogger>(), () => { });
        state.LoadAsync().GetAwaiter().GetResult();
        Services.GetRequiredService<ITagService>().GetTagsAsync(Arg.Any<string?>(), Arg.Any<TagSortOrder>(), Arg.Any<CancellationToken>()).Returns(pending.Task);
        ComponentFactories.Add(() => new MovieTags { PrerenderedFirstScreen = CompressedJson.ToBytes(state.ToFirstRows()) });
        return Render<MovieTags>();
    }

    [Fact]
    public void ThePrerenderOfALargeCatalog_HandsOverTheFirstRowsAndTheCounts()
    {
        Interactive = false;
        var catalog = LargeCatalog();
        RegisterServices(catalog);

        var cut = Render<MovieTags>();

        Assert.True(CompressedJson.ToBytes(catalog).Length > CompressedJson.HandoverBudgetBytes);
        var handedOver = HandoverJson.RoundTrip(CompressedJson.FromBytes<TagsPageState.FirstScreen>(cut.Instance.PrerenderedFirstScreen!)!);
        Assert.Equal(catalog.Take(50), handedOver.AllTags);
        Assert.Equal(new TagsPageState.ListCounts(3000, 1000, 0, 0, 0), handedOver.Counts);
    }

    [Fact]
    public void ALargeCatalogsFirstRows_ShowAtOnce_AndTheRestFollows()
    {
        var catalog = LargeCatalog();
        var cut = RenderWithTheFirstRowsHandedOver(catalog, out var loading);

        Assert.Equal(catalog.Take(50).Select(t => t.Name), RowNames(cut));
        Assert.Equal(["3000", "1000", "0", "0", "0"], cut.FindAll(".tags-rail-count").Select(c => c.TextContent.Trim()));
        Assert.Contains("3000 tags total, 1000 needing review", cut.Find(".tags-panel-header").TextContent);
        Assert.Empty(cut.FindAll(".skeleton"));

        // One tag was added since.
        loading.SetResult([.. catalog, Item(3001, "zzz", review: true)]);

        cut.WaitForAssertion(() => Assert.Contains("3001 tags total, 1001 needing review", cut.Find(".tags-panel-header").TextContent));
        Assert.Equal("3001", cut.FindAll(".tags-rail-count")[0].TextContent.Trim());
        Assert.True(RowNames(cut).Count() > 50);
    }

    [Fact]
    public void SearchingOrSortingBeforeTheRestIsIn_WaitsForTheWholeCatalog()
    {
        var catalog = LargeCatalog();
        var cut = RenderWithTheFirstRowsHandedOver(catalog, out var loading);

        cut.Find("input[aria-label='Search tags']").Input("2999 ");

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".tags-panel [aria-busy] .skeleton")));
        Assert.DoesNotContain("No tags found.", cut.Markup);
        cut.Find("input[aria-label='Search tags']").Input("");
        cut.WaitForAssertion(() => Assert.Equal(50, RowNames(cut).Count()));
        cut.Find("select[aria-label='Sort tags']").Change(TagSortOrder.UsageDesc.ToString());
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".tags-panel [aria-busy] .skeleton")));
        cut.Find("input[aria-label='Search tags']").Input("299");

        loading.SetResult(catalog);

        cut.WaitForAssertion(() => Assert.Equal(catalog.Where(t => t.Name.Contains("299")).OrderByDescending(t => t.Id).Select(t => t.Name), RowNames(cut)));
    }

    [Fact]
    public void SelectAllBeforeTheRestIsIn_SelectsTheWholeCatalogOnceItIs()
    {
        var catalog = LargeCatalog();
        var cut = RenderWithTheFirstRowsHandedOver(catalog, out var loading);

        cut.Find("input[aria-label='Select all']").Change(true);

        Assert.Empty(cut.FindAll(".tags-bulk-bar"));
        Assert.True(cut.Find("input[aria-label='Select all']").HasAttribute("checked"));

        loading.SetResult(catalog);

        cut.WaitForAssertion(() => Assert.Contains("3000 selected", cut.Find(".tags-bulk-bar").TextContent));
    }

    [Fact]
    public void ATagChangedBeforeTheRestIsIn_IsNotUndoneByTheOlderList()
    {
        var catalog = LargeCatalog();
        var cut = RenderWithTheFirstRowsHandedOver(catalog, out var loading);
        var tagService = Services.GetRequiredService<ITagService>();
        tagService.ApproveAsync(3, Arg.Any<CancellationToken>()).Returns(TagOperationResult.Ok(new Tag { Id = 3, Name = catalog[2].Name }));
        List<TagListItem> approved = [.. catalog.Select(t => t.Id == 3 ? t with { NeedsReview = false } : t)];
        tagService.GetTagsAsync(Arg.Any<string?>(), Arg.Any<TagSortOrder>(), Arg.Any<CancellationToken>()).Returns(approved);

        RowButton(cut, catalog[2].Name, "Approve").Click();
        cut.WaitForAssertion(() => Assert.Equal("999", cut.FindAll(".tags-rail-count")[1].TextContent.Trim()));
        loading.SetResult(catalog);

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".skeleton")));
        Assert.Equal("999", cut.FindAll(".tags-rail-count")[1].TextContent.Trim());
    }

    [Fact]
    public void SelectAll_CoversTheVirtualizedRowsToo()
    {
        RegisterServices([.. Enumerable.Range(1, 120).Select(i => Item(i, $"Tag {i:000}"))]);
        var cut = Render<MovieTags>();

        cut.Find("input[aria-label='Select all']").Change(true);

        cut.WaitForAssertion(() => Assert.Contains("120 selected", cut.Find(".tags-bulk-bar").TextContent));
        Assert.Equal(50, cut.FindAll("tbody tr input[type=checkbox]").Take(50).Count(c => c.HasAttribute("checked")));
    }
}
