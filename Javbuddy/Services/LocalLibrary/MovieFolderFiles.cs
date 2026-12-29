using Javbuddy.Services.Common;
using Javbuddy.Services.Movies;

namespace Javbuddy.Services.LocalLibrary;

/// <summary>Which files in a movie's local folder are its .nfo, artwork, subtitles and trailer. Only reads the folder it's
/// given; finding the folder is <see cref="ILibraryFolderResolver"/>'s job.</summary>
public static class MovieFolderFiles
{
    // Sidecar subtitles are usually .srt (often named after whatever transcription tool produced
    // them, not just "{code}.srt"); the rest is defensive breadth for other common formats.
    private static readonly string[] SubtitleExtensions = { ".srt", ".ass", ".ssa", ".vtt", ".sub" };
    public static readonly string[] ImageExtensions = MediaFileTypes.ImageExtensions;

    // Preference order: poster.* before folder.*, and within each, the ImageExtensions order
    // (.jpg first — the common case — down to .webp).
    public static readonly string[] PosterFileNames =
        new[] { "poster", "folder" }.SelectMany(stem => ImageExtensions.Select(ext => stem + ext)).ToArray();
    public static readonly string[] FanartFileNames =
        ImageExtensions.Select(ext => "fanart" + ext).ToArray();

    /// <summary>The movie's subfolder holding its screenshots.</summary>
    public const string ExtraFanartFolderName = "extrafanart";

    /// <summary>Throws the IOException or UnauthorizedAccessException that keeps the folder from being read: listed, or (mode
    /// r--) entered. The methods here answer "none" for such a folder, which is wrong for a caller that acts on a file's
    /// absence.</summary>
    public static void EnsureReadable(string folder)
    {
        using var entries = Directory.EnumerateFileSystemEntries(folder).GetEnumerator();
        if (entries.MoveNext()) File.GetAttributes(entries.Current);
    }

    /// <summary>What an operation that needs the movie's folder reports when <see cref="EnsureReadable"/> threw.</summary>
    public const string UnreadableMessage = "The movie's folder couldn't be read.";

    /// <summary>The folder's files. Throws as <see cref="EnsureReadable"/> does, so an empty list means that there are
    /// none.</summary>
    public static string[] ListFiles(string folder)
    {
        EnsureReadable(folder);
        return Directory.GetFiles(folder);
    }

    /// <summary>What keeps the folder, or the one with its screenshots, from being read, and which of the two it is. Null when
    /// both can be, and when either is gone.</summary>
    public static (string Folder, Exception Reason)? FindUnreadable(string movieFolder)
    {
        foreach (var folder in new[] { movieFolder, Path.Combine(movieFolder, ExtraFanartFolderName) })
        {
            try
            {
                EnsureReadable(folder);
            }
            catch (Exception ex) when (ex is DirectoryNotFoundException or FileNotFoundException)
            {
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return (folder, ex);
            }
        }
        return null;
    }

    public static string? FindNfoFile(string folder, string code)
    {
        var exact = Path.Combine(folder, code + ".nfo");
        if (File.Exists(exact)) return exact;

        try
        {
            return Directory.EnumerateFiles(folder, "*.nfo").FirstOrDefault();
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    // A folder can exist but be unreadable (e.g. a permission-denied network share entry, as hit
    // against a real corrupted-file directory in production) — Directory.EnumerateFiles throws
    // UnauthorizedAccessException for that, distinct from IOException, and both must be treated the
    // same "can't tell, assume no" way as everywhere else that enumerates a movie's folder.
    public static bool HasSubtitleFile(string folder)
    {
        try
        {
            return HasSubtitleFile(Directory.EnumerateFiles(folder));
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static bool HasSubtitleFile(IEnumerable<string> files) =>
        files.Any(f => SubtitleExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase));

    // Same "-trailer" suffix convention video-file selection already excludes when picking the movie's own
    // video file (e.g. "ABC-123-trailer.mp4" alongside "ABC-123.webm") — here that's exactly what
    // we're looking for instead of excluding.
    public static bool HasTrailerFile(string folder)
    {
        try
        {
            return HasTrailerFile(Directory.EnumerateFiles(folder));
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static bool HasTrailerFile(IEnumerable<string> files) =>
        files.Any(f => MovieVersionParser.VideoExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase)
            && MovieVersionParser.HasTrailerName(f));

    public static IEnumerable<string> EnumerateExtraFanartFiles(string extraFanartFolder)
    {
        try
        {
            return Directory.EnumerateFiles(extraFanartFolder)
                .Where(f => ImageExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                .ToList();
        }
        catch (IOException)
        {
            return Enumerable.Empty<string>();
        }
        catch (UnauthorizedAccessException)
        {
            return Enumerable.Empty<string>();
        }
    }

    /// <summary>Cheap composite signature of a movie folder's image set — not a cryptographic hash,
    /// just enough (file name/size/last-write-time for poster and fanart, count + total size for
    /// extrafanart) to notice something changed without statting every extrafanart file on every
    /// scan across the whole library.</summary>
    public static string ComputeImagesSignature(string folder)
    {
        var posterPath = PosterFileNames.Select(name => Path.Combine(folder, name)).FirstOrDefault(File.Exists);
        var fanartPath = FanartFileNames.Select(name => Path.Combine(folder, name)).FirstOrDefault(File.Exists);

        var extraCount = 0;
        long extraTotalSize = 0;
        var extraFanartFolder = Path.Combine(folder, ExtraFanartFolderName);
        if (Directory.Exists(extraFanartFolder))
        {
            try
            {
                foreach (var file in EnumerateExtraFanartFiles(extraFanartFolder))
                {
                    extraCount++;
                    extraTotalSize += new FileInfo(file).Length;
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        return string.Join('|',
            FileSignaturePart("poster", posterPath),
            FileSignaturePart("fanart", fanartPath),
            $"extra:{extraCount}:{extraTotalSize}");
    }

    private static string FileSignaturePart(string label, string? path)
    {
        if (path is null) return $"{label}:none";

        try
        {
            var info = new FileInfo(path);
            return $"{label}:{info.Length}:{info.LastWriteTimeUtc.Ticks}";
        }
        catch (IOException)
        {
            return $"{label}:unknown";
        }
        catch (UnauthorizedAccessException)
        {
            return $"{label}:unknown";
        }
    }
}
