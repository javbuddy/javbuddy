namespace Javbuddy.Tests.TestSupport;

/// <summary>The ways an .nfo can be unreadable (MOVIES-2). Dispose makes the file accessible again.</summary>
public sealed class UnreadableNfo : IDisposable
{
    public const string Valid = "<?xml version=\"1.0\" encoding=\"utf-8\"?><movie><title>From the file</title><genre>File genre</genre><actor><name>File Actress</name></actor></movie>";

    public static TheoryData<string> Kinds => ["empty", "malformed", "cut off", "locked", "no permission"];

    private readonly string path;
    private readonly FileStream? writer;

    private UnreadableNfo(string path, FileStream? writer) => (this.path, this.writer) = (path, writer);

    public static UnreadableNfo Create(string path, string kind)
    {
        File.WriteAllText(path, kind switch
        {
            "empty" => "",
            "malformed" => "<movie><title>From the file</movie>",
            "cut off" => Valid[..(Valid.Length / 2)],
            _ => Valid,
        });
        // Root and Windows ignore the file mode: there the file is locked instead.
        var denied = kind == "no permission" && !OperatingSystem.IsWindows() && !Environment.IsPrivilegedProcess;
        if (denied && !OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.None);
        return new UnreadableNfo(path, kind == "locked" || (kind == "no permission" && !denied) ? new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None) : null);
    }

    public void Dispose()
    {
        writer?.Dispose();
        if (!OperatingSystem.IsWindows() && File.Exists(path)) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }
}
