using Javbuddy.Data;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.LocalLibrary;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Movies;

/// <summary>Deleting a movie's whole local folder from disk, shared by Movie Detail's Delete, the
/// REST/MCP delete and Cleanup's delete so all of them get the same guards.</summary>
public static class MovieFolderDeletion
{
    /// <summary>The movie's local folder, if one resolves and exists — refused (with an error) unless
    /// it sits directly under one of the configured library roots (so a recursive delete can never
    /// reach a root itself or anything outside the library), its name is this movie's code (the
    /// folder lookup is fuzzy: it also matches an embedded code or a different zero-padding), and no
    /// other tracked movie claims it — either because that movie's code is in the folder's name
    /// ("ABC-123 + ABC-124") or because that movie's own lookup resolves to the same folder (a
    /// Missing "ABC-1" and a Got "ABC-001" share one zero-padding-tolerant key). A folder named
    /// exactly this movie's code (once normalized) is this movie's even if another movie's lookup
    /// only lands on it through zero-padding: deleting Got "ABC-001" removes "ABC-001/", while
    /// deleting Missing "ABC-1" is refused. That exception isn't for a code that is a longer folder name
    /// ("ABC-001 [Studio]"), the second row earlier library rescans added for ABC-1's own folder. What looks like a quality
    /// label in front of the code ("HD-720 [Studio] - ABC-001") counts as a claim too when a movie has that code.
    /// A folder that is itself a symbolic link is refused too: the delete would remove only the link while the preview listed the target's files.</summary>
    public static async Task<(string? Folder, string? Error)> ResolveAsync(
        ILibraryFolderResolver folderResolver, AppDbContext db, int movieId, string? code, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(code)) return (null, null);

        var folder = await folderResolver.ResolveMovieFolderPathAsync(code, ct);
        if (folder is null || !Directory.Exists(folder)) return (null, null);

