namespace Javbuddy.Services.Infrastructure;

/// <summary>Best-effort free-space preflight (5% headroom over the bytes about to be written).
/// Skipped silently if the folder's drive can't be resolved (e.g. a UNC path on this platform)
/// rather than blocking the operation on an unrelated hard-to-anticipate case.</summary>
public static class DiskSpaceGuard
{
    private const double HeadroomFactor = 1.05;

    /// <summary>Returns <paramref name="errorMessage"/> when the drive holding
    /// <paramref name="folderPath"/> has less than <paramref name="requiredBytes"/> plus headroom
    /// free, otherwise null. A folder that doesn't exist yet is measured by its nearest existing parent.</summary>
    public static string? CheckFreeSpace(string folderPath, long requiredBytes, string errorMessage)
    {
        try
        {
            // Elsewhere than on Windows a DriveInfo takes any folder and measures the volume it is on; the path's root would be
            // "/", which says nothing about a volume mounted below it (a Docker volume, a NAS share).
            // Symbolic links are followed.
            var folder = Path.GetFullPath(folderPath);
            var volume = OperatingSystem.IsWindows() ? Path.GetPathRoot(folder) : NearestExistingFolder(folder);
            if (string.IsNullOrEmpty(volume)) return null;

            var drive = new DriveInfo(volume);
            // Some network and FUSE file systems don't report their size (0 bytes in total), which doesn't mean they're full.
            if (drive.IsReady && drive.TotalSize > 0 && drive.AvailableFreeSpace < requiredBytes * HeadroomFactor)
            {
                return errorMessage;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
        }

        return null;
    }

    private static string? NearestExistingFolder(string? folder)
    {
        while (folder is not null && !Directory.Exists(folder)) folder = Path.GetDirectoryName(folder);
        return folder;
    }

    /// <summary>The mounted volume holding <paramref name="path"/> (the drive whose root is the longest prefix of it,
    /// so a Docker volume mounted below <c>/</c> counts as its own) and its free bytes; the path itself and
    /// <see cref="long.MaxValue"/> when no drive matches. Also <see cref="long.MaxValue"/> free for a file system that
    /// doesn't report its size (some network and FUSE ones), which doesn't mean it's full.</summary>
    public static (string Root, long Available) VolumeOf(string path)
    {
        var drive = DriveInfo.GetDrives()
            .Where(d => d.IsReady && IsOnVolume(path, d.RootDirectory.FullName))
            .MaxBy(d => d.RootDirectory.FullName.Length);
        return drive is null ? (path, long.MaxValue)
            : (drive.RootDirectory.FullName, drive.TotalSize > 0 ? drive.AvailableFreeSpace : long.MaxValue);
    }

    /// <summary>Whether <paramref name="path"/> is a volume's root or below it: a volume mounted at <c>/data</c> doesn't
    /// hold <c>/database</c>.</summary>
    public static bool IsOnVolume(string path, string volumeRoot)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return path.StartsWith(volumeRoot, comparison)
            && (path.Length == volumeRoot.Length || Path.EndsInDirectorySeparator(volumeRoot)
                || path[volumeRoot.Length] == Path.DirectorySeparatorChar);
    }
}
