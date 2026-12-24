using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.Images;
using Javbuddy.Services.MediaInfo;
using Javbuddy.Services.Movies;
using Javbuddy.Services.SceneMedia;
using Javbuddy.Services.Tags;
using Javbuddy.Services.Trickplay;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.LocalLibrary;

/// <summary>Applies what a movie's local folder holds to the movie in the database: .nfo metadata, video files and their
/// technical info, subtitle and trailer flags, and the image signature.</summary>
public interface IMovieLocalRefreshService
{
    /// <summary>Runs the same "look up local .nfo/artwork, apply onto Movie.Meta*, save" flow
    /// MovieDetail.razor's local-refresh button uses, keyed by movie id — shared with
    /// TorrentSortService so a successful organize can immediately refresh local metadata without
    /// duplicating the mapper call. With an .nfo that can't be read it still succeeds, since the
    /// files are there: the stored metadata is kept and the result's message says why.</summary>
    Task<OperationResult> RefreshLocalMetadataAsync(int movieId, CancellationToken ct = default);

    /// <summary>Runs only the MediaInfo technical probe against the movie's local video file and
    /// saves the result — unlike RefreshLocalMetadataAsync, this never touches descriptive
    /// metadata (title, plot, actresses, ...) or crops the poster. Used by LibraryRescanTask so
    /// rescanning technical info for an existing library can't silently overwrite metadata already
    /// sourced from javinizer-go with whatever a local .nfo file happens to contain.</summary>
    Task<OperationResult> RefreshMediaInfoOnlyAsync(int movieId, CancellationToken ct = default);

    /// <summary>Recomputes just the sidecar-subtitle-file flag (see HasSubtitleFile) for a movie's
    /// local folder — nothing else. Deliberately separate from RefreshMediaInfoOnlyAsync: a
    /// subtitle file can be dropped into an already-fully-probed movie's folder at any time, so
    /// LibraryRescanTask needs to recheck it on every run for every Got movie, not just the ones
    /// still eligible for a MediaInfo retry (MediaScannedAt null / MediaScanError set) — this is a
    /// cheap directory listing, not the MediaInfoLib native call RefreshMediaInfoOnlyAsync makes, so
    /// redoing it unconditionally is fine.</summary>
    Task<OperationResult> RefreshSubtitleFlagOnlyAsync(int movieId, CancellationToken ct = default);

    /// <summary>Recomputes just the trailer-file flag (see HasTrailerFile) for a movie's local
    /// folder — nothing else. Same reasoning as RefreshSubtitleFlagOnlyAsync: a trailer file can be
    /// added or removed from an already-fully-probed movie's folder at any time, so LibraryRescanTask
    /// needs to recheck it on every run for every Got movie, independent of MediaInfo's retry gate.
    /// Cheap directory listing, not the MediaInfoLib native call.</summary>
    Task<OperationResult> RefreshTrailerFlagOnlyAsync(int movieId, CancellationToken ct = default);

    /// <summary>Re-parses and re-applies just the descriptive .nfo-sourced fields (see
    /// LocalLibraryMetadataMapper.ApplyDescriptiveMetadata) when the .nfo file's last-write time
    /// has moved on from what's stored on Movie.MediaNfoLastWriteUtc — and logs a debug message
    /// when it does. The very first observation for a movie (stored value still null) only
    /// establishes the baseline and never applies/logs: without that guard, rolling this out to
    /// an existing library would re-apply local .nfo content over every movie's current metadata
    /// in one pass, even where that metadata is better sourced from javinizer-go.</summary>
    Task<OperationResult> RefreshLocalMetadataIfNfoChangedAsync(int movieId, CancellationToken ct = default);

    /// <summary>Recomputes the movie's poster/fanart/extrafanart signature (see
    /// MovieFolderFiles.ComputeImagesSignature) and logs a debug message when it differs from
    /// Movie.MediaImagesSignature — same null-baseline-only-on-first-observation guard as
    /// RefreshLocalMetadataIfNfoChangedAsync. Detection only: actually recaching a changed image is
    /// ImageCacheTask's job, decoupled and already driven by its own per-image
    /// size/last-write-time freshness check.</summary>
    Task<OperationResult> SyncImagesSignatureAsync(int movieId, CancellationToken ct = default);

