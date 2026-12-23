using Javbuddy.Services.Infrastructure;
using Microsoft.Extensions.Configuration;

namespace Javbuddy.Tests.Services.Infrastructure;

/// <summary>The Docker image's program folder is read-only for the app (#308), so a storage path in it is refused at
/// startup. Writability is passed in, because the tests may run as root.</summary>
public class AppFolderStorageGuardTests
{
    private const string Denied = "denied";
    private static readonly string AppFolder = Path.Combine(Path.GetTempPath(), "javbuddy-app-" + Guid.NewGuid().ToString("N"));
    private static readonly string Volume = AppFolder + "-volume";

    private static string? Find(Func<string, string?> whyNotWritable, params (string Key, string? Value)[] overrides)
    {
        // The paths the Docker image sets.
        var values = new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = $"Data Source={Path.Combine(Volume, "Javbuddy.db")}",
            ["Data:Path"] = Volume,
            ["DataProtection:KeysPath"] = Path.Combine(Volume, "keys"),
            ["ImageCache:Path"] = Path.Combine(Volume, "cache"),
            ["ObjectStore:Path"] = Path.Combine(Volume, "objects"),
        };
        foreach (var (key, value) in overrides) values[key] = value;
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        return AppFolderStorageGuard.FindProblems(AppFolderStorageGuard.Locations(configuration, AppFolder), AppFolder, whyNotWritable);
    }

    [Fact]
    public void PathsOutsideTheAppFolder_AreNotChecked() => Assert.Null(Find(_ => Denied));

    [Theory]
    [InlineData("ConnectionStrings:Default", "ConnectionStrings__Default", "Data Source={0}/Javbuddy.db")]
    [InlineData("Backup:Path", "Backup__Path", "{0}/backups")]
    [InlineData("DataProtection:KeysPath", "DataProtection__KeysPath", "{0}/keys")]
    [InlineData("ImageCache:Path", "ImageCache__Path", "{0}/cache")]
    [InlineData("ObjectStore:Path", "ObjectStore__Path", "{0}/objects")]
    [InlineData("ImageCache:Path", "ImageCache__Path", "")]
    [InlineData("ObjectStore:Path", "ObjectStore__Path", "")]
    public void APathInAReadOnlyAppFolder_IsRefused_NamingItsSetting(string key, string variable, string value)
    {
        var setting = (key, string.Format(System.Globalization.CultureInfo.InvariantCulture, value, AppFolder));

        var message = Find(_ => Denied, setting);

        Assert.NotNull(message);
        Assert.Contains(variable, message);
        Assert.Contains(AppFolder, message);
        Assert.Contains(Denied, message);
        // The same path on a writable volume mounted there is fine.
        Assert.Null(Find(_ => null, setting));
    }

    [Fact]
    public void TheError_ListsTheLocationsInAFixedOrder()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["DataProtection:KeysPath"] = Path.Combine(AppFolder, "keys"),
        }).Build();

        Assert.Equal(["object store", "data directory", "backup folder", "image cache", "key ring"],
            AppFolderStorageGuard.Locations(configuration, AppFolder).Select(location => location.Name));
    }

    [Fact]
    public void WhyNotWritable_ProbesTheNearestExistingFolder_AndLeavesNothingBehind()
    {
        var folder = Directory.CreateTempSubdirectory("javbuddy-storage-guard-");
        try
        {
            Assert.Null(AppFolderStorageGuard.WhyNotWritable(Path.Combine(folder.FullName, "data", "objects")));
            Assert.Empty(folder.EnumerateFileSystemInfos());
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void WhyNotWritable_GivesAReason_ForAFolderTheUserCantWriteTo()
    {
        if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess) return;
        var folder = Directory.CreateTempSubdirectory("javbuddy-storage-guard-");
        try
        {
            File.SetUnixFileMode(folder.FullName, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            Assert.Contains(folder.FullName, AppFolderStorageGuard.WhyNotWritable(Path.Combine(folder.FullName, "cache")));
        }
        finally
        {
            File.SetUnixFileMode(folder.FullName, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            folder.Delete();
        }
    }
}
