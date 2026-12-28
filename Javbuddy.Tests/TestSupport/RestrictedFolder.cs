namespace Javbuddy.Tests.TestSupport;

/// <summary>Gives a folder these permissions until disposed, e.g. none, so that it can't be read. A test that uses it returns
/// early unless <see cref="Applies"/>.</summary>
public sealed class RestrictedFolder : IDisposable
{
    private readonly string path;

    public RestrictedFolder(string path, UnixFileMode mode)
    {
        this.path = path;
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, mode);
    }

    /// <summary>Windows has no file modes, and root reads everything.</summary>
    public static bool Applies => !OperatingSystem.IsWindows() && !Environment.IsPrivilegedProcess;

    public void Dispose()
    {
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }
}
