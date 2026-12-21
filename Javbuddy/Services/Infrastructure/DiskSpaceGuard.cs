namespace Javbuddy.Services.Infrastructure;

/// <summary>Best-effort free-space preflight (5% headroom over the bytes about to be written).
/// Skipped silently if the folder's drive can't be resolved (e.g. a UNC path on this platform)
/// rather than blocking the operation on an unrelated hard-to-anticipate case.</summary>
public static class DiskSpaceGuard
{
    private const double HeadroomFactor = 1.05;

    /// <summary>Returns <paramref name="errorMessage"/> when the drive holding
    /// <paramref name="folderPath"/> has less than <paramref name="requiredBytes"/> plus headroom
    /// free, otherwise null.</summary>
    public static string? CheckFreeSpace(string folderPath, long requiredBytes, string errorMessage)
    {
        try
        {
            var root = Path.GetPathRoot(folderPath);
            if (string.IsNullOrEmpty(root)) return null;

            var drive = new DriveInfo(root);
            if (drive.IsReady && drive.AvailableFreeSpace < requiredBytes * HeadroomFactor)
            {
                return errorMessage;
            }
        }
        catch (ArgumentException)
        {
        }

        return null;
    }

    /// <summary>The mounted volume holding <paramref name="path"/> (the drive whose root is the longest prefix of it,
    /// so a Docker volume mounted below <c>/</c> counts as its own) and its free bytes; the path itself and
    /// <see cref="long.MaxValue"/> when no drive matches.</summary>
    public static (string Root, long Available) VolumeOf(string path)
    {
        var drive = DriveInfo.GetDrives()
            .Where(d => d.IsReady && path.StartsWith(d.RootDirectory.FullName,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            .MaxBy(d => d.RootDirectory.FullName.Length);
        return drive is null ? (path, long.MaxValue) : (drive.RootDirectory.FullName, drive.AvailableFreeSpace);
    }
}
