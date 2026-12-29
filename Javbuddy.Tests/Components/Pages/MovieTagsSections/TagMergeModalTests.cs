using Bunit;
using Javbuddy.Components.Pages.MovieTagsSections;
using Javbuddy.Models;
using Javbuddy.Services.Tags;
using Javbuddy.Tests.TestSupport;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Javbuddy.Tests.Components.Pages.MovieTagsSections;

public class TagMergeModalTests : BunitContext
{
    public TagMergeModalTests()
    {
        JSInterop.AllowModalShell();
        Services.AddSingleton(TimeProvider.System);
    }

    [Fact]
    public void Modal_WhenShowFalse_RendersNothing()
    {
        var tagService = Substitute.For<ITagService>();
        Services.AddSingleton(tagService);

        var source = new Tag { Id = 1, Name = "Solowork" };
        var cut = Render<TagMergeModal>(p => p
            .Add(x => x.Show, false)
            .Add(x => x.SourceTag, source));

        Assert.Empty(cut.FindAll(".modal-shell-backdrop"));
    }

    [Fact]
    public void Modal_WhenShowTrue_RendersSourceAndCandidates()
    {
        var tagService = Substitute.For<ITagService>();
        var candidates = new List<TagMergeCandidate>
        {
            new(2, "Solo", 5, true),
            new(3, "VR", 12, false)
        };
        tagService.GetMergeCandidatesAsync(1, Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(candidates);
        Services.AddSingleton(tagService);

        var source = new Tag { Id = 1, Name = "Solowork" };
        var cut = Render<TagMergeModal>(p => p
            .Add(x => x.Show, true)
            .Add(x => x.SourceTag, source));

        Assert.Contains("Solowork", cut.Find(".modal-shell-title").TextContent);

        // First candidate is suggested, so it auto-selects as the target
        var candidateItems = cut.FindAll(".tag-candidate-item");
        Assert.Equal(2, candidateItems.Count);
        Assert.Contains("Suggested", candidateItems[0].TextContent);
        Assert.Contains("selected", candidateItems[0].ClassList);

        var mergeBtn = cut.Find(".btn-danger");
        Assert.False(mergeBtn.HasAttribute("disabled"));
        Assert.Contains("Merge into Solo", mergeBtn.TextContent);
    }

    [Fact]
    public async Task SelectingCandidate_UpdatesSelectedTarget()
    {
        var tagService = Substitute.For<ITagService>();
        var candidates = new List<TagMergeCandidate>
        {
            new(2, "Target One", 1, false),
            new(3, "Target Two", 8, false)
        };
        tagService.GetMergeCandidatesAsync(1, Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(candidates);
        Services.AddSingleton(tagService);

        var source = new Tag { Id = 1, Name = "Source" };
        var cut = Render<TagMergeModal>(p => p
            .Add(x => x.Show, true)
            .Add(x => x.SourceTag, source));

        var items = cut.FindAll("button[type=button].tag-candidate-item");
        await cut.InvokeAsync(() => items[1].Click());
        Assert.Equal(["false", "true"], cut.FindAll(".tag-candidate-item").Select(c => c.GetAttribute("aria-pressed")));

        var mergeBtn = cut.Find(".btn-danger");
        Assert.Contains("Merge into Target Two", mergeBtn.TextContent);
    }

    [Fact]
    public async Task ConfirmMerge_CallsTagService_WithReplacementRuleFlag_AndInvokesCallback()
    {
        var tagService = Substitute.For<ITagService>();
        var targetTag = new Tag { Id = 2, Name = "Solo" };
        var candidates = new List<TagMergeCandidate> { new(2, "Solo", 3, true) };
        tagService.GetMergeCandidatesAsync(1, Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(candidates);
        tagService.MergeAsync(1, 2, Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(TagOperationResult.Ok(targetTag));
        Services.AddSingleton(tagService);

        Tag? mergedResult = null;
        var source = new Tag { Id = 1, Name = "Solowork" };
        var cut = Render<TagMergeModal>(p => p
            .Add(x => x.Show, true)
            .Add(x => x.SourceTag, source)
            .Add(x => x.OnMerged, (Tag t) => mergedResult = t));

        var checkbox = cut.Find("#createRuleCheckbox");
        await cut.InvokeAsync(() => checkbox.Change(true));

        var mergeBtn = cut.Find(".btn-danger");
        await cut.InvokeAsync(() => mergeBtn.Click());

        await tagService.Received(1).MergeAsync(1, 2, true, Arg.Any<CancellationToken>());
        Assert.NotNull(mergedResult);
        Assert.Equal(2, mergedResult.Id);
    }

    [Fact]
    public void Modal_WithSourceTags_ShowsPluralTitleAndAllNames()
    {
        var tagService = Substitute.For<ITagService>();
        var candidates = new List<TagMergeCandidate> { new(3, "Solo", 5, true) };
        tagService.GetMergeCandidatesAsync(1, Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(candidates);
        Services.AddSingleton(tagService);

        var sources = new List<Tag> { new() { Id = 1, Name = "Solowork" }, new() { Id = 2, Name = "Solo Work" } };
        var cut = Render<TagMergeModal>(p => p
            .Add(x => x.Show, true)
            .Add(x => x.SourceTags, sources));

        Assert.Contains("Merge 2 Tags", cut.Find(".modal-shell-title").TextContent);
        Assert.Contains("Solowork, Solo Work", cut.Find(".tag-merge-notice").TextContent);
    }

    [Fact]
    public void Modal_WithSourceTags_ExcludesAllSourcesFromCandidateList()
    {
        var tagService = Substitute.For<ITagService>();
        var candidates = new List<TagMergeCandidate>
        {
            new(2, "Solo Work", 1, false),
            new(3, "Solo", 5, true)
        };
        tagService.GetMergeCandidatesAsync(1, Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(candidates);
        Services.AddSingleton(tagService);

        var sources = new List<Tag> { new() { Id = 1, Name = "Solowork" }, new() { Id = 2, Name = "Solo Work" } };
        var cut = Render<TagMergeModal>(p => p
            .Add(x => x.Show, true)
            .Add(x => x.SourceTags, sources));

        var candidateItems = cut.FindAll(".tag-candidate-item");
        Assert.Single(candidateItems);
        Assert.Contains("Solo", candidateItems[0].TextContent);
    }

    [Fact]
    public async Task ConfirmMerge_WithSourceTags_CallsMergeManyAsync_AndInvokesCallback()
    {
        var tagService = Substitute.For<ITagService>();
        var targetTag = new Tag { Id = 3, Name = "Solo" };
        var candidates = new List<TagMergeCandidate> { new(3, "Solo", 5, true) };
        tagService.GetMergeCandidatesAsync(1, Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(candidates);
        tagService.MergeManyAsync(Arg.Any<IReadOnlyList<int>>(), 3, Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(TagOperationResult.Ok(targetTag));
        Services.AddSingleton(tagService);

        Tag? mergedResult = null;
        var sources = new List<Tag> { new() { Id = 1, Name = "Solowork" }, new() { Id = 2, Name = "Solo Work" } };
        var cut = Render<TagMergeModal>(p => p
            .Add(x => x.Show, true)
            .Add(x => x.SourceTags, sources)
            .Add(x => x.OnMerged, (Tag t) => mergedResult = t));

        var mergeBtn = cut.Find(".btn-danger");
        await cut.InvokeAsync(() => mergeBtn.Click());

        await tagService.Received(1).MergeManyAsync(
            Arg.Is<IReadOnlyList<int>>(ids => ids.SequenceEqual(new[] { 1, 2 })), 3, false, Arg.Any<CancellationToken>());
        await tagService.DidNotReceive().MergeAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<bool>(), Arg.Any<CancellationToken>());
        Assert.NotNull(mergedResult);
        Assert.Equal(3, mergedResult.Id);
    }

    [Fact]
    public async Task ConfirmMerge_WhenServiceFails_ShowsErrorAndDoesNotInvokeCallback()
    {
        var tagService = Substitute.For<ITagService>();
        var candidates = new List<TagMergeCandidate> { new(2, "Solo", 3, true) };
        tagService.GetMergeCandidatesAsync(1, Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(candidates);
        tagService.MergeAsync(1, 2, Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(TagOperationResult.Fail("Cannot merge a tag into itself."));
        Services.AddSingleton(tagService);

        var invoked = false;
        var source = new Tag { Id = 1, Name = "Solowork" };
        var cut = Render<TagMergeModal>(p => p
            .Add(x => x.Show, true)
            .Add(x => x.SourceTag, source)
            .Add(x => x.OnMerged, (Tag _) => invoked = true));

        var mergeBtn = cut.Find(".btn-danger");
        await cut.InvokeAsync(() => mergeBtn.Click());

        Assert.Contains("Cannot merge a tag into itself.", cut.Find(".alert-danger").TextContent);
        Assert.False(invoked);
    }

    [Fact]
    public async Task TypingQuickly_SearchesOnceWithTheFinalText()
    {
        var time = new SignalingFakeTimeProvider();
        Services.AddSingleton<TimeProvider>(time);
        var tagService = Substitute.For<ITagService>();
        tagService.GetMergeCandidatesAsync(1, Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new List<TagMergeCandidate> { new(2, "Target", 1, false) });
        Services.AddSingleton(tagService);

        var cut = Render<TagMergeModal>(p => p.Add(x => x.Show, true).Add(x => x.SourceTag, new Tag { Id = 1, Name = "Source" }));
        var input = cut.Find("input[type=text]");

        var typing = Task.WhenAll(input.InputAsync(new ChangeEventArgs { Value = "t" }),
            input.InputAsync(new ChangeEventArgs { Value = "ta" }),
            input.InputAsync(new ChangeEventArgs { Value = "tar" }));
        await time.PauseTypingAsync(keystrokes: 3);
        await typing;

        await tagService.Received(1).GetMergeCandidatesAsync(1, "tar", Arg.Any<CancellationToken>());
        await tagService.DidNotReceive().GetMergeCandidatesAsync(1, "t", Arg.Any<CancellationToken>());
        await tagService.DidNotReceive().GetMergeCandidatesAsync(1, "ta", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SlowOlderResponse_DoesNotOverwriteANewerSearch()
    {
        var tagService = Substitute.For<ITagService>();
        var initial = new TaskCompletionSource<IReadOnlyList<TagMergeCandidate>>();
        tagService.GetMergeCandidatesAsync(1, "", Arg.Any<CancellationToken>()).Returns(initial.Task);
        tagService.GetMergeCandidatesAsync(1, "new", Arg.Any<CancellationToken>())
            .Returns(new List<TagMergeCandidate> { new(3, "Newer Result", 1, false) });
        Services.AddSingleton(tagService);

        var cut = Render<TagMergeModal>(p => p.Add(x => x.Show, true).Add(x => x.SourceTag, new Tag { Id = 1, Name = "Source" }));
        await cut.Find("input[type=text]").InputAsync(new ChangeEventArgs { Value = "new" });
        Assert.Contains("Newer Result", cut.Find(".tag-candidate-list").TextContent);

        initial.SetResult(new List<TagMergeCandidate> { new(2, "Older Result", 1, false) });
        await cut.InvokeAsync(() => { });

        Assert.Contains("Newer Result", cut.Find(".tag-candidate-list").TextContent);
        Assert.DoesNotContain("Older Result", cut.Find(".tag-candidate-list").TextContent);
    }

    [Fact]
    public async Task SearchThatThrows_ClearsTheSearchingSpinner_AndShowsTheError()
    {
        var tagService = Substitute.For<ITagService>();
        tagService.GetMergeCandidatesAsync(1, Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(
                Task.FromResult<IReadOnlyList<TagMergeCandidate>>([]),
                Task.FromException<IReadOnlyList<TagMergeCandidate>>(new InvalidOperationException("search failed")));
        Services.AddSingleton(tagService);
        var cut = Render<TagMergeModal>(p => p
            .Add(x => x.Show, true)
            .Add(x => x.SourceTag, new Tag { Id = 1, Name = "Solowork" }));

        await cut.Find("input[type=text]").InputAsync(new ChangeEventArgs { Value = "solo" });

        Assert.DoesNotContain("Loading", cut.Find(".tag-candidate-list").TextContent);
        Assert.Equal("Could not search the tags: search failed", cut.Find(".alert-danger").TextContent);
        Assert.Contains("No candidate tags found.", cut.Find(".tag-candidate-list").TextContent);
    }

    [Fact]
    public void UntilTheCandidatesLoad_ShowsSlotRows_NotTheEmptyMessage()
    {
        var tagService = Substitute.For<ITagService>();
        var pending = new TaskCompletionSource<IReadOnlyList<TagMergeCandidate>>();
        tagService.GetMergeCandidatesAsync(1, Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(pending.Task);
        Services.AddSingleton(tagService);

        var cut = Render<TagMergeModal>(p => p
            .Add(x => x.Show, true)
            .Add(x => x.SourceTag, new Tag { Id = 1, Name = "Solowork" }));

        Assert.Contains("Solowork", cut.Find(".tag-merge-notice").TextContent);
        Assert.Equal(7, cut.FindAll(".tag-candidate-item-skeleton").Count);
        Assert.DoesNotContain("No candidate tags found.", cut.Markup);
        Assert.True(cut.Find(".btn-danger").HasAttribute("disabled"));

        pending.SetResult([new TagMergeCandidate(2, "Solo", 5, true)]);

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".tag-candidate-item")));
        Assert.Empty(cut.FindAll(".skeleton"));
        Assert.False(cut.Find(".btn-danger").HasAttribute("disabled"));
    }

    [Fact]
    public async Task MergeThatThrows_ShowsTheError_AndLeavesTheMergeButtonUsable()
    {
        var tagService = Substitute.For<ITagService>();
        tagService.GetMergeCandidatesAsync(1, Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns([new TagMergeCandidate(2, "Solo", 5, true)]);
        tagService.MergeAsync(1, 2, Arg.Any<bool>(), Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("database is locked"));
        Services.AddSingleton(tagService);
        var merged = false;
        var cut = Render<TagMergeModal>(p => p
            .Add(x => x.Show, true)
            .Add(x => x.SourceTag, new Tag { Id = 1, Name = "Solowork" })
            .Add(x => x.OnMerged, (Tag _) => merged = true));

        await cut.Find(".btn-danger").ClickAsync();

        Assert.Equal("Could not merge the tag: database is locked", cut.Find(".alert-danger").TextContent);
        Assert.False(cut.Find(".btn-danger").HasAttribute("disabled"));
        Assert.False(merged);
    }

    [Fact]
    public async Task OpeningThatThrows_ShowsTheError_AndASearchLoadsTheList()
    {
        var tagService = Substitute.For<ITagService>();
        tagService.GetMergeCandidatesAsync(1, "", Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("database is locked"));
        tagService.GetMergeCandidatesAsync(1, "solo", Arg.Any<CancellationToken>()).Returns([new TagMergeCandidate(2, "Solo", 5, false)]);
        Services.AddSingleton(tagService);

        var cut = Render<TagMergeModal>(p => p.Add(x => x.Show, true).Add(x => x.SourceTag, new Tag { Id = 1, Name = "Solowork" }));

        Assert.Equal("Could not load the tags: database is locked", cut.Find(".alert-danger").TextContent);
        Assert.Empty(cut.FindAll(".skeleton"));

        await cut.Find("input[type=text]").InputAsync("solo");
        Assert.Empty(cut.FindAll(".alert-danger"));
        Assert.Contains("Solo", cut.Find(".tag-candidate-list").TextContent);
    }

    [Fact]
    public async Task OpeningLoadThatFailsAfterASearchAnswered_LeavesItsResultsWithoutAnError()
    {
        var opening = new TaskCompletionSource<IReadOnlyList<TagMergeCandidate>>();
        var tagService = Substitute.For<ITagService>();
        tagService.GetMergeCandidatesAsync(1, "", Arg.Any<CancellationToken>()).Returns(opening.Task);
        tagService.GetMergeCandidatesAsync(1, "vr", Arg.Any<CancellationToken>()).Returns([new TagMergeCandidate(2, "Virtual Reality", 5, false)]);
        Services.AddSingleton(tagService);
        var cut = Render<TagMergeModal>(p => p.Add(x => x.Show, true).Add(x => x.SourceTag, new Tag { Id = 1, Name = "Solowork" }));
        await cut.Find("input[type=text]").InputAsync("vr");
        Assert.Contains("Virtual Reality", cut.Find(".tag-candidate-list").TextContent);

        await cut.InvokeAsync(() => opening.SetException(new InvalidOperationException("database is locked")));

        Assert.Empty(cut.FindAll(".alert-danger"));
        Assert.Contains("Virtual Reality", cut.Find(".tag-candidate-list").TextContent);
    }
}
