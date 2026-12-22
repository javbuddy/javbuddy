using Javbuddy.Services.Scenes;

namespace Javbuddy.Components.Shared;

/// <summary>ClipEditor's offer to import the video file's own chapters while the movie has no scenes.</summary>
/// <param name="renderAsync">Re-renders the editor once a probe finished.</param>
public sealed class ClipEditorChapters(ISceneChapterImportService chapterImport, ClipEditorState state, Func<Task> renderAsync)
{
    private bool probed;

    /// <summary>The file's chapters, once probed.</summary>
    public FileChapters? Found { get; private set; }

    /// <summary>Forgets the last movie's chapters.</summary>
    public void Reset()
    {
        Found = null;
        probed = false;
    }

    /// <summary>Starts looking for chapters, once per movie and only while it has no scenes.</summary>
    public void ProbeIfNoScenes()
    {
        if (state.Scenes.Count > 0 || probed) return;
        probed = true;
        _ = ProbeAsync(state.MovieId);
    }

    // In the background: ffprobe over a network share can take a moment, and the scene list
    // shouldn't wait for it.
    private async Task ProbeAsync(int movieId)
    {
        FileChapters? found;
        try
        {
            found = await chapterImport.GetFileChaptersAsync(movieId);
        }
        catch (Exception)
        {
            // Optional convenience; an unreadable file just means no import offer.
            return;
        }

        if (state.Disposed || movieId != state.MovieId) return;
        Found = found;
        await renderAsync();
    }

    public Task ImportAsync() =>
        state.RunAsync(async () =>
        {
            var result = await chapterImport.ImportFileChaptersAsync(state.MovieId);
            return (result.Success, result.ErrorMessage, false);
        });
}
