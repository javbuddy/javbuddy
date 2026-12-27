using Bunit;
using Javbuddy.Models;
using Javbuddy.Services.SceneMedia;
using Javbuddy.Services.Scenes;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using NSubstitute;

namespace Javbuddy.Tests.Components.Shared;

/// <summary>What ClipEditor tears down when it closes, and which late results it drops.</summary>
public class ClipEditorLifecycleTests : ClipEditorTestBase
{
    [Fact]
    public async Task Closing_RemovesItsShortcutsFirst_ThenItsTopBlockWatch_ByTheirOwnKeys()
    {
        var cut = RenderClipEditor(shortcuts: true);
        cut.WaitForAssertion(() => Assert.Contains(module.Invocations, i => i.Identifier == "watchTopFit"));
        var shortcutKey = Assert.Single(module.Invocations, i => i.Identifier == "initShortcuts").Arguments[0];
        var topFitKey = Assert.Single(module.Invocations, i => i.Identifier == "watchTopFit").Arguments[1];

        await cut.InvokeAsync(() => cut.Instance.DisposeAsync().AsTask());

        var teardown = module.Invocations.Where(i => i.Identifier is "disposeShortcuts" or "unwatchTopFit").ToList();
        Assert.Equal(["disposeShortcuts", "unwatchTopFit"], teardown.Select(i => i.Identifier));
        Assert.Equal([shortcutKey, topFitKey], teardown.Select(i => i.Arguments[0]));
    }

    [Fact]
    public async Task ChaptersFoundForThePreviousMovie_AreNotOffered()
    {
        var otherMovieId = (await factory.AddAsync(new Movie { Code = "ABC-124", MediaDurationSeconds = 3600 })).Id;
        var probe = new TaskCompletionSource<FileChapters?>();
        chapterImport.GetFileChaptersAsync(movieId, Arg.Any<CancellationToken>()).Returns(probe.Task);
        chapterImport.GetFileChaptersAsync(otherMovieId, Arg.Any<CancellationToken>()).Returns((FileChapters?)null);
        var cut = RenderClipEditor();
        cut.WaitForElement(".scene-editor-empty");

        cut.Render(p => p.Add(x => x.MovieId, otherMovieId));
        cut.WaitForAssertion(() => chapterImport.Received(1).GetFileChaptersAsync(otherMovieId, Arg.Any<CancellationToken>()));
        await cut.InvokeAsync(() => probe.SetResult(new FileChapters("a.mp4", [new(0, 60, "One")])));
        cut.Render();

        Assert.Empty(cut.FindAll(".scene-editor-import-btn"));
    }

    [Fact]
    public async Task AMediaReload_OvertakenByAFullReload_IsDropped()
    {
        await sceneService.AddSceneAsync(movieId, 600, null, "Bath");
        var clipsSpy = Substitute.For<IMovieClipService>();
        clipsSpy.GetClipsAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(ci => clipService.GetClipsAsync(ci.ArgAt<int>(0)));
        Services.AddSingleton(clipsSpy);
        var cut = RenderClipEditor();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".scene-editor-item")));

        // The media reload reads the one scene, then waits while a full reload picks up a second.
        var stale = await clipService.GetClipsAsync(movieId);
        var gate = new TaskCompletionSource();
        var reading = new TaskCompletionSource();
        var held = false;
        clipsSpy.GetClipsAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(async ci =>
        {
            if (held) return await clipService.GetClipsAsync(ci.ArgAt<int>(0));
            held = true;
            reading.SetResult();
            await gate.Task;
            return stale;
        });
        RaiseGenerated();
        await reading.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await sceneService.AddSceneAsync(movieId, 1200, null, "Bed");
        await cut.InvokeAsync(() => cut.Instance.RefreshAsync());
        Assert.Equal(2, cut.FindAll(".scene-editor-item").Count);

        await cut.InvokeAsync(gate.SetResult);

        Assert.Equal(2, cut.FindAll(".scene-editor-item").Count);
    }

    private void RaiseGenerated()
    {
        var field = typeof(SceneMediaQueue).GetField(nameof(SceneMediaQueue.Generated), System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        ((Action<int>?)field.GetValue(mediaQueue))?.Invoke(movieId);
    }

    // The import arrives while the editor's disposal waits for its shortcuts' removal.
    [Fact]
    public async Task Dispose_WhileTheHoverScriptLoads_BindsNoHoverPreviews()
    {
        var js = new HeldJsRuntime("ClipCard.razor.js", "disposeShortcuts");
        Services.AddSingleton<IJSRuntime>(js);
        var cut = RenderClipEditor(shortcuts: true);
        cut.WaitForAssertion(() => Assert.Contains(js.Calls, c => c.EndsWith("ClipCard.razor.js", StringComparison.Ordinal)));

        var disposing = cut.InvokeAsync(() => cut.Instance.DisposeAsync().AsTask());
        Assert.Contains("disposeShortcuts", js.Calls);
        await cut.InvokeAsync(js.Answers["ClipCard.razor.js"].SetResult);
        await cut.InvokeAsync(js.Answer);
        await disposing;

        Assert.DoesNotContain("bindHoverPreviews", js.Calls);
    }
}
