using BlazorMonaco.Editor;
using Bunit;
using Javbuddy.Components.Pages.MovieDetailSections;
using Javbuddy.Models;
using Javbuddy.Services.LocalLibrary;
using Javbuddy.Services.Nfo;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Javbuddy.Tests.Components.Pages;

public class NfoEditorTests : BunitContext
{
    private readonly ITestLocalLibrary localLibrary = Substitute.For<ITestLocalLibrary>();
    private readonly INfoSyncService nfoSync = Substitute.For<INfoSyncService>();
    private readonly INfoHistoryService history = Substitute.For<INfoHistoryService>();

    public NfoEditorTests()
    {
        Services.AddLocalLibrary(localLibrary);
        Services.AddSingleton(nfoSync);
        Services.AddSingleton(history);
        JSInterop.Mode = JSRuntimeMode.Loose;
        localLibrary.GetRawNfoAsync("ABC-123", Arg.Any<CancellationToken>()).Returns("<movie><title>On disk</title></movie>");
    }

    [Fact]
    public async Task ConflictReview_AfterAnEarlierOpen_MountsTheDiffOnlyOnceBothSidesHaveLoaded()
    {
        var proposed = new TaskCompletionSource<string?>();
        nfoSync.GenerateProposedNfoAsync(7, Arg.Any<CancellationToken>()).Returns(proposed.Task);
        var cut = Render<NfoEditor>(p => p.Add(x => x.Code, "ABC-123").Add(x => x.MovieId, 7));

        // An earlier edit session leaves the on-disk .nfo loaded.
        cut.Render(p => p.Add(x => x.Show, true));
        cut.WaitForAssertion(() => Assert.Contains("Close", cut.FindAll("button").Select(b => b.TextContent)));
        cut.FindAll("button").Single(b => b.TextContent == "Close").Click();
        cut.Render(p => p.Add(x => x.Show, false));

        cut.Render(p => p.Add(x => x.ConflictReview, true).Add(x => x.Show, true));

        // Mounted now, the diff editor's init would find no proposed .nfo to show, and nothing
        // would seed it once that arrives.
        Assert.Empty(cut.FindComponents<StandaloneDiffEditor>());
        Assert.NotNull(cut.Find(".spinner-border"));

        proposed.SetResult("<movie><title>Proposed</title></movie>");

        cut.WaitForAssertion(() => Assert.Single(cut.FindComponents<StandaloneDiffEditor>()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnNfoInAnUncertainEncoding_IsntOpened_AndSaysWhy(bool conflictReview)
    {
        localLibrary.GetRawNfoAsync("ABC-123", Arg.Any<CancellationToken>())
            .Returns(Task.FromException<string?>(new NfoEncodingException("its text isn't valid UTF-8, and it doesn't name another encoding")));
        var cut = Render<NfoEditor>(p => p.Add(x => x.Code, "ABC-123").Add(x => x.MovieId, 7).Add(x => x.ConflictReview, conflictReview));

        cut.Render(p => p.Add(x => x.Show, true));

        cut.WaitForAssertion(() => Assert.Contains("isn't valid UTF-8", cut.Find(".alert-danger").TextContent));
        Assert.DoesNotContain("No local .nfo file found", cut.Markup);
        Assert.DoesNotContain(cut.FindAll("button"), b => b.TextContent.Trim() is "Save" or "Save & close");
        Assert.Empty(cut.FindAll(".spinner-border"));
    }

    [Fact]
    public async Task History_ListsGenerations_AndRestoreWritesTheSelectedOneBack()
    {
        var older = new NfoGenerationItem(1, new DateTime(2026, 9, 1, 10, 0, 0, DateTimeKind.Utc), NfoWriteTrigger.ActorSync, "<movie>older</movie>");
        var newer = new NfoGenerationItem(2, new DateTime(2026, 9, 2, 10, 0, 0, DateTimeKind.Utc), NfoWriteTrigger.ManualEdit, "<movie>newer</movie>");
        history.GetGenerationsAsync(7, Arg.Any<CancellationToken>()).Returns(new List<NfoGenerationItem> { newer, older });
        history.RestoreAsync(7, 1, Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(NfoRestoreResult.Restored);
        var cut = Render<NfoEditor>(p => p.Add(x => x.Code, "ABC-123").Add(x => x.MovieId, 7));
        cut.Render(p => p.Add(x => x.Show, true));

        cut.FindAll("button").Single(b => b.TextContent == "History").Click();

        var options = cut.FindAll("select.nfo-history-select option");
        Assert.Equal(["2", "1"], options.Select(o => o.GetAttribute("value")));
        Assert.Contains("replaced by manual edit", options[0].TextContent);
        Assert.Contains("replaced by actor name sync", options[1].TextContent);
        Assert.Single(cut.FindComponents<StandaloneDiffEditor>());

        cut.Find("select.nfo-history-select").Change("1");
        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Restore this version").Click();

        await history.Received(1).RestoreAsync(7, 1, "<movie><title>On disk</title></movie>", Arg.Any<CancellationToken>());
        cut.WaitForAssertion(() => Assert.Contains("Saved.", cut.Markup));
        Assert.Empty(cut.FindAll("select.nfo-history-select"));
        Assert.Contains("Edit .nfo", cut.Find(".modal-shell-title").TextContent);
        Assert.Equal("<movie>older</movie>", EditorSeed(cut));
    }

    [Theory]
    [InlineData(NfoRestoreResult.FileChanged, "The on-disk .nfo changed since you opened it, so nothing was restored. Close and reopen the editor")]
    [InlineData(NfoRestoreResult.VersionNotFound, "no longer in the history")]
    [InlineData(NfoRestoreResult.NotFoundOrUnwritable, "could not be found or written")]
    public void History_ARefusedRestore_SaysWhy_AndStaysOnTheHistory(NfoRestoreResult result, string message)
    {
        var generation = new NfoGenerationItem(1, new DateTime(2026, 9, 1, 10, 0, 0, DateTimeKind.Utc), NfoWriteTrigger.ActorSync, "<movie>older</movie>");
        history.GetGenerationsAsync(7, Arg.Any<CancellationToken>()).Returns(new List<NfoGenerationItem> { generation });
        history.RestoreAsync(7, 1, Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(result);
        var cut = Render<NfoEditor>(p => p.Add(x => x.Code, "ABC-123").Add(x => x.MovieId, 7));
        cut.Render(p => p.Add(x => x.Show, true));
        cut.FindAll("button").Single(b => b.TextContent == "History").Click();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("select.nfo-history-select")));

        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Restore this version").Click();

        cut.WaitForAssertion(() => Assert.Contains(message, cut.Find(".alert-danger").TextContent));
        Assert.DoesNotContain("Saved.", cut.Markup);
        Assert.Single(cut.FindComponents<StandaloneDiffEditor>());
    }

    [Fact]
    public void History_WhileTheVersionsLoad_ShowsThePickersSlot_NotNoEarlierVersions()
    {
        var pending = new TaskCompletionSource<IReadOnlyList<NfoGenerationItem>>();
        history.GetGenerationsAsync(7, Arg.Any<CancellationToken>()).Returns(pending.Task);
        var cut = Render<NfoEditor>(p => p.Add(x => x.Code, "ABC-123").Add(x => x.MovieId, 7));
        cut.Render(p => p.Add(x => x.Show, true));

        cut.FindAll("button").Single(b => b.TextContent == "History").Click();

        Assert.NotNull(cut.Find(".nfo-modal-content .skeleton"));
        Assert.DoesNotContain("No earlier versions stored yet", cut.Markup);
        Assert.DoesNotContain("Loading…", cut.Markup);

        pending.SetResult([]);

        cut.WaitForAssertion(() => Assert.Contains("No earlier versions stored yet", cut.Markup));
        Assert.Empty(cut.FindAll(".nfo-modal-content .skeleton"));
    }

    [Fact]
    public async Task History_WithNoGenerations_SaysSoAndOffersNoRestore()
    {
        history.GetGenerationsAsync(7, Arg.Any<CancellationToken>()).Returns(new List<NfoGenerationItem>());
        var cut = Render<NfoEditor>(p => p.Add(x => x.Code, "ABC-123").Add(x => x.MovieId, 7));
        cut.Render(p => p.Add(x => x.Show, true));

        cut.FindAll("button").Single(b => b.TextContent == "History").Click();

        Assert.Contains("No earlier versions stored yet", cut.Markup);
        Assert.True(cut.FindAll("button").Single(b => b.TextContent.Trim() == "Restore this version").HasAttribute("disabled"));
    }

    [Fact]
    public void Show_OpensTheEditorAndLoadsTheNfoOnce_EvenWhenTheParentRendersAgainMeanwhile()
    {
        var cut = Render<NfoEditor>(p => p.Add(x => x.Code, "ABC-123").Add(x => x.MovieId, 7));
        Assert.Empty(cut.FindAll(".modal-shell-backdrop"));

        cut.Render(p => p.Add(x => x.Show, true));
        cut.Render(p => p.Add(x => x.Show, true).Add(x => x.MovieId, 7));

        cut.WaitForAssertion(() => Assert.Contains("Edit .nfo", cut.Find(".modal-shell-title").TextContent));
        _ = localLibrary.Received(1).GetRawNfoAsync("ABC-123", Arg.Any<CancellationToken>());
    }

    [Fact]
    public void Show_AsConflictReview_OpensTheDiffAgainstTheProposedNfo()
    {
        nfoSync.GenerateProposedNfoAsync(7, Arg.Any<CancellationToken>()).Returns("<movie><title>Proposed</title></movie>");
        var cut = Render<NfoEditor>(p => p.Add(x => x.Code, "ABC-123").Add(x => x.MovieId, 7));

        cut.Render(p => p.Add(x => x.ConflictReview, true).Add(x => x.Show, true));

        cut.WaitForAssertion(() => Assert.Single(cut.FindComponents<StandaloneDiffEditor>()));
        _ = nfoSync.Received(1).GenerateProposedNfoAsync(7, Arg.Any<CancellationToken>());
    }

    [Fact]
    public void Close_AsksTheParentToClose()
    {
        var closeRequests = 0;
        var cut = Render<NfoEditor>(p => p
            .Add(x => x.Code, "ABC-123")
            .Add(x => x.MovieId, 7)
            .Add(x => x.OnClose, () => closeRequests++));
        cut.Render(p => p.Add(x => x.Show, true));
        cut.WaitForAssertion(() => Assert.Contains("Close", cut.FindAll("button").Select(b => b.TextContent)));

        cut.FindAll("button").Single(b => b.TextContent == "Close").Click();

        cut.WaitForAssertion(() => Assert.Equal(1, closeRequests));
        Assert.Empty(cut.FindAll(".modal-shell-backdrop"));
    }

    [Fact]
    public void ClosedFromOutside_HidesTheEditor_WithoutAskingTheParentAgain()
    {
        var closeRequests = 0;
        var cut = Render<NfoEditor>(p => p
            .Add(x => x.Code, "ABC-123")
            .Add(x => x.MovieId, 7)
            .Add(x => x.OnClose, () => closeRequests++));
        cut.Render(p => p.Add(x => x.Show, true));
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".modal-shell-backdrop")));

        cut.Render(p => p.Add(x => x.Show, false));

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".modal-shell-backdrop")));
        Assert.Equal(0, closeRequests);
    }

    [Fact]
    public void Show_WithoutACode_AsksTheParentToCloseInsteadOfOpening()
    {
        var closeRequests = 0;
        var cut = Render<NfoEditor>(p => p
            .Add(x => x.Code, "")
            .Add(x => x.MovieId, 7)
            .Add(x => x.OnClose, () => closeRequests++));

        cut.Render(p => p.Add(x => x.Show, true));

        cut.WaitForAssertion(() => Assert.Equal(1, closeRequests));
        Assert.Empty(cut.FindAll(".modal-shell-backdrop"));
    }

    [Fact]
    public void Reopening_ReadsTheNfoAgain_AndShowsWhatIsOnDiskNow()
    {
        localLibrary.GetRawNfoAsync("ABC-123", Arg.Any<CancellationToken>())
            .Returns("<movie><title>First read</title></movie>", "<movie><title>Rewritten meanwhile</title></movie>");
        var cut = Render<NfoEditor>(p => p.Add(x => x.Code, "ABC-123").Add(x => x.MovieId, 7));
        cut.Render(p => p.Add(x => x.Show, true));
        cut.WaitForAssertion(() => Assert.Equal("<movie><title>First read</title></movie>", EditorSeed(cut)));
        cut.Render(p => p.Add(x => x.Show, false));

        // An actor-name sync, a drift push or Jellyfin rewrote the file while the page stayed open.
        cut.Render(p => p.Add(x => x.Show, true));

        cut.WaitForAssertion(() => Assert.Equal("<movie><title>Rewritten meanwhile</title></movie>", EditorSeed(cut)));
        _ = localLibrary.Received(2).GetRawNfoAsync("ABC-123", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Reopening_WhileTheEarlierReadIsStillRunning_IgnoresThatReadWhenItFinishesLate()
    {
        const string edited = "<movie><title>Edited</title></movie>";
        SetEditorValue(edited);
        history.SaveIfUnchangedAsync(7, Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ConditionalNfoSaveResult.Saved);
        var slowFirstRead = new TaskCompletionSource<string?>();
        localLibrary.GetRawNfoAsync("ABC-123", Arg.Any<CancellationToken>())
            .Returns(slowFirstRead.Task, Task.FromResult<string?>("<movie><title>Rewritten meanwhile</title></movie>"));
        var cut = Render<NfoEditor>(p => p.Add(x => x.Code, "ABC-123").Add(x => x.MovieId, 7));
        // A first open loads Monaco, so the reopen below has it ready and mounts the editor as soon as content arrives.
        cut.Render(p => p.Add(x => x.Show, true));
        cut.Render(p => p.Add(x => x.Show, false));

        cut.Render(p => p.Add(x => x.Show, true));
        cut.WaitForAssertion(() => Assert.Equal("<movie><title>Rewritten meanwhile</title></movie>", EditorSeed(cut)));
        // The first open's read of the file as it was before the rewrite only finishes now.
        await cut.InvokeAsync(() => slowFirstRead.SetResult("<movie><title>Before the rewrite</title></movie>"));

        Assert.Equal("<movie><title>Rewritten meanwhile</title></movie>", EditorSeed(cut));
        await TypeInEditorAsync(cut);
        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Save").Click();
        await history.Received(1).SaveIfUnchangedAsync(7, "<movie><title>Rewritten meanwhile</title></movie>", edited, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ClosingWhileTheReadIsRunning_StillClearsTheLoadingStateWhenItFinishes()
    {
        var slowRead = new TaskCompletionSource<string?>();
        localLibrary.GetRawNfoAsync("ABC-123", Arg.Any<CancellationToken>()).Returns(slowRead.Task);
        var loading = new List<bool>();
        var cut = Render<NfoEditor>(p => p.Add(x => x.Code, "ABC-123").Add(x => x.MovieId, 7).Add(x => x.LoadingChanged, v => loading.Add(v)));
        cut.Render(p => p.Add(x => x.Show, true));
        cut.Render(p => p.Add(x => x.Show, false));

        await cut.InvokeAsync(() => slowRead.SetResult("<movie><title>On disk</title></movie>"));

        Assert.Equal([true, false], loading);
    }

    [Fact]
    public async Task Save_PassesTheContentItWasOpenedOn_AndRefusesWhenTheFileChangedMeanwhile()
    {
        const string edited = "<movie><title>Edited</title></movie>";
        SetEditorValue(edited);
        history.SaveIfUnchangedAsync(7, Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ConditionalNfoSaveResult.FileChanged);
        var cut = Render<NfoEditor>(p => p.Add(x => x.Code, "ABC-123").Add(x => x.MovieId, 7));
        cut.Render(p => p.Add(x => x.Show, true));
        await TypeInEditorAsync(cut);

        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Save").Click();

        cut.WaitForAssertion(() => Assert.Contains("The on-disk .nfo changed since you opened it, so nothing was saved", cut.Find(".alert-danger").TextContent));
        await history.Received(1).SaveIfUnchangedAsync(7, "<movie><title>On disk</title></movie>", edited, Arg.Any<CancellationToken>());
        Assert.DoesNotContain("Saved.", cut.Markup);
        // The edits stay in the editor, still unsaved, so they can be copied out.
        Assert.Single(cut.FindComponents<StandaloneCodeEditor>());
        Assert.False(cut.FindAll("button").Single(b => b.TextContent.Trim() == "Save").HasAttribute("disabled"));
    }

    [Fact]
    public async Task Save_WhenTheFileIsUnchanged_Saves_AndClosesTheEditor()
    {
        const string edited = "<movie><title>Edited</title></movie>";
        SetEditorValue(edited);
        history.SaveIfUnchangedAsync(7, Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ConditionalNfoSaveResult.Saved);
        var (cut, closeRequests) = RenderOpenEditor();

        await TypeInEditorAsync(cut);
        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Save").Click();

        cut.WaitForAssertion(() => Assert.Equal(1, closeRequests()));
        Assert.Empty(cut.FindAll(".modal-shell-backdrop"));
        await history.Received(1).SaveIfUnchangedAsync(7, "<movie><title>On disk</title></movie>", edited, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Save_OfAnEmptiedEditor_SaysItIsntXml_AndStaysOpen()
    {
        SetEditorValue("");
        var (cut, closeRequests) = RenderOpenEditor();
        await TypeInEditorAsync(cut);

        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Save").Click();

        cut.WaitForAssertion(() => Assert.Contains("Can't save — invalid XML", cut.Find(".alert-danger").TextContent));
        Assert.Equal(0, closeRequests());
        await history.DidNotReceiveWithAnyArgs().SaveIfUnchangedAsync(default, default!, default!, default);
    }

    [Fact]
    public async Task SaveAndClose_FromTheDiffView_RefusesWhenTheFileChangedMeanwhile()
    {
        const string edited = "<movie><title>Edited</title></movie>";
        SetEditorValue(edited);
        history.SaveIfUnchangedAsync(7, Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ConditionalNfoSaveResult.FileChanged);
        var closeRequests = 0;
        var cut = Render<NfoEditor>(p => p
            .Add(x => x.Code, "ABC-123")
            .Add(x => x.MovieId, 7)
            .Add(x => x.OnClose, () => closeRequests++));
        cut.Render(p => p.Add(x => x.Show, true));
        await TypeInEditorAsync(cut);
        cut.FindAll("button").Single(b => b.TextContent.Trim() == "View diff").Click();

        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Save & close").Click();

        cut.WaitForAssertion(() => Assert.Contains("The on-disk .nfo changed since you opened it, so nothing was saved", cut.Find(".alert-danger").TextContent));
        await history.Received(1).SaveIfUnchangedAsync(7, "<movie><title>On disk</title></movie>", edited, Arg.Any<CancellationToken>());
        Assert.Equal(0, closeRequests);
        Assert.NotEmpty(cut.FindAll(".modal-shell-backdrop"));
    }

    [Theory]
    [InlineData("Save")]
    [InlineData("Save & close")]
    [InlineData("Restore this version")]
    public async Task WhenTheReplacedVersionCantBeStored_TheEditorSaysSo_AndStaysOpen(string button)
    {
        SetEditorValue("<movie><title>Edited</title></movie>");
        var failure = new NfoHistoryNotStoredException(ConditionalNfoSaveResult.Saved, new IOException("disk full"));
        history.SaveIfUnchangedAsync(7, Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<ConditionalNfoSaveResult>(failure));
        history.GetGenerationsAsync(7, Arg.Any<CancellationToken>())
            .Returns(new List<NfoGenerationItem> { new(1, new DateTime(2026, 9, 1, 10, 0, 0, DateTimeKind.Utc), NfoWriteTrigger.ActorSync, "<movie>older</movie>") });
        history.RestoreAsync(7, 1, Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<NfoRestoreResult>(failure));
        var cut = Render<NfoEditor>(p => p.Add(x => x.Code, "ABC-123").Add(x => x.MovieId, 7));
        cut.Render(p => p.Add(x => x.Show, true));
        await TypeInEditorAsync(cut);
        if (button == "Restore this version")
        {
            cut.FindAll("button").Single(b => b.TextContent == "History").Click();
            cut.WaitForAssertion(() => Assert.Single(cut.FindAll("select.nfo-history-select")));
        }
        if (button == "Save & close") cut.FindAll("button").Single(b => b.TextContent.Trim() == "View diff").Click();

        cut.FindAll("button").Single(b => b.TextContent.Trim() == button).Click();

        cut.WaitForAssertion(() => Assert.Contains("the .nfo was put back as it was", cut.Find(".alert-danger").TextContent));
        Assert.DoesNotContain("Saved.", cut.Markup);
        Assert.False(cut.FindAll("button").Single(b => b.TextContent.Trim() == button).HasAttribute("disabled"));
    }

    // What the code editor holds when the component reads it back, plus the model the XML-marker
    // reset needs (BlazorMonaco dereferences it, so Loose mode's null default won't do).
    private void SetEditorValue(string value)
    {
        JSInterop.Setup<string>("blazorMonaco.editor.getValue", _ => true).SetResult(value);
        JSInterop.Setup<TextModel>("blazorMonaco.editor.getInstanceModel", _ => true).SetResult(new TextModel { Id = "model", Uri = "inmemory://model" });
    }

    // The text the code editor is created with (BlazorMonaco reads it from ConstructionOptions on init).
    private static string? EditorSeed(IRenderedComponent<NfoEditor> cut)
    {
        var editor = cut.FindComponent<StandaloneCodeEditor>().Instance;
        return editor.ConstructionOptions(editor).Value;
    }

    // Monaco's content-changed event, as typing in the editor raises it.
    private static async Task TypeInEditorAsync(IRenderedComponent<NfoEditor> cut)
    {
        cut.WaitForAssertion(() => Assert.Single(cut.FindComponents<StandaloneCodeEditor>()));
        var editor = cut.FindComponent<StandaloneCodeEditor>();
        await cut.InvokeAsync(() => editor.Instance.OnDidChangeModelContent.InvokeAsync(new ModelContentChangedEvent()));
    }

    [Fact]
    public void Reopening_ShowsTheEditorAgain()
    {
        var cut = Render<NfoEditor>(p => p.Add(x => x.Code, "ABC-123").Add(x => x.MovieId, 7));
        cut.Render(p => p.Add(x => x.Show, true));
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".modal-shell-backdrop")));
        cut.Render(p => p.Add(x => x.Show, false));
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".modal-shell-backdrop")));

        cut.Render(p => p.Add(x => x.Show, true));

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".modal-shell-backdrop")));
    }

    [Fact]
    public async Task LeavingWhileItsScriptLoads_ReleasesItOnceItArrives()
    {
        var js = new HeldJsRuntime("NfoEditor.razor.js");
        Services.AddSingleton<IJSRuntime>(js);
        var cut = Render<NfoEditor>(p => p.Add(x => x.Code, "ABC-123").Add(x => x.MovieId, 7).Add(x => x.Show, true));

        await cut.InvokeAsync(() => cut.Instance.DisposeAsync().AsTask());
        await cut.InvokeAsync(js.Answer);

        Assert.False(Renderer.UnhandledException.IsCompleted);
        Assert.DoesNotContain("ensureMonaco", js.Calls);
        Assert.DoesNotContain(js.Unreleased, r => r.EndsWith("NfoEditor.razor.js", StringComparison.Ordinal));
    }

    private (IRenderedComponent<NfoEditor> Cut, Func<int> CloseRequests) RenderOpenEditor()
    {
        var closeRequests = 0;
        var cut = Render<NfoEditor>(p => p
            .Add(x => x.Code, "ABC-123")
            .Add(x => x.MovieId, 7)
            .Add(x => x.OnClose, () => closeRequests++));
        cut.Render(p => p.Add(x => x.Show, true));
        return (cut, () => closeRequests);
    }

    private static Task CloseByAsync(IRenderedComponent<NfoEditor> cut, string way) => way switch
    {
        "escape" => cut.PressEscapeInModalAsync(".modal-shell-backdrop"),
        "backdrop" => cut.InvokeAsync(() => cut.Find(".modal-shell-backdrop").Click()),
        "x" => cut.InvokeAsync(() => cut.Find(".modal-shell-close-btn").Click()),
        _ => cut.InvokeAsync(() => cut.FindAll("button").Single(b => b.TextContent == "Close").Click()),
    };

    [Theory]
    [InlineData("escape")]
    [InlineData("backdrop")]
    [InlineData("x")]
    [InlineData("button")]
    public async Task ClosingOverUnsavedEdits_AsksFirst(string way)
    {
        var (cut, closeRequests) = RenderOpenEditor();
        await TypeInEditorAsync(cut);

        await CloseByAsync(cut, way);

        Assert.Contains("Discard your changes?", cut.Find(".delete-confirm-backdrop").TextContent);
        Assert.Equal(0, closeRequests());

        // Cancel leaves the same editor, still unsaved.
        var editor = cut.FindComponent<StandaloneCodeEditor>().Instance;
        cut.Find(".delete-confirm-cancel-btn").Click();
        Assert.Empty(cut.FindAll(".delete-confirm-backdrop"));
        Assert.Same(editor, cut.FindComponent<StandaloneCodeEditor>().Instance);
        Assert.False(cut.FindAll("button").Single(b => b.TextContent.Trim() == "Save").HasAttribute("disabled"));

        await CloseByAsync(cut, way);
        cut.Find(".delete-confirm-confirm-btn").Click();

        cut.WaitForAssertion(() => Assert.Equal(1, closeRequests()));
        Assert.Empty(cut.FindAll(".modal-shell-backdrop"));
    }

    [Theory]
    [InlineData("escape")]
    [InlineData("backdrop")]
    [InlineData("x")]
    [InlineData("button")]
    public async Task ClosingWithoutEdits_DoesNotAsk(string way)
    {
        var (cut, closeRequests) = RenderOpenEditor();
        cut.WaitForAssertion(() => Assert.Single(cut.FindComponents<StandaloneCodeEditor>()));

        await CloseByAsync(cut, way);

        cut.WaitForAssertion(() => Assert.Equal(1, closeRequests()));
        Assert.Empty(cut.FindAll(".modal-shell-backdrop"));
    }

    [Fact]
    public async Task ClosedFromOutsideWhileAsking_DoesNotAskAgainOnTheNextOpen()
    {
        var (cut, _) = RenderOpenEditor();
        await TypeInEditorAsync(cut);
        await CloseByAsync(cut, "escape");

        cut.Render(p => p.Add(x => x.Show, false));
        cut.Render(p => p.Add(x => x.Show, true));

        cut.WaitForAssertion(() => Assert.Single(cut.FindComponents<StandaloneCodeEditor>()));
        Assert.Empty(cut.FindAll(".delete-confirm-backdrop"));
    }

    [Fact]
    public async Task TextTypedWhileASaveRuns_KeepsTheEditorOpen_AndClosingAsks()
    {
        const string saved = "<movie><title>Saved</title></movie>";
        const string typedSince = "<movie><title>Typed since</title></movie>";
        var text = JSInterop.Setup<string>("blazorMonaco.editor.getValue", _ => true);
        text.SetResult(saved);
        JSInterop.Setup<TextModel>("blazorMonaco.editor.getInstanceModel", _ => true).SetResult(new TextModel { Id = "model", Uri = "inmemory://model" });
        var save = new TaskCompletionSource<ConditionalNfoSaveResult>();
        history.SaveIfUnchangedAsync(7, Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(save.Task);
        var (cut, closeRequests) = RenderOpenEditor();
        await TypeInEditorAsync(cut);
        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Save").Click();

        text.SetResult(typedSince);
        await TypeInEditorAsync(cut);
        await cut.InvokeAsync(() => save.SetResult(ConditionalNfoSaveResult.Saved));

        cut.WaitForAssertion(() => Assert.False(cut.FindAll("button").Single(b => b.TextContent.Trim() == "Save").HasAttribute("disabled")));
        Assert.Contains("Saved.", cut.Markup);
        await CloseByAsync(cut, "escape");
        Assert.NotEmpty(cut.FindAll(".delete-confirm-backdrop"));
        Assert.Equal(0, closeRequests());

        // The next save is compared with what the first one wrote.
        cut.Find(".delete-confirm-cancel-btn").Click();
        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Save").Click();
        cut.WaitForAssertion(() => Assert.Equal(1, closeRequests()));
        await history.Received(1).SaveIfUnchangedAsync(7, saved, typedSince, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task EditsUndoneBackToTheFile_CloseWithoutAsking()
    {
        // Monaco makes line endings uniform.
        localLibrary.GetRawNfoAsync("ABC-123", Arg.Any<CancellationToken>()).Returns("<movie>\r\n<title>On disk</title>\n</movie>");
        SetEditorValue("<movie>\r\n<title>On disk</title>\r\n</movie>");
        var (cut, closeRequests) = RenderOpenEditor();
        await TypeInEditorAsync(cut);

        await CloseByAsync(cut, "escape");

        cut.WaitForAssertion(() => Assert.Equal(1, closeRequests()));
        Assert.Empty(cut.FindAll(".modal-shell-backdrop"));
    }

    [Fact]
    public async Task ManualEditsInAConflictReview_AreComparedWithTheProposedNfo()
    {
        const string proposed = "<movie><title>Proposed</title></movie>";
        nfoSync.GenerateProposedNfoAsync(7, Arg.Any<CancellationToken>()).Returns(proposed);
        var text = JSInterop.Setup<string>("blazorMonaco.editor.getValue", _ => true);
        text.SetResult("<movie><title>By hand</title></movie>");
        var closeRequests = 0;
        var cut = Render<NfoEditor>(p => p.Add(x => x.Code, "ABC-123").Add(x => x.MovieId, 7).Add(x => x.OnClose, () => closeRequests++));
        cut.Render(p => p.Add(x => x.ConflictReview, true).Add(x => x.Show, true));
        cut.WaitForAssertion(() => Assert.Single(cut.FindComponents<StandaloneDiffEditor>()));
        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Edit manually").Click();
        await TypeInEditorAsync(cut);

        await CloseByAsync(cut, "escape");
        cut.Find(".delete-confirm-cancel-btn").Click();
        Assert.Equal(0, closeRequests);

        text.SetResult(proposed);
        await CloseByAsync(cut, "escape");
        cut.WaitForAssertion(() => Assert.Equal(1, closeRequests));
    }

    [Fact]
    public void AHistoryThatCantBeLoaded_GoesBackToTheEditor_AndSaysWhy()
    {
        history.GetGenerationsAsync(7, Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("database is locked"));
        var cut = Render<NfoEditor>(p => p.Add(x => x.Code, "ABC-123").Add(x => x.MovieId, 7));
        cut.Render(p => p.Add(x => x.Show, true));

        cut.FindAll("button").Single(b => b.TextContent == "History").Click();

        cut.WaitForAssertion(() => Assert.Equal("Could not load the history: database is locked", cut.Find(".alert-danger").TextContent));
        Assert.Contains("Edit .nfo", cut.Find(".modal-shell-title").TextContent);
        Assert.Equal("<movie><title>On disk</title></movie>", EditorSeed(cut));
    }

    [Fact]
    public async Task AHistoryThatFailsAfterTheEditorWasReopened_ShowsNothing()
    {
        var pending = new TaskCompletionSource<IReadOnlyList<NfoGenerationItem>>();
        history.GetGenerationsAsync(7, Arg.Any<CancellationToken>()).Returns(pending.Task);
        var cut = Render<NfoEditor>(p => p.Add(x => x.Code, "ABC-123").Add(x => x.MovieId, 7));
        cut.Render(p => p.Add(x => x.Show, true));
        cut.FindAll("button").Single(b => b.TextContent == "History").Click();
        cut.Render(p => p.Add(x => x.Show, false));
        cut.Render(p => p.Add(x => x.Show, true));

        await cut.InvokeAsync(() => pending.SetException(new InvalidOperationException("database is locked")));

        Assert.False(Renderer.UnhandledException.IsCompleted);
        Assert.Empty(cut.FindAll(".alert-danger"));
        Assert.Contains("Edit .nfo", cut.Find(".modal-shell-title").TextContent);
    }

    [Fact]
    public void ARestoreThatThrows_SaysWhy_AndReleasesTheButton()
    {
        var generation = new NfoGenerationItem(1, new DateTime(2026, 9, 1, 10, 0, 0, DateTimeKind.Utc), NfoWriteTrigger.ActorSync, "<movie>older</movie>");
        history.GetGenerationsAsync(7, Arg.Any<CancellationToken>()).Returns(new List<NfoGenerationItem> { generation });
        history.RestoreAsync(7, 1, Arg.Any<string>(), Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("database is locked"));
        var cut = Render<NfoEditor>(p => p.Add(x => x.Code, "ABC-123").Add(x => x.MovieId, 7));
        cut.Render(p => p.Add(x => x.Show, true));
        cut.FindAll("button").Single(b => b.TextContent == "History").Click();

        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Restore this version").Click();

        Assert.Equal("Could not restore the version: database is locked", cut.Find(".alert-danger").TextContent);
        Assert.False(cut.FindAll("button").Single(b => b.TextContent.Trim() == "Restore this version").HasAttribute("disabled"));
    }

    [Fact]
    public void AnImportThatThrows_SaysWhy_AndReleasesTheButton()
    {
        nfoSync.GenerateProposedNfoAsync(7, Arg.Any<CancellationToken>()).Returns("<movie><title>Proposed</title></movie>");
        nfoSync.ImportMovieNfoAsync(7, Arg.Any<string>(), Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("database is locked"));
        var cut = Render<NfoEditor>(p => p.Add(x => x.Code, "ABC-123").Add(x => x.MovieId, 7).Add(x => x.ConflictReview, true));
        cut.Render(p => p.Add(x => x.Show, true));

        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Import from .nfo").Click();

        Assert.Equal("Could not import the .nfo: database is locked", cut.Find(".alert-danger").TextContent);
        Assert.False(cut.FindAll("button").Single(b => b.TextContent.Trim() == "Import from .nfo").HasAttribute("disabled"));
    }
}
