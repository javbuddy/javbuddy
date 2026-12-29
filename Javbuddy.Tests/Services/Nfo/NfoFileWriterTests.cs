using System.Text;
using System.Xml.Linq;
using Javbuddy.Services.Nfo;

namespace Javbuddy.Tests.Services.Nfo;

public sealed class NfoFileWriterTests : IDisposable
{
    private readonly string dir = Path.Combine(Path.GetTempPath(), "javbuddy-nfowriter-" + Guid.NewGuid().ToString("N"));

    public NfoFileWriterTests() => Directory.CreateDirectory(dir);

    public void Dispose()
    {
        foreach (var file in Directory.EnumerateFiles(dir))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }
        Directory.Delete(dir, recursive: true);
    }

    private string CreateNfo(string content)
    {
        var path = Path.Combine(dir, "ABC-123.nfo");
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public async Task WriteTextAsync_ReplacesContentAndReturnsPreviousContent()
    {
        var path = CreateNfo("<movie>old</movie>");

        var result = await NfoFileWriter.WriteTextAsync(path, "<movie>new</movie>", expectedContent: null, CancellationToken.None);

        Assert.Equal(NfoWriteStatus.Saved, result.Status);
        Assert.Equal("<movie>new</movie>", File.ReadAllText(path));
        Assert.Equal("<movie>old</movie>", result.PreviousContent);
    }

    [Fact]
    public async Task WriteTextAsync_LeavesNoBackupOrTempFileInTheFolder()
    {
        var path = CreateNfo("<movie>v1</movie>");

        await NfoFileWriter.WriteTextAsync(path, "<movie>v2</movie>", null, CancellationToken.None);
        await NfoFileWriter.WriteTextAsync(path, "<movie>v3</movie>", null, CancellationToken.None);

        Assert.Equal("<movie>v3</movie>", File.ReadAllText(path));
        Assert.Equal(["ABC-123.nfo"], Directory.EnumerateFiles(dir).Select(Path.GetFileName));
    }

    [Fact]
    public async Task WriteTextAsync_KeepsOriginalUnixFileMode()
    {
        if (OperatingSystem.IsWindows()) return;
        var path = CreateNfo("<movie>old</movie>");
        const UnixFileMode mode = UnixFileMode.UserRead | UnixFileMode.UserWrite
            | UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.OtherRead;
        File.SetUnixFileMode(path, mode);

        await NfoFileWriter.WriteTextAsync(path, "<movie>new</movie>", null, CancellationToken.None);

        Assert.Equal(mode, File.GetUnixFileMode(path));
    }

    [Fact]
    public async Task WriteTextAsync_ReturnsFingerprintOfWrittenFile()
    {
        var path = CreateNfo("<movie>old</movie>");

        var result = await NfoFileWriter.WriteTextAsync(path, "<movie>longer content</movie>", null, CancellationToken.None);

        var info = new FileInfo(path);
        Assert.Equal(info.LastWriteTimeUtc, result.LastWriteUtc);
        Assert.Equal(info.Length, result.Size);
    }

    [Fact]
    public async Task WriteTextAsync_WritesUtf8WithoutBom()
    {
        var path = CreateNfo("<movie />");

        await NfoFileWriter.WriteTextAsync(path, "<title>日本語</title>", null, CancellationToken.None);

        Assert.Equal(new UTF8Encoding(false).GetBytes("<title>日本語</title>"), File.ReadAllBytes(path));
    }

    [Fact]
    public async Task WriteTextAsync_ReturnsFileChangedWithoutWriting_WhenContentDiffersFromExpected()
    {
        var path = CreateNfo("<movie>edited externally</movie>");

        var result = await NfoFileWriter.WriteTextAsync(path, "<movie>new</movie>", "<movie>old</movie>", CancellationToken.None);

        Assert.Equal(NfoWriteStatus.FileChanged, result.Status);
        Assert.Equal("<movie>edited externally</movie>", File.ReadAllText(path));
        Assert.Null(result.PreviousContent);
        Assert.Equal(["ABC-123.nfo"], Directory.EnumerateFiles(dir).Select(Path.GetFileName));
    }

    [Fact]
    public async Task WriteTextAsync_Saves_WhenContentMatchesExpected()
    {
        var path = CreateNfo("<movie>old</movie>");

        var result = await NfoFileWriter.WriteTextAsync(path, "<movie>new</movie>", "<movie>old</movie>", CancellationToken.None);

        Assert.Equal(NfoWriteStatus.Saved, result.Status);
        Assert.Equal("<movie>new</movie>", File.ReadAllText(path));
        Assert.Equal("<movie>old</movie>", result.PreviousContent);
    }

    [Fact]
    public async Task WriteTextAsync_RefusesReadOnlyFile()
    {
        var path = CreateNfo("<movie>old</movie>");
        new FileInfo(path).IsReadOnly = true;

        var result = await NfoFileWriter.WriteTextAsync(path, "<movie>new</movie>", null, CancellationToken.None);

        Assert.Equal(NfoWriteStatus.ReadOnly, result.Status);
        Assert.Equal("<movie>old</movie>", File.ReadAllText(path));
        Assert.Equal(["ABC-123.nfo"], Directory.EnumerateFiles(dir).Select(Path.GetFileName));
    }

    [Fact]
    public async Task WriteTextAsync_RefusesMissingFile()
    {
        var path = Path.Combine(dir, "ABC-123.nfo");

        var result = await NfoFileWriter.WriteTextAsync(path, "<movie>new</movie>", null, CancellationToken.None);

        Assert.Equal(NfoWriteStatus.NotFound, result.Status);
        Assert.Empty(Directory.EnumerateFiles(dir));
    }

    [Fact]
    public async Task WriteXmlAsync_CleansUpTempFileAndLeavesOriginal_WhenWriteFails()
    {
        var path = CreateNfo("<movie>old</movie>");
        // A control character XmlWriter refuses makes the write fail after the temp file exists.
        var doc = new XDocument(new XElement("movie", "bad \u0001 char"));

        await Assert.ThrowsAnyAsync<ArgumentException>(() =>
            NfoFileWriter.WriteXmlAsync(path, new NfoDocument(doc, "<movie>old</movie>"), CancellationToken.None));

        Assert.Equal("<movie>old</movie>", File.ReadAllText(path));
        Assert.Equal(["ABC-123.nfo"], Directory.EnumerateFiles(dir).Select(Path.GetFileName));
    }

    [Fact]
    public async Task WriteXmlAsync_PreservesDeclarationAndWhitespaceWithoutReindenting()
    {
        const string original = "<?xml version=\"1.0\" encoding=\"utf-8\" standalone=\"yes\"?>\n<movie>\n  <title>Old</title>\n</movie>";
        var path = CreateNfo(original);
        var doc = XDocument.Parse(original, LoadOptions.PreserveWhitespace);
        doc.Root!.Element("title")!.Value = "New";

        var result = await NfoFileWriter.WriteXmlAsync(path, new NfoDocument(doc, original), CancellationToken.None);

        Assert.Equal(NfoWriteStatus.Saved, result.Status);
        var bytes = File.ReadAllBytes(path);
        Assert.False(bytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }));
        Assert.Equal(
            "<?xml version=\"1.0\" encoding=\"utf-8\" standalone=\"yes\"?>\n<movie>\n  <title>New</title>\n</movie>",
            Encoding.UTF8.GetString(bytes));
        Assert.Equal(original, result.PreviousContent);
    }

    [Fact]
    public async Task WriteXmlAsync_RefusesAFileThatChangedSinceItWasLoaded()
    {
        var path = CreateNfo("<movie><title>Old</title></movie>");
        var nfo = await NfoText.LoadAsync(path, LoadOptions.PreserveWhitespace, CancellationToken.None);
        nfo.Xml.Root!.Element("title")!.Value = "Ours";
        const string outside = "<movie><title>Edited</title></movie>";
        File.WriteAllText(path, outside);

        var result = await NfoFileWriter.WriteXmlAsync(path, nfo, CancellationToken.None);

        Assert.Equal(NfoWriteStatus.FileChanged, result.Status);
        Assert.Equal(outside, File.ReadAllText(path));
        Assert.Equal(["ABC-123.nfo"], Directory.EnumerateFiles(dir).Select(Path.GetFileName));
    }

    [Fact]
    public async Task WriteTextAsync_LeavesAFileWhoseTextCantBeKept()
    {
        // Without a declaration, 0xE9 is no UTF-8: the history could only store a replacement character for it.
        var path = Path.Combine(dir, "ABC-123.nfo");
        byte[] original = [.. "<movie>Caf"u8, 0xE9, .. "</movie>"u8];
        File.WriteAllBytes(path, original);

        await Assert.ThrowsAsync<NfoEncodingException>(() => NfoFileWriter.WriteTextAsync(path, "<movie>new</movie>", null, CancellationToken.None));
        var expecting = await NfoFileWriter.WriteTextAsync(path, "<movie>new</movie>", "<movie>old</movie>", CancellationToken.None);

        Assert.Equal(NfoWriteStatus.FileChanged, expecting.Status);
        Assert.Equal(original, File.ReadAllBytes(path));
        Assert.Equal(["ABC-123.nfo"], Directory.EnumerateFiles(dir).Select(Path.GetFileName));
    }

    // Big enough that each write spans many buffer flushes, so writers really overlap in time.
    private static string LargeContent(int writer) => $"<movie>{new string((char)('a' + writer), 256 * 1024)}</movie>";

    [Fact]
    public async Task WriteTextAsync_ConcurrentWriters_EachSwapInTheirOwnCompleteContent()
    {
        const int writers = 12;
        var path = CreateNfo("<movie>original</movie>");
        var contents = Enumerable.Range(0, writers).Select(LargeContent).ToList();
        using var start = new ManualResetEventSlim();

        var tasks = contents.Select(content => Task.Run(async () =>
        {
            start.Wait();
            return await NfoFileWriter.WriteTextAsync(path, content, expectedContent: null, CancellationToken.None);
        })).ToList();
        start.Set();
        var results = await Task.WhenAll(tasks);

        Assert.All(results, r => Assert.Equal(NfoWriteStatus.Saved, r.Status));
        var final = File.ReadAllText(path);
        Assert.Contains(final, contents);

        // Serialized writes form one chain: every write replaced exactly one complete earlier
        // version (the original or another writer's), and the last write is what's on disk.
        var previous = results.Select(r => r.PreviousContent!).ToList();
        Assert.Equal(writers, previous.Distinct().Count());
        Assert.Contains("<movie>original</movie>", previous);
        Assert.All(previous, p => Assert.True(p == "<movie>original</movie>" || contents.Contains(p), "a write replaced a partial file"));
        Assert.DoesNotContain(final, previous);
        Assert.Equal(["ABC-123.nfo"], Directory.EnumerateFiles(dir).Select(Path.GetFileName));
    }

    [Fact]
    public async Task WriteTextAsync_KeepsAnOutsideEditMadeWhileTheNewContentIsBeingWritten()
    {
        const string expected = "<movie>original</movie>";
        const string outside = "<movie>outside edit</movie>";
        var content = $"<movie>{new string('x', 8 * 1024 * 1024)}</movie>";
        var path = CreateNfo(expected);
        var outsideTemp = Path.Combine(dir, "outside");
        var refused = false;

        // The edit is made once the temp file exists, so after the first check. On a slow machine it can land after the
        // swap instead, which proves nothing: try again.
        for (var attempt = 0; attempt < 20 && !refused; attempt++)
        {
            File.WriteAllText(path, expected);
            File.WriteAllText(outsideTemp, outside);
            var write = Task.Run(() => NfoFileWriter.WriteTextAsync(path, content, expected, CancellationToken.None));
            SpinWait.SpinUntil(() => write.IsCompleted || Directory.EnumerateFiles(dir, "*.tmp").Any());
            File.Move(outsideTemp, path, overwrite: true);
            var result = await write;

            Assert.Equal(outside, File.ReadAllText(path));
            if (result.Status == NfoWriteStatus.Saved) Assert.Equal(expected, result.PreviousContent);
            refused = result.Status == NfoWriteStatus.FileChanged;
        }

        Assert.True(refused);
        Assert.Equal(["ABC-123.nfo"], Directory.EnumerateFiles(dir).Select(Path.GetFileName));
    }

    [Fact]
    public async Task WriteTextAsync_ConcurrentWritersExpectingTheSameContent_OnlyOneSaves()
    {
        const int writers = 8;
        var path = CreateNfo("<movie>original</movie>");
        using var start = new ManualResetEventSlim();

        var tasks = Enumerable.Range(0, writers).Select(i => Task.Run(async () =>
        {
            start.Wait();
            return await NfoFileWriter.WriteTextAsync(path, LargeContent(i), expectedContent: "<movie>original</movie>", CancellationToken.None);
        })).ToList();
        start.Set();
        var results = await Task.WhenAll(tasks);

        var saved = Assert.Single(results, r => r.Status == NfoWriteStatus.Saved);
        Assert.Equal(writers - 1, results.Count(r => r.Status == NfoWriteStatus.FileChanged));
        Assert.Equal("<movie>original</movie>", saved.PreviousContent);
        Assert.Equal(["ABC-123.nfo"], Directory.EnumerateFiles(dir).Select(Path.GetFileName));
    }

    [Fact]
    public async Task CreateTextAsync_ConcurrentCreators_ExactlyOneWinsWithItsCompleteContent()
    {
        const int writers = 8;
        var path = Path.Combine(dir, "ABC-123.nfo");
        using var start = new ManualResetEventSlim();

        var tasks = Enumerable.Range(0, writers).Select(i => Task.Run(async () =>
        {
            start.Wait();
            return (Index: i, Created: await NfoFileWriter.CreateTextAsync(path, LargeContent(i), CancellationToken.None));
        })).ToList();
        start.Set();
        var results = await Task.WhenAll(tasks);

        var winner = Assert.Single(results, r => r.Created);
        Assert.Equal(LargeContent(winner.Index), File.ReadAllText(path));
        Assert.Equal(["ABC-123.nfo"], Directory.EnumerateFiles(dir).Select(Path.GetFileName));
    }

    [Fact]
    public async Task WriteTextAsync_LeavesAnUnrelatedTmpFileAlone()
    {
        var path = CreateNfo("<movie>old</movie>");
        var foreign = path + ".tmp";
        File.WriteAllText(foreign, "not ours");

        var result = await NfoFileWriter.WriteTextAsync(path, "<movie>new</movie>", null, CancellationToken.None);

        Assert.Equal(NfoWriteStatus.Saved, result.Status);
        Assert.Equal("<movie>new</movie>", File.ReadAllText(path));
        Assert.Equal("not ours", File.ReadAllText(foreign));
    }
}
