namespace Javbuddy.Services.Infrastructure;

/// <summary>A file's size and last-write time, to notice that it was replaced or written to since.</summary>
public readonly record struct FileStamp(long Length, DateTime LastWriteUtc)
{
    /// <summary>Null when there is no file.</summary>
    public static FileStamp? Of(string path)
    {
        var info = new FileInfo(path);
        return info.Exists ? new FileStamp(info.Length, info.LastWriteTimeUtc) : null;
    }
}

/// <summary>What files in the media library need that the File class doesn't do: a symbolic link counts as the file it points
/// to, and a file that takes another's place keeps its permissions.</summary>
public static class LibraryFile
{
    /// <summary>The same file, or the one it finally points to when it is a symbolic link. FileInfo describes the link itself:
    /// on Linux its Length is the number of characters in the link's target, on Windows 0. The result can have another name and
    /// folder.</summary>
    public static FileInfo Resolve(FileInfo info)
    {
        // From the attributes FileInfo has read anyway, so an ordinary file costs nothing extra on a network share.
        if (!info.Exists || !info.Attributes.HasFlag(FileAttributes.ReparsePoint)) return info;
        try
        {
            return info.ResolveLinkTarget(returnFinalTarget: true) is FileInfo { Exists: true } target ? target : info;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return info; // Links that point at each other, or a target that can't be read.
        }
    }

    /// <summary>Also true when it can't be told, since callers do something to the file only when it isn't one.</summary>
    public static bool IsSymbolicLink(string path)
    {
        try
        {
            return new FileInfo(path).LinkTarget is not null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>Gives <paramref name="replacement"/> the Unix permissions of <paramref name="original"/>, before it takes that
    /// file's place: a new file has the default ones of the process, so a group-writable 0664 file would silently turn 0644.
    /// Does nothing on Windows or when there is no original. Best effort: some NFS/ZFS shares with inherited ACLs refuse chmod
    /// (EPERM) even on a file the process just created, and there the new file already carries the folder's inherited ACL, the
    /// right permissions, so a refused chmod must not fail the write.</summary>
    public static void TryCopyUnixMode(string original, string replacement)
    {
        if (OperatingSystem.IsWindows()) return;
        try
        {
            if (!File.Exists(original)) return;
            var mode = File.GetUnixFileMode(original);
            if (File.GetUnixFileMode(replacement) != mode) File.SetUnixFileMode(replacement, mode);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
