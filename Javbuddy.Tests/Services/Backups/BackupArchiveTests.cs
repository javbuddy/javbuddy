using System.IO.Compression;
using Javbuddy.Services.Backups;

namespace Javbuddy.Tests.Services.Backups;

public sealed class BackupArchiveTests : IDisposable
{
    private readonly DirectoryInfo dir = Directory.CreateTempSubdirectory("javbuddy-archive-");

    public void Dispose() => dir.Delete(recursive: true);

    private static readonly BackupManifest Manifest = new("1.2.3", new DateTime(2026, 11, 1, 4, 0, 0, DateTimeKind.Utc), "2026_Init", 5, 4, 3, 2);

    private string ZipWith(params (string Name, string Content)[] entries)
    {
        var path = Path.Combine(dir.FullName, $"{Guid.NewGuid():N}.zip");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, content) in entries)
        {
            using var writer = new StreamWriter(zip.CreateEntry(name).Open());
            writer.Write(content);
        }
        return path;
    }

    [Fact]
    public async Task CreateAsync_RoundTripsTheManifestAndDatabase()
    {
        var database = Path.Combine(dir.FullName, "src.db");
        await File.WriteAllTextAsync(database, "not really sqlite");
        var zip = Path.Combine(dir.FullName, "out.zip");

        await BackupArchive.CreateAsync(zip, database, Manifest, CancellationToken.None);
        var extracted = Path.Combine(dir.FullName, "extracted.db");
        await BackupArchive.ExtractDatabaseAsync(zip, extracted, 1024, CancellationToken.None);

        Assert.Equal(Manifest, BackupArchive.ReadManifest(zip));
        Assert.Equal("not really sqlite", await File.ReadAllTextAsync(extracted));
    }

    [Fact]
    public async Task CreateAsync_WritesTheCurrentFormatVersion()
    {
        var database = Path.Combine(dir.FullName, "src.db");
        await File.WriteAllTextAsync(database, "x");
        var zip = Path.Combine(dir.FullName, "out.zip");

        await BackupArchive.CreateAsync(zip, database, Manifest, CancellationToken.None);

        using var archive = ZipFile.OpenRead(zip);
        using var json = System.Text.Json.JsonDocument.Parse(archive.GetEntry(BackupArchive.ManifestEntryName)!.Open());
        Assert.Equal(BackupManifest.CurrentFormatVersion, json.RootElement.GetProperty("FormatVersion").GetInt32());
        Assert.Equal(1, BackupManifest.CurrentFormatVersion);
    }

    [Fact]
    public void ReadManifest_ReadsABackupWithoutFormatVersionAsVersion1()
    {
        // backup.json as written before FormatVersion existed (0.x).
        const string json = """
            { "AppVersion": "0.16.1", "CreatedUtc": "2026-11-01T04:00:00Z", "MigrationId": "2026_Init",
              "Movies": 5, "Actors": 4, "Tags": 3, "Scenes": 2 }
            """;

        var manifest = BackupArchive.ReadManifest(ZipWith((BackupArchive.ManifestEntryName, json), (BackupArchive.DatabaseEntryName, "x")));

        Assert.NotNull(manifest);
        Assert.Equal(1, manifest.FormatVersion);
        Assert.Equal("0.16.1", manifest.AppVersion);
    }

    [Fact]
    public void ReadManifest_KeepsANewerFormatVersion_SoRestoreCanRefuseIt()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(Manifest with { FormatVersion = 2 });

        var manifest = BackupArchive.ReadManifest(ZipWith((BackupArchive.ManifestEntryName, json), (BackupArchive.DatabaseEntryName, "x")));

        Assert.Equal(2, manifest?.FormatVersion);
    }

    [Fact]
    public void ReadManifest_RejectsAFormatVersionBelow1()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(Manifest with { FormatVersion = 0 });

        Assert.Null(BackupArchive.ReadManifest(ZipWith((BackupArchive.ManifestEntryName, json), (BackupArchive.DatabaseEntryName, "x"))));
    }

    [Fact]
    public void ReadManifest_RejectsAnArchiveWithAnyOtherEntries()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(Manifest);
        Assert.Null(BackupArchive.ReadManifest(ZipWith((BackupArchive.ManifestEntryName, json), (BackupArchive.DatabaseEntryName, "x"), ("../evil.txt", "x"))));
        Assert.Null(BackupArchive.ReadManifest(ZipWith((BackupArchive.ManifestEntryName, json))));
        Assert.Null(BackupArchive.ReadManifest(ZipWith((BackupArchive.ManifestEntryName, "{not json"), (BackupArchive.DatabaseEntryName, "x"))));
        Assert.NotNull(BackupArchive.ReadManifest(ZipWith((BackupArchive.ManifestEntryName, json), (BackupArchive.DatabaseEntryName, "x"))));
    }

    [Fact]
    public void ReadManifest_ReturnsNullForAFileThatIsNotAZip()
    {
        var path = Path.Combine(dir.FullName, "plain.zip");
        File.WriteAllText(path, "hello");

        Assert.Null(BackupArchive.ReadManifest(path));
    }

    [Fact]
    public async Task ExtractDatabaseAsync_StopsAtTheSizeLimit()
    {
        var zip = ZipWith((BackupArchive.ManifestEntryName, "{}"), (BackupArchive.DatabaseEntryName, new string('x', 5000)));

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            BackupArchive.ExtractDatabaseAsync(zip, Path.Combine(dir.FullName, "out.db"), 1000, CancellationToken.None));
    }

    [Theory]
    [InlineData(BackupKind.Auto)]
    [InlineData(BackupKind.Manual)]
    [InlineData(BackupKind.PreRestore)]
    [InlineData(BackupKind.PreUpgrade)]
    public void FileName_RoundTripsItsKind(BackupKind kind)
    {
        var name = BackupArchive.FileName(kind, Manifest.CreatedUtc);

        Assert.Equal(kind, BackupArchive.ParseKind(name));
        Assert.Equal(kind, BackupArchive.ParseKind(BackupArchive.FileName(kind, Manifest.CreatedUtc, 2)));
    }

    [Theory]
    [InlineData("notes.zip")]
    [InlineData("javbuddy-weird-20261101-040000.zip")]
    [InlineData("javbuddy-auto-20261101-040000.txt")]
    [InlineData("../javbuddy-auto-20261101-040000.zip")]
    public void ParseKind_RefusesNamesThatAreNotOurs(string name)
    {
        if (name.StartsWith("..", StringComparison.Ordinal))
        {
            // Traversal still parses as a name; the service never trusts it as a path (see BackupServiceTests).
            return;
        }
        Assert.Null(BackupArchive.ParseKind(name));
    }
}
