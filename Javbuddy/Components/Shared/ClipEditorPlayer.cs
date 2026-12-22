using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace Javbuddy.Components.Shared;

/// <summary>ClipEditor's browser side: the ClipEditor.razor.js module and through it the host's
/// <c>&lt;video&gt;</c> (seek, play a clip, current time), the playhead shortcuts, the pinned top block, the
/// rows' hover previews and a clip's download. The editor owns the instance and disposes it.</summary>
/// <param name="js">The circuit's JS runtime.</param>
/// <param name="editor">Whose [JSInvokable] methods <paramref name="shortcutBindings"/> name.</param>
/// <param name="shortcutBindings">Key ("m", or "shift+m") to method name; see PlayheadShortcuts.</param>
public sealed class ClipEditorPlayer(IJSRuntime js, ClipEditor editor, IReadOnlyDictionary<string, string> shortcutBindings) : IAsyncDisposable
{
    private readonly PlayheadShortcuts<ClipEditor> shortcuts = new(editor, shortcutBindings);
    private readonly string topFitKey = Guid.NewGuid().ToString("N");
    private IJSObjectReference? jsModule;
    private IJSObjectReference? hoverModule;
    private IJSObjectReference? hoverPreviews;

    /// <summary>The editor's parameters of the same names, kept current by it.</summary>
    public string VideoSelector { get; set; } = string.Empty;
    public double? DurationSeconds { get; set; }

    /// <summary>Registers or removes the shortcuts when <paramref name="enable"/> changed.</summary>
    public Task SyncShortcutsAsync(bool enable) => shortcuts.SyncAsync(GetModuleAsync, enable, VideoSelector);

    /// <summary>Starts what watches the rendered editor; call once, after its first render.</summary>
    public async Task WatchAsync(ElementReference topBlock, ElementReference editorElement)
    {
        if (await GetModuleAsync() is not { } module) return;
        try
        {
            await module.InvokeVoidAsync("watchTopFit", topBlock, topFitKey);
            // A hovered scene row plays its preview in the browser, so hovering costs no round trip.
            hoverModule = await js.InvokeAsync<IJSObjectReference>("import", "./Components/Shared/ClipCard.razor.js");
            hoverPreviews = await hoverModule.InvokeAsync<IJSObjectReference>("bindHoverPreviews", editorElement, ".scene-editor-item");
        }
        catch (JSDisconnectedException)
        {
        }
    }

    public Task SeekToAsync(double seconds) => InvokePlayerAsync("seek", seconds);

    public Task PlayClipAsync(double startSeconds, double endSeconds) => InvokePlayerAsync("playClip", startSeconds, endSeconds);

    private async Task InvokePlayerAsync(string function, params object[] args)
    {
        try
        {
            if (await GetModuleAsync() is { } module)
            {
                await module.InvokeAsync<bool>(function, [VideoSelector, .. args]);
            }
        }
        catch (JSDisconnectedException)
        {
        }
    }

    /// <summary>The player's time, clamped to the movie's duration, or null when it isn't playing.</summary>
    public async Task<double?> CurrentTimeAsync()
    {
        try
        {
            if (await GetModuleAsync() is not { } module) return null;
            var time = await module.InvokeAsync<double?>("currentTime", VideoSelector);
            return time is { } t ? Clamp(t) : null;
        }
        catch (JSDisconnectedException)
        {
            return null;
        }
    }

    public double Clamp(double seconds) =>
        DurationSeconds is { } duration ? Math.Min(seconds, duration) : seconds;

    /// <summary>Starts the browser's download of <paramref name="url"/>; false when the module can't be loaded.
    /// A page that went away meanwhile isn't a failure: nobody is left to tell.</summary>
    public async Task<bool> DownloadAsync(string url)
    {
        if (await GetModuleAsync() is not { } module) return false;
        try
        {
            await module.InvokeVoidAsync("download", url);
        }
        catch (JSDisconnectedException)
        {
        }
        return true;
    }

    /// <summary>The JS module, or null when it can't be loaded (circuit gone, script error) — player
    /// features then quietly do nothing rather than failing the circuit.</summary>
    private async Task<IJSObjectReference?> GetModuleAsync()
    {
        try
        {
            return jsModule ??= await js.InvokeAsync<IJSObjectReference>("import", "./Components/Shared/ClipEditor.razor.js");
        }
        catch (Exception ex) when (ex is JSDisconnectedException or JSException)
        {
            return null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await shortcuts.DisposeAsync(jsModule);
        try
        {
            if (hoverPreviews is not null)
            {
                await hoverPreviews.InvokeVoidAsync("unbind");
                await hoverPreviews.DisposeAsync();
            }
            if (hoverModule is not null) await hoverModule.DisposeAsync();
            if (jsModule is not null)
            {
                await jsModule.InvokeVoidAsync("unwatchTopFit", topFitKey);
                await jsModule.DisposeAsync();
            }
        }
        catch (JSDisconnectedException)
        {
        }
    }
}
