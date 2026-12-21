using Javbuddy.Services.Images;
using Microsoft.Extensions.Configuration;

namespace Javbuddy.Tests.Services.Images;

/// <summary>Regression for #265: the app refuses to start when the image cache root holds a durable location. The paths
/// are only resolved, never created, so nothing touches the filesystem.</summary>
public class ImageCachePathGuardTests
{
    private readonly string baseDir = Path.Combine(Path.GetTempPath(), "javbuddy-guard-" + Guid.NewGuid().ToString("N"));

    private string ContentRoot => Path.Combine(baseDir, "app");

    private IConfiguration Config(string? cache = null, string? objects = null, string? backups = null, string? database = null) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ImageCache:Path"] = cache,
            ["ObjectStore:Path"] = objects ?? Path.Combine(baseDir, "objects"),
            ["Backup:Path"] = backups ?? Path.Combine(baseDir, "backups"),
            ["ConnectionStrings:Default"] = $"Data Source={database ?? Path.Combine(baseDir, "data", "Javbuddy.db")}",
        }).Build();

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
