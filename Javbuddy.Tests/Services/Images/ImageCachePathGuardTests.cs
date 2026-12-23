using Javbuddy.Services.Images;
using Microsoft.Extensions.Configuration;

namespace Javbuddy.Tests.Services.Images;

/// <summary>Regression for #265 and #317: the app refuses to start when the image cache root holds a durable location,
/// also through a symbolic link. Only the link tests create anything, in a temp folder.</summary>
public sealed class ImageCachePathGuardTests : IDisposable
{
    private readonly string baseDir = Path.Combine(Path.GetTempPath(), "javbuddy-guard-" + Guid.NewGuid().ToString("N"));

    private string ContentRoot => Path.Combine(baseDir, "app");

    private IConfiguration Config(string? cache = null, string? objects = null, string? backups = null, string? database = null, string? keys = null) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ImageCache:Path"] = cache,
            ["ObjectStore:Path"] = objects ?? Path.Combine(baseDir, "objects"),
            ["Backup:Path"] = backups ?? Path.Combine(baseDir, "backups"),
            ["ConnectionStrings:Default"] = $"Data Source={database ?? Path.Combine(baseDir, "data", "Javbuddy.db")}",
            ["DataProtection:KeysPath"] = keys,
        }).Build();

    public void Dispose()
    {
        if (Directory.Exists(baseDir)) Directory.Delete(baseDir, recursive: true);
    }

    private string Folder(params string[] segments) => Directory.CreateDirectory(Path.Combine([baseDir, .. segments])).FullName;

    private string Link(string name, string target)
    {
        Directory.CreateDirectory(baseDir);
        return Directory.CreateSymbolicLink(Path.Combine(baseDir, name), target).FullName;
    }

    private string RefusalOf(IConfiguration configuration) =>
        Assert.Throws<InvalidOperationException>(() => ImageCachePathGuard.Validate(configuration, ContentRoot)).Message;

    [Theory]
    [InlineData("")]
    [InlineData("keys")]
    public void Validate_Throws_WhenTheKeyRingIsInOrIsTheCache(string subfolder)
    {
        var cache = Path.Combine(baseDir, "cache");

        var message = RefusalOf(Config(cache: cache, keys: Path.Combine(cache, subfolder)));

        Assert.Contains("DataProtection__KeysPath", message);
        Assert.Contains("move each folder named above out of it, with its files", message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    [InlineData("data/keys")]
    [InlineData("cache-keys")]
    public void Validate_Passes_ForAKeyRingThatIsUnsetOrElsewhere(string? keys)
    {
        if (!string.IsNullOrWhiteSpace(keys)) keys = Path.Combine(baseDir, keys);
        ImageCachePathGuard.Validate(Config(cache: Path.Combine(baseDir, "cache"), keys: keys), ContentRoot);
    }

    [Fact]
    public void Validate_ReadsARelativeKeyRingFromTheWorkingDirectory()
    {
        var relative = Path.Combine("guard-" + Guid.NewGuid().ToString("N"), "keys");

        RefusalOf(Config(cache: Path.GetDirectoryName(Path.GetFullPath(relative)), keys: relative));
        ImageCachePathGuard.Validate(Config(cache: Path.Combine(baseDir, "cache"), keys: relative), ContentRoot);
    }

    [Fact]
    public void Validate_Throws_WhenADurableFolderReachesTheCacheThroughALink()
    {
        if (OperatingSystem.IsWindows()) return;
        var cache = Folder("cache");
        var data = Link("data", cache);

        // objects doesn't exist yet: only its parent is a link.
        var message = RefusalOf(Config(cache: cache, objects: Path.Combine(data, "objects")));

        Assert.Contains($"'{Path.Combine(data, "objects")}'", message);
        Assert.Contains(Path.Combine("cache", "objects") + "' through a symbolic link", message);
    }

    [Fact]
    public void Validate_Throws_WhenTheCacheIsALinkToAFolderHoldingDurableData()
    {
        if (OperatingSystem.IsWindows()) return;
        var volume = Folder("volume");

        var message = RefusalOf(Config(cache: Link("cache", volume) + Path.DirectorySeparatorChar, objects: Path.Combine(volume, "objects")));

        Assert.Contains("it contains the object store", message);
        Assert.Contains("same directory", RefusalOf(Config(cache: Path.Combine(baseDir, "cache"), backups: volume)));
    }

    [Fact]
    public void Validate_Passes_ForLinkedFoldersThatDontOverlap()
    {
        if (OperatingSystem.IsWindows()) return;
        var cache = Link("cache", Folder("disk1", "cache"));
        var objects = Link("objects", Folder("disk1", "cache-objects"));
        var backups = Link("backups", Path.Combine(baseDir, "not-mounted"));

        ImageCachePathGuard.Validate(Config(cache: cache, objects: objects, backups: backups, keys: Path.Combine(baseDir, "keys")), ContentRoot);
        // The cache inside a durable folder stays allowed, also through a link.
        ImageCachePathGuard.Validate(Config(cache: Link("linked-cache", Folder("data", "cache"))), ContentRoot);
    }

    [Fact]
    public void Validate_Passes_ForPathsThatDifferOnlyInCase_OnLinux()
    {
        if (!OperatingSystem.IsLinux()) return;

        ImageCachePathGuard.Validate(Config(cache: Folder("Volume"), objects: Folder("volume", "objects")), ContentRoot);
    }

    [Fact]
    public void Validate_Passes_WhenAParentFolderCantBeRead()
    {
        if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess) return;
        var locked = Folder("locked");
        Directory.CreateSymbolicLink(Path.Combine(locked, "objects"), Folder("elsewhere"));
        File.SetUnixFileMode(locked, UnixFileMode.None);
        try
        {
            ImageCachePathGuard.Validate(Config(cache: Folder("cache"), objects: Path.Combine(locked, "objects")), ContentRoot);
        }
        finally
        {
            File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact]
    public void Validate_Passes_ForDisjointPaths()
    {
        ImageCachePathGuard.Validate(Config(cache: Path.Combine(baseDir, "cache")), ContentRoot);
    }

    [Fact]
    public void Validate_Passes_ForTheDefaultCacheInsideTheContentRoot()
    {
        // The reverse case — the cache inside a durable folder — is the default <ContentRoot>/cache and stays allowed.
        ImageCachePathGuard.Validate(Config(database: Path.Combine(ContentRoot, "Javbuddy.db")), ContentRoot);
    }

    [Fact]
    public void Validate_Passes_ForASiblingWhoseNameStartsWithTheCacheName()
    {
        // /x/cache must not be taken to contain /x/cache-objects.
        ImageCachePathGuard.Validate(Config(cache: Path.Combine(baseDir, "cache"), objects: Path.Combine(baseDir, "cache-objects")), ContentRoot);
    }

    [Fact]
    public void Validate_Throws_WhenTheObjectStoreIsInsideTheCache()
    {
        var cache = Path.Combine(baseDir, "volume");
        var objects = Path.Combine(cache, "objects");

        var error = Assert.Throws<InvalidOperationException>(() => ImageCachePathGuard.Validate(Config(cache: cache, objects: objects), ContentRoot));

        Assert.Contains($"'{cache}'", error.Message);
        Assert.Contains($"'{objects}'", error.Message);
        Assert.Contains("object store", error.Message);
        Assert.Contains("dedicated directory", error.Message);
    }

    [Fact]
    public void Validate_Throws_WhenTheDataDirectoryIsTheCache()
    {
        var shared = Path.Combine(baseDir, "data");

        var error = Assert.Throws<InvalidOperationException>(() =>
            ImageCachePathGuard.Validate(Config(cache: shared + Path.DirectorySeparatorChar, database: Path.Combine(shared, "Javbuddy.db")), ContentRoot));

        Assert.Contains("data directory", error.Message);
        Assert.Contains("same directory", error.Message);
    }

    [Fact]
    public void Validate_Throws_WhenTheBackupFolderIsInsideTheCache()
    {
        var cache = Path.Combine(baseDir, "cache");

        var error = Assert.Throws<InvalidOperationException>(() =>
            ImageCachePathGuard.Validate(Config(cache: cache, backups: Path.Combine(cache, "backups")), ContentRoot));

        Assert.Contains("backup folder", error.Message);
    }

    [Fact]
    public void Validate_Throws_WhenTheCacheIsAnAncestorOfTheContentRoot()
    {
        var error = Assert.Throws<InvalidOperationException>(() => ImageCachePathGuard.Validate(Config(cache: baseDir), ContentRoot));

        Assert.Contains("content root", error.Message);
        Assert.Contains($"'{ContentRoot}'", error.Message);
    }

    [Fact]
    public void FindConflicts_NormalizesTrailingSeparatorsAndRelativeSegments()
    {
        var cache = Path.Combine(baseDir, "cache") + Path.DirectorySeparatorChar;
        var objects = Path.Combine(baseDir, "other", "..", "cache", "objects") + Path.DirectorySeparatorChar;

        var message = ImageCachePathGuard.FindConflicts(cache, [new DurableLocation("object store", "ObjectStore__Path", objects)]);

        Assert.NotNull(message);
        Assert.Contains($"'{Path.Combine(baseDir, "cache", "objects")}'", message);
    }

    [Fact]
    public void IsSameOrInside_HandlesAFilesystemRootCache()
    {
        var fsRoot = Path.GetPathRoot(Path.GetTempPath())!;

        Assert.True(ImageCachePathGuard.IsSameOrInside(ImageCachePathGuard.Normalize(baseDir), ImageCachePathGuard.Normalize(fsRoot)));
    }
}
