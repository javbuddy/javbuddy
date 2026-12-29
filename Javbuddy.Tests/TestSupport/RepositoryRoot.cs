namespace Javbuddy.Tests.TestSupport;

/// <summary>Finds the checkout the tests were built from, for tests that read a file committed to the repository.</summary>
internal static class RepositoryRoot
{
    public static string Find()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Javbuddy.slnx"))) directory = directory.Parent;
        return directory?.FullName ?? throw new DirectoryNotFoundException("Javbuddy.slnx not found above the test output.");
    }
}
