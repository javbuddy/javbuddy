using Javbuddy.Services.Nfo;

namespace Javbuddy.Services.LocalLibrary;

/// <summary>Finds, reads, creates and overwrites the .nfo in a movie's local folder. Every write goes through
/// <see cref="NfoFileWriter"/>.</summary>
public interface ILocalNfoStore
{
    /// <summary>Returns the raw text of the movie's .nfo file, or null if no local folder/.nfo
    /// was found or it can't be read. Throws <see cref="NfoEncodingException"/> when its encoding isn't certain:
    /// saving a wrong guess would destroy the text.</summary>
    Task<string?> GetRawNfoAsync(string code, CancellationToken ct = default);

    /// <summary>Creates "{code}.nfo" in the movie's local folder when it has no .nfo at all. Returns false (changing
    /// nothing) when the folder isn't found, an .nfo already exists, or the folder isn't writable.</summary>
    Task<bool> CreateNfoAsync(string code, string content, CancellationToken ct = default);

    /// <summary>Overwrites the movie's local .nfo file with the given text, via NfoFileWriter (atomic
    /// swap), only while it still holds <paramref name="expectedContent"/>. Only ever called explicitly by the
    /// user (never automatically) — this does not re-parse/refresh the movie's stored metadata; that stays a
    /// separate, deliberate "Local" refresh. The caller keeps the replaced text (see NfoHistoryService).</summary>
    Task<ConditionalNfoSaveResult> SaveRawNfoIfUnchangedAsync(
        string code,
        string expectedContent,
        string content,
        CancellationToken ct = default);

    /// <summary>Finds the movie's local .nfo file and extracts rich actor metadata without probing
    /// video streams or scanning artwork. Returns an empty list if no local folder/.nfo was found
    /// or the .nfo can't be read.</summary>
    Task<List<LocalActorMetadata>> GetMovieActorsAsync(string code, CancellationToken ct = default);

    /// <summary>Resolves the on-disk file path to the movie's .nfo file if one exists, or null if not found.</summary>
    Task<string?> ResolveNfoFilePathAsync(string code, CancellationToken ct = default);

    /// <summary>Whether <see cref="ResolveNfoFilePathAsync"/> finding nothing leaves open that the movie has an .nfo: its folder
    /// can't be read, or wasn't found while one it may be in can't be or is offline. <paramref name="unreachableFolders"/> is only
    /// asked for a movie whose folder wasn't found.</summary>
    Task<bool> MayHaveUnseenNfoAsync(MovieLocation movie, Func<Task<UnreachableFolders>> unreachableFolders, CancellationToken ct = default);

    /// <summary>The library folders that are offline now, for <see cref="MayHaveUnseenNfoAsync"/>: those that matter to
    /// <paramref name="movie"/>, or all of them, for a run over many movies.</summary>
    Task<UnreachableFolders> FindUnreachableFoldersAsync(MovieLocation? movie, CancellationToken ct = default);
}

public enum ConditionalNfoSaveResult
{
    Saved,
    FileChanged,
    NotFoundOrUnwritable,
}

public sealed class LocalNfoStore(ILibraryFolderResolver folderResolver, ILogger<LocalNfoStore> logger) : ILocalNfoStore
{
    public async Task<string?> GetRawNfoAsync(string code, CancellationToken ct = default)
    {
        var folder = await folderResolver.ResolveMovieFolderPathAsync(code, ct);
        if (folder is null) return null;

        var nfoPath = MovieFolderFiles.FindNfoFile(folder, code);
        if (nfoPath is null) return null;

        try
        {
            return await NfoText.ReadAsync(nfoPath, ct);
        }
        catch (Exception ex) when (ex is (IOException or UnauthorizedAccessException) and not NfoEncodingException)
        {
            logger.LogWarning(ex, "Failed to read .nfo {Path}", nfoPath);
            return null;
        }
    }

    public async Task<bool> CreateNfoAsync(string code, string content, CancellationToken ct = default)
    {
        var folder = await folderResolver.ResolveMovieFolderPathAsync(code, ct);
        if (folder is null || MovieFolderFiles.FindNfoFile(folder, code) is not null) return false;

        try
        {
            return await NfoFileWriter.CreateTextAsync(Path.Combine(folder, code + ".nfo"), content, ct);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Failed to create .nfo for {Code} in {Folder}", code, folder);
            return false;
        }
    }

    public async Task<ConditionalNfoSaveResult> SaveRawNfoIfUnchangedAsync(
        string code,
        string expectedContent,
        string content,
        CancellationToken ct = default)
    {
        var folder = await folderResolver.ResolveMovieFolderPathAsync(code, ct);
        if (folder is null)
        {
            logger.LogWarning("Cannot save .nfo for {Code}: movie folder not found", code);
            return ConditionalNfoSaveResult.NotFoundOrUnwritable;
        }

        var nfoPath = MovieFolderFiles.FindNfoFile(folder, code);
        if (nfoPath is null)
        {
            logger.LogWarning("Cannot save .nfo for {Code}: no .nfo file in {Folder}", code, folder);
            return ConditionalNfoSaveResult.NotFoundOrUnwritable;
        }

        try
        {
            var result = await NfoFileWriter.WriteTextAsync(nfoPath, content, expectedContent, ct);
            if (result.Status is NfoWriteStatus.ReadOnly or NfoWriteStatus.NotFound)
            {
                logger.LogWarning("Did not save .nfo {Path}: {Status}", nfoPath, result.Status);
            }
            return result.Status switch
            {
                NfoWriteStatus.Saved => ConditionalNfoSaveResult.Saved,
                NfoWriteStatus.FileChanged => ConditionalNfoSaveResult.FileChanged,
                _ => ConditionalNfoSaveResult.NotFoundOrUnwritable,
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Failed to write .nfo {Path}", nfoPath);
            return ConditionalNfoSaveResult.NotFoundOrUnwritable;
        }
    }

    public async Task<string?> ResolveNfoFilePathAsync(string code, CancellationToken ct = default)
    {
        var folder = await folderResolver.ResolveMovieFolderPathAsync(code, ct);
        if (folder is null) return null;
        return MovieFolderFiles.FindNfoFile(folder, code);
    }

    public async Task<UnreachableFolders> FindUnreachableFoldersAsync(MovieLocation? movie, CancellationToken ct = default) =>
        new(movie is null ? await folderResolver.GetUnreachableFoldersAsync(ct) : await folderResolver.GetUnreachableFoldersAsync([movie], ct));

    public async Task<bool> MayHaveUnseenNfoAsync(MovieLocation movie, Func<Task<UnreachableFolders>> unreachableFolders, CancellationToken ct = default)
    {
        if (await folderResolver.ResolveMovieFolderPathAsync(movie.Code, ct) is not { } folder)
        {
            return (await folderResolver.ListUnreadableFoldersAsync(ct)).Count > 0
                || (await unreachableFolders()).MayHide(movie.Root, movie.GroupFolder);
        }

        try
        {
            MovieFolderFiles.EnsureReadable(folder);
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    public async Task<List<LocalActorMetadata>> GetMovieActorsAsync(string code, CancellationToken ct = default)
    {
        var folder = await folderResolver.ResolveMovieFolderPathAsync(code, ct);
        if (folder is null) return [];

        var nfoPath = MovieFolderFiles.FindNfoFile(folder, code);
        if (nfoPath is null) return [];

        var (metadata, error) = await LocalNfoParser.ParseAsync(nfoPath, ct);
        if (metadata is null) logger.LogDebug("No actors read from {Path}: {Error}", nfoPath, error);
        return metadata?.Actors ?? [];
    }
}
