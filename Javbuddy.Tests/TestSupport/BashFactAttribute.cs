namespace Javbuddy.Tests.TestSupport;

/// <summary>A test that runs a bash script with curl in it: skipped on Windows and on a machine without one of the two. In CI
/// it always runs, so a runner that loses them fails instead of leaving the script untested.</summary>
public sealed class BashFactAttribute : FactAttribute
{
    public BashFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CI")) && (OperatingSystem.IsWindows() || !IsOnPath("bash") || !IsOnPath("curl")))
        {
            Skip = "Needs bash and curl.";
        }
    }

    private static bool IsOnPath(string program) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Any(folder => File.Exists(Path.Combine(folder, program)));
}
