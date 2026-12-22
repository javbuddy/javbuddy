using Javbuddy.Services.ClipExport;
using Javbuddy.Services.Scenes;

namespace Javbuddy.Components.Shared;

/// <summary>ClipEditor's clip downloads: cuts a clip's saved range, then hands it to the browser. One at a time per editor.</summary>
/// <param name="render">The editor's StateHasChanged, to show the spinner while the clip is cut.</param>
public sealed class ClipEditorExport(IClipExportService clipExport, ClipEditorPlayer player, ClipEditorState state, Action render)
{
    private readonly CancellationTokenSource cts = new();

    public bool IsAvailable => clipExport.IsAvailable;

    /// <summary>The clip being cut, if any.</summary>
    public (ClipKind Kind, int Id)? Exporting { get; private set; }

    // The button spins while the clip is cut; then the browser's own download takes over, so success shows no message.
    public async Task ExportAsync(ClipKind kind, int id)
    {
        if (Exporting is not null || state.Disposed) return;
        Exporting = (kind, id);
        state.Error = null;
        render();
        try
        {
            var result = await clipExport.PrepareAsync(kind, id, cts.Token);
            if (state.Disposed) return;
            if (result is not { Success: true, DownloadUrl: { } url })
            {
                state.Error = $"Download failed: {result.Error}";
            }
            else if (!await player.DownloadAsync(url))
            {
                state.Error = "Download failed: the page couldn't start the download. Reload it and try again.";
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
            // The editor or page is gone; a clip already prepared expires unclaimed.
        }
        finally
        {
            Exporting = null;
        }
    }

    /// <summary>Closing the editor (the next movie, the player modal) cancels the cut: ffmpeg is stopped and its
    /// temp file deleted.</summary>
    public Task CancelAsync() => cts.CancelAsync();
}