    /// <summary>Runs the subtitle-flag, trailer-flag, .nfo-change and image-signature checks in one
    /// pass, resolving the movie's folder once — what the rescan uses instead of the four separate
    /// operations above, which each resolve it again.</summary>
    Task<OperationResult> RefreshFolderStateAsync(int movieId, CancellationToken ct = default);
}

public class MovieLocalRefreshService(
    IDbContextFactory<AppDbContext> dbFactory,
    ILibraryFolderResolver folderResolver,
    ILocalLibraryClient localLibraryClient,
    IMediaInfoProber mediaInfoProber,
    ILogger<MovieLocalRefreshService> logger,
    ITrickplayTrigger trickplayTrigger,
    IMainVideoChangeHandler mainVideoChanged) : IMovieLocalRefreshService
{
    public Task<OperationResult> RefreshLocalMetadataAsync(int movieId, CancellationToken ct = default) =>
        MovieConcurrency.RunAsync(() => RefreshLocalMetadataCoreAsync(movieId, ct));

    private async Task<OperationResult> RefreshLocalMetadataCoreAsync(int movieId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var movie = await db.Movies.FindAsync(new object[] { movieId }, ct);
        if (movie is null || string.IsNullOrWhiteSpace(movie.Code))
        {
            return new OperationResult(false, "Movie not found.");
        }

        // This method refreshes technical information immediately below. Avoid probing the same
        // files once while discovering local metadata and again while synchronizing MovieFiles.
        var result = await localLibraryClient.TryGetMetadataAsync(movie.Code, ct, includeMediaInfo: false);
        if (!result.Found || result.Metadata is null)
        {
            return new OperationResult(false, result.ErrorMessage ?? "No local folder found for this code.");
        }

        if (result.FolderPath is not null)
        {
            var posterPath = Path.Combine(result.FolderPath, "poster.jpg");
            if (File.Exists(posterPath))
            {
                await ImageConverter.EnsureLocalPosterCroppedAsync(posterPath, ct);
            }
        }

        LocalLibraryMetadataMapper.Apply(movie, result.Metadata);
        await MovieActorAssociation.SynchronizeAsync(db, movie, ct);
        if (result.Metadata.HasNfoMetadata)
        {
            await TagNormalization.ApplyToMovieAsync(db, movie, result.Metadata.Genres, ct);
        }
        await db.SaveChangesAsync(ct);
        await RefreshMediaInfoOnlyAsync(movieId, ct);

        // The video was probed just now (the .nfo was applied without a probe), so a runtime the .nfo lacks can
        // be taken from its duration. Re-applying the .nfo above blanks one filled earlier.
        await db.Entry(movie).ReloadAsync(ct);
        LocalLibraryMetadataMapper.FillMissingRuntimeFromMedia(movie, result.Metadata);
        await db.SaveChangesAsync(ct);
        return new OperationResult(true, result.Metadata.NfoReadError is { } error ? $"The .nfo couldn't be read ({error}), so the stored metadata was kept." : null);
    }

    public Task<OperationResult> RefreshMediaInfoOnlyAsync(int movieId, CancellationToken ct = default) =>
        MovieConcurrency.RunAsync(() => RefreshMediaInfoOnlyCoreAsync(movieId, ct));

    private async Task<OperationResult> RefreshMediaInfoOnlyCoreAsync(int movieId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var movie = await db.Movies
            .Include(m => m.MovieFiles)
            .FirstOrDefaultAsync(m => m.Id == movieId, ct);
        if (movie is null || string.IsNullOrWhiteSpace(movie.Code))
        {
            return new OperationResult(false, "Movie not found.");
        }

        var (root, folder) = await folderResolver.ResolveMovieFolderWithRootAsync(movie.Code, ct);
        if (folder is null)
        {
            return new OperationResult(false, "No local folder found for this code.");
        }

        movie.LocalRootPath = root;
        movie.LocalGroupFolder = LibraryFolderResolver.GetGroupFolder(root, folder);
        // Read before any file row is changed.
        var previousMain = ClipMediaSource.From(movie.MovieFiles);

        // Independent of whether a video file resolves below — sidecar subtitle/trailer file
        // presence is a property of the folder's contents, not coupled to the video probe's own outcome.
        movie.MediaHasSubtitleFile = MovieFolderFiles.HasSubtitleFile(folder);
        movie.MediaHasTrailerFile = MovieFolderFiles.HasTrailerFile(folder);

        var videoPaths = MovieVersionParser.FindVideoFiles(folder);
        if (videoPaths.Count == 0)
        {
            // The drive went away since the folder was found: that says nothing about the movie's files.
            if (!Directory.Exists(folder)) return new OperationResult(false, "No local folder found for this code.");

            // The movie's folder exists but has no video file yet — expected for a "Got" movie
            // whose file hasn't actually been placed, not a transient probe failure. Recording it
            // as a warning (not MediaScanError) settles LibraryRescanTask's retry filter on this
            // movie instead of retrying it every single scheduled run forever.
            const string warning = "No video file found in the local folder.";
            movie.MediaScannedAt = DateTime.UtcNow;
            movie.MediaScanError = null;
            movie.MediaScanWarning = warning;
            movie.FileCount = 0;
            movie.LocalFileSizeBytes = null;
            movie.MediaVideoFileName = null;
            movie.VrType = null;
            // Decided here, while the rows still say why the movie is Decensored.
            movie.ContentType = ContentTypeForNewVersion(movie);
            if (movie.MovieFiles.Count > 0)
            {
                db.MovieFiles.RemoveRange(movie.MovieFiles);
            }
            await mainVideoChanged.RecordPreviousFileAsync(movieId, previousMain, default, ct);
            await db.SaveChangesAsync(ct);
            await mainVideoChanged.OnMovieFilesChangedAsync(movieId, previousMain, pickedByUser: false, ct);
            return new OperationResult(false, warning);
        }

        var diskFileInfos = new List<(string Path, string FileName, FileInfo Info)>();
        foreach (var path in videoPaths)
        {
            try
            {
                var info = new FileInfo(path);
                diskFileInfos.Add((path, Path.GetFileName(path), info));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new OperationResult(false, "Could not read the video file.");
            }
        }

        // Set once, on first observation, and never touched again below — see Movie.FileAddedAt's
        // doc comment for why this must survive later probes of the same movie (a video-file
        // upgrade/replacement shouldn't reset when the movie was originally added).
        if (movie.FileAddedAt is null && diskFileInfos.Count > 0)
        {
            movie.FileAddedAt = diskFileInfos.Min(d => d.Info.CreationTimeUtc);
            await db.SaveChangesAsync(ct);
        }

        var diskFileMap = diskFileInfos.ToDictionary(d => d.FileName, StringComparer.OrdinalIgnoreCase);
        var existingFileMap = movie.MovieFiles.ToDictionary(f => f.FileName, StringComparer.OrdinalIgnoreCase);

        // Cheap pre-check before the expensive native probe below: skip re-probing a movie whose
        // files match existing files, none were added or removed, and each file's size and last-write
        // time haven't moved since a successful probe.
        var countsMatch = movie.MovieFiles.Count == diskFileInfos.Count;

        // A file probed by an older MediaInfoProber.ProbeRevision is probed once more to fill the new
        // fields, but only while MediaInfo is on: a skipped probe can't fill them, so with MediaInfo off
        // the revision would never catch up and every rescan would treat the movie as changed.
        // The setting is only read for a movie that has such a file: this runs for every movie of a rescan.
        var mediaInfoOn = movie.MovieFiles.Any(f => f.MediaProbeRevision < MediaInfoProber.ProbeRevision)
            && await db.MediaInfoSettings.ReadSingleRowAsync(ct) is not { Enabled: false };
        bool ProbeRevisionCurrent(MovieFile f) => !mediaInfoOn || f.MediaProbeRevision >= MediaInfoProber.ProbeRevision;

        static bool ProbedAsOnDisk(MovieFile f, FileInfo info) =>
            f.MediaScannedAt is not null
            && f.MediaScanError is null
            && f.FileSizeBytes == info.Length
            && f.LastWriteUtc == info.LastWriteTimeUtc;

        var movieAlreadySucceeded = movie.MediaScannedAt is not null && movie.MediaScanError is null;
        var filesUnchanged = countsMatch && movieAlreadySucceeded && diskFileInfos.All(d =>
            existingFileMap.TryGetValue(d.FileName, out var existing) && ProbedAsOnDisk(existing, d.Info));
        var allUnchanged = filesUnchanged && diskFileInfos.All(d => ProbeRevisionCurrent(existingFileMap[d.FileName]));

        if (allUnchanged)
        {
            // Still re-derived without a probe: it depends on the file names (and the genres, which
            // a metadata refresh can change), and rows scanned before don't have it yet.
            // Also saves LocalRootPath and LocalGroupFolder, set above, for a movie moved, or scanned before those columns existed.
            var vrChanged = LocalLibraryMetadataMapper.ApplyVrFormats(movie);
            if (vrChanged || db.ChangeTracker.HasChanges())
            {
                await db.SaveChangesAsync(ct);
            }
            return new OperationResult(true, null);
        }

        // Backfill legacy single-file records if MovieFiles has not yet been populated
        if (movie.MovieFiles.Count == 0 && diskFileInfos.Count == 1 && movieAlreadySucceeded)
        {
            var single = diskFileInfos[0];
            if (movie.LocalFileSizeBytes == single.Info.Length && movie.MediaVideoFileLastWriteUtc == single.Info.LastWriteTimeUtc)
            {
                var mf = new MovieFile
                {
                    MovieId = movie.Id,
                    FileName = single.FileName,
                    VersionTag = MovieVersionParser.ExtractVersionTag(single.FileName, movie.Code),
                    FileSizeBytes = single.Info.Length,
                    FileAddedAt = movie.FileAddedAt ?? single.Info.CreationTimeUtc,
                    LastWriteUtc = single.Info.LastWriteTimeUtc,
                    IsPrimary = true,
                    ContentType = movie.ContentType,
                };
                LocalLibraryMetadataMapper.CopyLegacyMovieToFile(movie, mf);
                movie.MovieFiles.Add(mf);
                db.MovieFiles.Add(mf);
                movie.FileCount = 1;
                movie.MediaVideoFileName = single.FileName;
                LocalLibraryMetadataMapper.ApplyVrFormats(movie);
                await db.SaveChangesAsync(ct);
                return new OperationResult(true, null);
            }
        }

        // Both read the rows as they were, before any of them is removed.
        var newVersionContentType = ContentTypeForNewVersion(movie);
        var renamedFrom = MatchRenamedFiles(movie.MovieFiles, diskFileInfos.Select(d => d.Info).ToList());

        // Remove deleted files
        var filesToRemove = movie.MovieFiles.Where(mf => !diskFileMap.ContainsKey(mf.FileName)).ToList();
        foreach (var f in filesToRemove)
        {
            movie.MovieFiles.Remove(f);
            db.MovieFiles.Remove(f);
        }

        // Process disk files: add new or re-probe changed
        foreach (var (vPath, fName, fInfo) in diskFileInfos)
        {
            if (!existingFileMap.TryGetValue(fName, out var mf))
            {
                mf = new MovieFile
                {
                    MovieId = movie.Id,
                    FileName = fName,
                    VersionTag = MovieVersionParser.ExtractVersionTag(fName, movie.Code),
                    FileSizeBytes = fInfo.Length,
                    FileAddedAt = fInfo.CreationTimeUtc,
                    LastWriteUtc = fInfo.LastWriteTimeUtc,
                    ContentType = newVersionContentType,
                };
                // Before the probe, which would otherwise mark a renamed Jasna file Decensored again.
                if (renamedFrom.TryGetValue(fName, out var previous) && previous.JasnaContentTypeApplied)
                {
                    mf.ContentType = previous.ContentType;
                    mf.JasnaContentTypeApplied = true;
                }
                movie.MovieFiles.Add(mf);
                db.MovieFiles.Add(mf);

                var probe = await mediaInfoProber.ProbeAsync(vPath, ct);
                LocalLibraryMetadataMapper.ApplyMediaProbe(mf, probe);
            }
            else
            {
                mf.VersionTag = MovieVersionParser.ExtractVersionTag(fName, movie.Code);
                mf.FileAddedAt ??= fInfo.CreationTimeUtc;

                var probedAsOnDisk = ProbedAsOnDisk(mf, fInfo);

                if (!probedAsOnDisk || !ProbeRevisionCurrent(mf))
                {
                    mf.FileSizeBytes = fInfo.Length;
                    mf.LastWriteUtc = fInfo.LastWriteTimeUtc;
                    var probe = await mediaInfoProber.ProbeAsync(vPath, ct);
                    if (probe.Success || !probedAsOnDisk)
                    {
                        LocalLibraryMetadataMapper.ApplyMediaProbe(mf, probe);
                    }
                    else
                    {
                        // Only probed for the newer revision: keep what the file already has, and leave
                        // the revision behind so a later rescan tries again.
                        logger.LogWarning("Could not re-read media info for {Code} ({FileName}): {Error}", movie.Code, fName, probe.ErrorMessage);
                    }
                }
            }
        }

        var primaryFile = MovieVersionParser.DeterminePrimaryFile(movie.MovieFiles, movie.Code)
            ?? movie.MovieFiles.FirstOrDefault();

        if (primaryFile is null)
        {
            return new OperationResult(false, "No valid video file found.");
        }

        foreach (var mf in movie.MovieFiles)
        {
            mf.IsPrimary = (mf == primaryFile);
        }
        LocalLibraryMetadataMapper.ApplyVrFormats(movie);

        var oldWidth = movie.MediaWidth;
        var oldHeight = movie.MediaHeight;
        var totalBytes = movie.MovieFiles.Sum(f => f.FileSizeBytes);

        LocalLibraryMetadataMapper.SyncPrimaryFileToMovie(movie, primaryFile, movie.MovieFiles.Count, totalBytes);

        // Only a genuine resolution change counts as "upgraded" — both old and new must be known,
        // so the very first successful probe for a movie (oldWidth/oldHeight still null) never
        // logs a false "upgrade" against nothing.
        if (primaryFile.MediaScanError is null && oldWidth is not null && oldHeight is not null
            && (primaryFile.Width != oldWidth || primaryFile.Height != oldHeight))
        {
            logger.LogDebug(
                "Video file changed for {Code}: {OldResolution} -> {NewResolution}",
                movie.Code, FormatResolution(oldWidth, oldHeight), FormatResolution(primaryFile.Width, primaryFile.Height));
        }

        await mainVideoChanged.RecordPreviousFileAsync(movieId, previousMain, ClipMediaSource.From(movie.MovieFiles), ct);
        await db.SaveChangesAsync(ct);

        var timelineAsked = await mainVideoChanged.OnMovieFilesChangedAsync(movieId, previousMain, pickedByUser: false, ct);
        // A video file was added, removed or rewritten, or hadn't probed successfully yet; a re-probe
        // only for a newer probe revision changes nothing on disk.
        if (!timelineAsked && !filesUnchanged && primaryFile.MediaScanError is null)
        {
            await trickplayTrigger.OnVideoFilesChangedAsync(movieId, ct);
        }
        return new OperationResult(primaryFile.MediaScanError is null, primaryFile.MediaScanError);
    }

    /// <summary>The content type a version new to <paramref name="movie"/> starts with: the movie's own,
    /// unless the movie is Decensored only because its main version is Jasna output, which says nothing
    /// about another file.</summary>
    private static MovieContentType ContentTypeForNewVersion(Movie movie) =>
        movie.ContentType == MovieContentType.Decensored
            && movie.MovieFiles.Any(f => f.IsPrimary && f.JasnaContentTypeApplied && f.JasnaVersion is not null)
            ? MovieAddService.ContentTypeFor(movie.Code!)
            : movie.ContentType;

    /// <summary>The rows whose file was renamed, keyed by the new file name. A rename keeps size and
    /// last-write time; only a one-to-one match between a vanished row and a new file counts.</summary>
    private static Dictionary<string, MovieFile> MatchRenamedFiles(ICollection<MovieFile> rows, IReadOnlyCollection<FileInfo> disk)
    {
        var diskNames = disk.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var rowNames = rows.Select(r => r.FileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var vanished = rows.Where(r => !diskNames.Contains(r.FileName)).ToLookup(r => (r.FileSizeBytes, r.LastWriteUtc));
        var added = disk.Where(f => !rowNames.Contains(f.Name)).ToLookup(f => (f.Length, (DateTime?)f.LastWriteTimeUtc));

        var matches = new Dictionary<string, MovieFile>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in added)
        {
            var key = (group.Key.Item1, group.Key.Item2);
            if (group.Count() == 1 && vanished[key].Count() == 1)
            {
                matches[group.Single().Name] = vanished[key].Single();
            }
        }
        return matches;
    }

    private static string FormatResolution(int? width, int? height) =>
        width is not null && height is not null ? $"{width}x{height}" : "unknown resolution";

    public async Task<OperationResult> RefreshSubtitleFlagOnlyAsync(int movieId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var movie = await db.Movies.FindAsync(new object[] { movieId }, ct);
        if (movie is null || string.IsNullOrWhiteSpace(movie.Code))
        {
            return new OperationResult(false, "Movie not found.");
        }

        var folder = await folderResolver.ResolveMovieFolderPathAsync(movie.Code, ct);
        if (folder is null)
        {
            return new OperationResult(false, "No local folder found for this code.");
        }

        ApplySubtitleFlag(movie, folder);
        await db.SaveChangesAsync(ct);
        return new OperationResult(true, null);
    }

    private void ApplySubtitleFlag(Movie movie, string folder)
    {
        var newValue = MovieFolderFiles.HasSubtitleFile(folder);
        if (movie.MediaHasSubtitleFile != newValue)
        {
            logger.LogDebug(
                "Subtitle file {Change} for {Code}",
                newValue ? "detected" : "no longer found", movie.Code);
        }

        movie.MediaHasSubtitleFile = newValue;
    }

    public async Task<OperationResult> RefreshTrailerFlagOnlyAsync(int movieId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var movie = await db.Movies.FindAsync(new object[] { movieId }, ct);
        if (movie is null || string.IsNullOrWhiteSpace(movie.Code))
        {
            return new OperationResult(false, "Movie not found.");
        }

        var folder = await folderResolver.ResolveMovieFolderPathAsync(movie.Code, ct);
        if (folder is null)
        {
            return new OperationResult(false, "No local folder found for this code.");
        }

        ApplyTrailerFlag(movie, folder);
        await db.SaveChangesAsync(ct);
        return new OperationResult(true, null);
    }

    private void ApplyTrailerFlag(Movie movie, string folder)
    {
        var newValue = MovieFolderFiles.HasTrailerFile(folder);
        if (movie.MediaHasTrailerFile != newValue)
        {
            logger.LogDebug(
                "Trailer file {Change} for {Code}",
                newValue ? "detected" : "no longer found", movie.Code);
        }

        movie.MediaHasTrailerFile = newValue;
    }

    public Task<OperationResult> RefreshFolderStateAsync(int movieId, CancellationToken ct = default) =>
        MovieConcurrency.RunAsync(() => RefreshFolderStateCoreAsync(movieId, ct));

    private async Task<OperationResult> RefreshFolderStateCoreAsync(int movieId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var movie = await db.Movies.FindAsync(new object[] { movieId }, ct);
        if (movie is null || string.IsNullOrWhiteSpace(movie.Code))
        {
            return new OperationResult(false, "Movie not found.");
        }

        // Resolved once for all four checks; each used to resolve the folder (and open a context) on its own.
        var folder = await folderResolver.ResolveMovieFolderPathAsync(movie.Code, ct);
        if (folder is null)
        {
            return new OperationResult(false, "No local folder found for this code.");
        }

        ApplySubtitleFlag(movie, folder);
        ApplyTrailerFlag(movie, folder);
        // The nfo and image checks below only save when they change something themselves.
        await db.SaveChangesAsync(ct);
        var nfo = await SyncNfoCoreAsync(db, movie, folder, ct);
        var images = await SyncImagesCoreAsync(db, movie, folder, ct);
        return nfo.Success ? images : nfo;
    }

    public Task<OperationResult> RefreshLocalMetadataIfNfoChangedAsync(int movieId, CancellationToken ct = default) =>
        MovieConcurrency.RunAsync(() => RefreshLocalMetadataIfNfoChangedCoreAsync(movieId, ct));

    private async Task<OperationResult> RefreshLocalMetadataIfNfoChangedCoreAsync(int movieId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var movie = await db.Movies.FindAsync(new object[] { movieId }, ct);
        if (movie is null || string.IsNullOrWhiteSpace(movie.Code))
        {
            return new OperationResult(false, "Movie not found.");
        }

        var folder = await folderResolver.ResolveMovieFolderPathAsync(movie.Code, ct);
        if (folder is null)
        {
            return new OperationResult(false, "No local folder found for this code.");
        }

        return await SyncNfoCoreAsync(db, movie, folder, ct);
    }

    private async Task<OperationResult> SyncNfoCoreAsync(AppDbContext db, Movie movie, string folder, CancellationToken ct)
    {
        var code = movie.Code!;
        var nfoPath = MovieFolderFiles.FindNfoFile(folder, code);
        if (nfoPath is null)
        {
            if (movie.MediaNfoLastWriteUtc is not null)
            {
                movie.MediaNfoLastWriteUtc = null;
                await db.SaveChangesAsync(ct);
            }
            return new OperationResult(true, null);
        }

        DateTime currentWriteUtc;
        try
        {
            currentWriteUtc = File.GetLastWriteTimeUtc(nfoPath);
        }
        catch (IOException)
        {
            return new OperationResult(false, "Could not read the .nfo file.");
        }
        catch (UnauthorizedAccessException)
        {
            return new OperationResult(false, "Could not read the .nfo file.");
        }

        // A movie with no real metadata yet (a placeholder from a folder that had no .nfo) takes the .nfo on first sight,
        // instead of just baselining it.
        var hasExistingMetadata = LocalLibraryMetadataMapper.HasExistingMetadata(movie);

        if (movie.MediaNfoLastWriteUtc is null && hasExistingMetadata)
        {
            // First observation for this movie — establish the baseline only. Applying now would
            // mean a whole-library rollout re-applies every movie's local .nfo content over
            // whatever's currently stored, even where that's better-sourced javinizer-go metadata.
            movie.MediaNfoLastWriteUtc = currentWriteUtc;
            await db.SaveChangesAsync(ct);
            return new OperationResult(true, null);
        }

        if (movie.MediaNfoLastWriteUtc == currentWriteUtc)
        {
            return new OperationResult(true, null);
        }

        // Info in Javbuddy has absolute authority over metadata sources.
        // Rescan must not clobber existing Javbuddy metadata with .nfo contents.
        // If the movie has no descriptive metadata yet in Javbuddy, populate it from .nfo.
        // If the movie already has metadata in Javbuddy, preserve it — any divergence between
        // the .nfo file and Javbuddy will be detected non-destructively by DetectConflictsAsync.
        if (!hasExistingMetadata)
        {
            var (metadata, error) = await LocalNfoParser.ParseAsync(nfoPath, ct);
            if (metadata is null)
            {
                // The write time isn't recorded, so the next rescan tries again even when the file itself doesn't change
                // (a permission fixed, a share back).
                logger.LogWarning("Couldn't read the .nfo of {Code} ({Path}): {Error}. The next rescan tries again", movie.Code, nfoPath, error);
                return new OperationResult(false, $"The .nfo couldn't be read ({error}).");
            }

            LocalLibraryMetadataMapper.ApplyDescriptiveMetadata(movie, metadata);
            await MovieActorAssociation.SynchronizeAsync(db, movie, ct);
            await TagNormalization.ApplyToMovieAsync(db, movie, metadata.Genres, ct);
            logger.LogDebug(".nfo file observed for previously unpopulated {Code} — descriptive metadata populated", movie.Code);
        }
        else
        {
            logger.LogDebug(".nfo file changed for {Code} — preserving authoritative Javbuddy metadata", movie.Code);
        }

        movie.MediaNfoLastWriteUtc = currentWriteUtc;
        await db.SaveChangesAsync(ct);
        return new OperationResult(true, null);
    }

    public async Task<OperationResult> SyncImagesSignatureAsync(int movieId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var movie = await db.Movies.FindAsync(new object[] { movieId }, ct);
        if (movie is null || string.IsNullOrWhiteSpace(movie.Code))
        {
            return new OperationResult(false, "Movie not found.");
        }

        var folder = await folderResolver.ResolveMovieFolderPathAsync(movie.Code, ct);
        if (folder is null)
        {
            return new OperationResult(false, "No local folder found for this code.");
        }

        return await SyncImagesCoreAsync(db, movie, folder, ct);
    }

    private async Task<OperationResult> SyncImagesCoreAsync(AppDbContext db, Movie movie, string folder, CancellationToken ct)
    {
        var signature = MovieFolderFiles.ComputeImagesSignature(folder);

        if (movie.MediaImagesSignature is null)
        {
            // First observation — establish the baseline only, same reasoning as
            // RefreshLocalMetadataIfNfoChangedAsync: without this, a whole-library rollout would
            // report every movie's images as "changed" in one pass.
            movie.MediaImagesSignature = signature;
            await db.SaveChangesAsync(ct);
            return new OperationResult(true, null);
        }

        if (movie.MediaImagesSignature != signature)
        {
            logger.LogDebug("Poster, fanart, or extrafanart images changed for {Code}", movie.Code);
            movie.MediaImagesSignature = signature;
            await db.SaveChangesAsync(ct);
        }

        return new OperationResult(true, null);
    }
}
