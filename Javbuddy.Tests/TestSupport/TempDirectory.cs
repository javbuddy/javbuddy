namespace Javbuddy.Tests.TestSupport;

/// <summary>An empty temp folder, such as a library root, that is deleted with everything in it at the end of the
/// test.</summary>
public sealed class TempDirectory : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "javbuddy-tests-" + Guid.NewGuid().ToString("N"));

    public TempDirectory() => Directory.CreateDirectory(Path);

    /// <summary>Creates a folder in it and returns its path.</summary>
    public string AddMovieFolder(string folderName)
    {
        var folder = System.IO.Path.Combine(Path, folderName);
        Directory.CreateDirectory(folder);
        return folder;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