        var comparison = PathComparison;
        var fullFolder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        var parent = Path.GetDirectoryName(fullFolder);
        var roots = await folderResolver.GetRootPathsAsync(ct);
        var underRoot = parent is not null && roots
            .Where(root => !string.IsNullOrWhiteSpace(root))
            .Any(root => string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)), parent, comparison));
        if (!underRoot)
        {
            return (null, $"Refusing to delete \"{folder}\": it isn't a folder directly inside a configured local library root.");
        }

        if (new DirectoryInfo(fullFolder).LinkTarget is not null)
        {
            return (null, $"Refusing to delete \"{folder}\": it's a symbolic link, so its files live somewhere else; remove it by hand.");
        }

        var folderName = Path.GetFileName(fullFolder);
        if (!FolderNameMatchesCode(folderName, code))
        {
            return (null, $"Refusing to delete \"{folder}\": its name doesn't match {code}, so it may not be this movie's folder.");
        }

        var embedded = CodeNormalization.ExtractFolderCode(code);
        var exact = FolderNameIsExactly(folderName, code)
            && (embedded is null || CodeNormalization.Normalize(embedded) == CodeNormalization.Normalize(code));
        if (await FindOtherClaimantAsync(folderResolver, db, movieId, folderName, fullFolder, exact, ct) is { } claimant)
        {
            return (null, $"Refusing to delete \"{folder}\": it also belongs to {claimant}, which is tracked as a separate movie.");
        }

        return (fullFolder, null);
    }

    /// <summary>Resolves the movie's folder (see <see cref="ResolveAsync"/>) and deletes it
    /// recursively, retrying a "Directory not empty" failure for a few seconds (see
    /// <see cref="RetryingDirectoryDelete"/>). Returns the size of the files that were in it, or the
    /// error to show. No folder resolving is a success too, since there's then nothing on disk to delete.</summary>
    public static async Task<(long FreedBytes, string? Error)> DeleteAsync(
        ILibraryFolderResolver folderResolver, AppDbContext db, int movieId, string? code, CancellationToken ct = default)
    {
        var (folder, error) = await ResolveAsync(folderResolver, db, movieId, code, ct);
        if (error is not null || folder is null) return (0, error);
        var bytes = MeasureFiles(folder);
        try
        {
            ct.ThrowIfCancellationRequested();
            // Not cancellable: half a folder would be left, and the record with it.
            await RetryingDirectoryDelete.DeleteAsync(folder, RetryingDirectoryDelete.DefaultRetryDelays);
            return (bytes, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (0, $"Could not delete the movie's folder: {ex.Message}");
        }
    }

    /// <summary>The files that deleting <paramref name="folder"/> removes. Hidden dotfiles (.actors/, a
    /// lingering .nfsXXXX) go too, so they're in it. A symlinked subfolder is skipped: the recursive
    /// delete removes only the link, never what it points at.</summary>
    public static IEnumerable<FileInfo> EnumerateFiles(string folder) =>
        new DirectoryInfo(folder).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint });

    // Only for the statistics, so failing to measure must not keep the folder from being deleted.
    private static long MeasureFiles(string folder)
    {
        try
        {
            return EnumerateFiles(folder).Sum(f => f.Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    /// <summary>Whether a folder name denotes <paramref name="code"/>: the name itself, or the code
    /// extracted from it ("ABC-123 [1080p]"), equals the code once normalized (case, hyphens) or
    /// once zero-padding is ignored ("SAVR-01195" for "SAVR-1195").</summary>
    public static bool FolderNameMatchesCode(string folderName, string code)
    {
        var normalized = CodeNormalization.Normalize(code);
        if (normalized.Length == 0) return false;
        var paddingKey = CodeNormalization.GetZeroPaddingToleranceKey(code);

        foreach (var candidate in new[] { folderName, CodeNormalization.ExtractFolderCode(folderName) })
        {
            if (string.IsNullOrWhiteSpace(candidate)) continue;
            if (CodeNormalization.Normalize(candidate) == normalized) return true;
            if (paddingKey is not null && CodeNormalization.GetZeroPaddingToleranceKey(candidate) == paddingKey) return true;
        }

        return false;
    }

    /// <summary>Whether a folder name is <paramref name="code"/> itself, not just a zero-padding
    /// variant of it: the name, or the code extracted from it, equals the code once normalized
    /// (case, hyphens).</summary>
    public static bool FolderNameIsExactly(string folderName, string code)
    {
        var normalized = CodeNormalization.Normalize(code);
        if (normalized.Length == 0) return false;
        return CodeNormalization.Normalize(folderName) == normalized
            || CodeNormalization.Normalize(CodeNormalization.ExtractFolderCode(folderName)) == normalized;
    }

    /// <summary>Whether <paramref name="code"/> appears in <paramref name="folderName"/> as a whole
    /// token (case-insensitive, not directly preceded or followed by a letter or digit), so
    /// "ABC-12" isn't found in "ABC-123" but "ABC-124" is found in "ABC-123 + ABC-124".</summary>
    public static bool ContainsCodeToken(string folderName, string code)
    {
        if (string.IsNullOrWhiteSpace(code)) return false;

        var start = 0;
        while (start <= folderName.Length - code.Length)
        {
            var index = folderName.IndexOf(code, start, StringComparison.OrdinalIgnoreCase);
            if (index < 0) return false;

            var end = index + code.Length;
            var boundedBefore = index == 0 || !char.IsLetterOrDigit(folderName[index - 1]);
            var boundedAfter = end == folderName.Length || !char.IsLetterOrDigit(folderName[end]);
            if (boundedBefore && boundedAfter) return true;
            start = index + 1;
        }

        return false;
    }

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static async Task<string?> FindOtherClaimantAsync(
        ILibraryFolderResolver folderResolver, AppDbContext db, int movieId, string folderName, string fullFolder, bool exact, CancellationToken ct)
    {
        var otherCodes = await db.Movies.AsNoTracking()
            .Where(m => m.Id != movieId)
            .Select(m => m.Code)
            .ToListAsync(ct);

        var labels = CodeNormalization.GetSkippedLabels(folderName);
        foreach (var other in otherCodes.OfType<string>().Where(c => !string.IsNullOrWhiteSpace(c)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (ContainsCodeToken(folderName, other)) return other;
            // That movie's own lookup no longer finds this folder, which now goes by the code after the label.
            if (labels.Any(label => FolderNameMatchesCode(label, other))) return other;

            // Only a code that could match this folder's name can resolve to it; checking just those
            // keeps this to a handful of lookups rather than one per tracked movie.
            if (!FolderNameMatchesCode(folderName, other)) continue;
            // The folder is named exactly this movie's code; another movie that only matches it
            // through zero-padding reaches it by the fuzzy lookup, not because it's that movie's.
            if (exact && !FolderNameIsExactly(folderName, other)) continue;
            var otherFolder = await folderResolver.ResolveMovieFolderPathAsync(other, ct);
            if (otherFolder is not null
                && string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(otherFolder)), fullFolder, PathComparison))
            {
                return other;
            }
        }

        return null;
    }
}
