using Javbuddy.Data;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.LocalLibrary;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Movies;

/// <summary>Resolves the local video file the player streams for a movie, so playback
/// works without Jellyfin. The movie's main file (see MovieVideoFiles) or one of its versions,
/// and only when it lies inside a configured library root — the stream endpoint never takes a path from the request.</summary>
public interface IMovieStreamService
{
    /// <summary>Full path of the movie's main local video file, or null when there's none or it
    /// resolves outside every library root.</summary>
    Task<string?> GetMainFilePathAsync(int movieId, CancellationToken ct = default);

    /// <summary>Full path of one of the movie's versions, or null when fileId isn't one
    /// of the movie's files, isn't on disk, or resolves outside every library root.</summary>
    Task<string?> GetFilePathAsync(int movieId, int fileId, CancellationToken ct = default);

    /// <summary>The VR / 3D format (see <see cref="VrFormat"/>) of the version <paramref name="fileId"/>, or of
    /// the movie's main file when null; null for flat video or an unknown file.</summary>
    Task<string?> GetVrTypeAsync(int movieId, int? fileId = null, CancellationToken ct = default);

    /// <summary>The movie's versions the player can switch between, primary first.</summary>
    Task<IReadOnlyList<MovieVersionOption>> GetVersionsAsync(int movieId, CancellationToken ct = default);
}

/// <summary>One of a movie's versions in the player's picker.</summary>
public sealed record MovieVersionOption(int FileId, string Label, bool IsPrimary, bool PlaysInNoBrowser = false);

public sealed class MovieStreamService(IDbContextFactory<AppDbContext> dbFactory, ILibraryFolderResolver folderResolver) : IMovieStreamService
{
    /// <summary>The stream URL for a movie: its main file, or the version fileId.</summary>
    public static string StreamUrl(int movieId, int? fileId = null) =>
        fileId is null ? $"/stream/movies/{movieId}" : $"/stream/movies/{movieId}?fileId={fileId}";

    /// <summary><see cref="StreamUrl"/> for a player in the page, with the version of the file at <paramref name="path"/> in
    /// it: a browser replays a video it has in memory for the same URL without asking the server, so a file rewritten in
    /// place (scenes removed, B-frames repaired, chapters written) needs another one. The endpoint ignores the value.</summary>
    public static string PlayerUrl(int movieId, string path, int? fileId = null)
    {
        var url = StreamUrl(movieId, fileId);
        var file = FileOnDisk(path);
        return file.Exists ? $"{url}{(fileId is null ? '?' : '&')}v={FileVersion(file)}" : url;
    }

    /// <summary>The file that is streamed for <paramref name="path"/>: the one a symbolic link points to, as the link itself keeps
    /// its time and size when that file is rewritten.</summary>
    public static FileInfo FileOnDisk(string path) => LibraryFile.Resolve(new FileInfo(path));

    /// <summary>Changes whenever the file (see <see cref="FileOnDisk"/>) is rewritten; also the stream's ETag.</summary>
    public static string FileVersion(FileInfo file) => $"{file.LastWriteTimeUtc.Ticks:x}-{file.Length:x}";

    public async Task<string?> GetMainFilePathAsync(int movieId, CancellationToken ct = default) =>
        await InsideRootsAsync(await MovieVideoFiles.FindMainAsync(dbFactory, folderResolver, movieId, ct), ct);

    public async Task<string?> GetFilePathAsync(int movieId, int fileId, CancellationToken ct = default) =>
        await InsideRootsAsync(await MovieVideoFiles.FindAsync(dbFactory, folderResolver, movieId, fileId, ct), ct);

    public async Task<string?> GetVrTypeAsync(int movieId, int? fileId = null, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var files = db.MovieFiles.AsNoTracking().Where(f => f.MovieId == movieId);
        if (fileId is { } id) return await files.Where(f => f.Id == id).Select(f => f.VrType).FirstOrDefaultAsync(ct);

        // The main file is the primary version (see MovieVideoFiles.FindMainAsync), else the first by name.
        var main = (await files.Select(f => new { f.FileName, f.IsPrimary, f.VrType }).ToListAsync(ct))
            .MainFirst(f => f.IsPrimary, f => f.FileName)
            .FirstOrDefault();
        return main is not null
            ? main.VrType
            : await db.Movies.AsNoTracking().Where(m => m.Id == movieId).Select(m => m.VrType).FirstOrDefaultAsync(ct);
    }

    public async Task<IReadOnlyList<MovieVersionOption>> GetVersionsAsync(int movieId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var files = await db.MovieFiles.AsNoTracking().Where(f => f.MovieId == movieId).ToListAsync(ct);
        return files
            .MainFirst()
            .Select(f => new MovieVersionOption(f.Id, MovieVersionParser.FormatVersionLabel(f), f.IsPrimary,
                BrowserPlayback.UnplayableFormat(f.ContainerFormat, f.VideoCodec) is not null))
            .ToList();
    }

    private async Task<string?> InsideRootsAsync(MovieVideoFile? file, CancellationToken ct)
    {
        if (file is null) return null;

        var roots = await folderResolver.GetRootPathsAsync(ct);
        return PathContainment.IsInsideAny(file.Path, roots) ? Path.GetFullPath(file.Path) : null;
    }

    /// <summary>The Content-Type a video file is served with, by extension. Browsers sniff the
    /// container themselves, so this only needs to be close enough for them to try.</summary>
    public static string ContentType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".mp4" or ".m4v" => "video/mp4",
        ".mkv" => "video/x-matroska",
        ".webm" => "video/webm",
        ".mov" => "video/quicktime",
        ".avi" => "video/x-msvideo",
        ".wmv" => "video/x-ms-wmv",
        ".ts" => "video/mp2t",
        _ => "application/octet-stream",
    };
}
