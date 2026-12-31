using System.Text;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.LocalLibrary;
using Javbuddy.Services.Nfo;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Javbuddy.Tests.Services.Nfo;

/// <summary>LIB-4: .nfo files in other encodings than UTF-8, from the file through the raw editor, the history and the pushes and
/// back to the file.</summary>
public sealed class NfoEncodingTests : IDisposable
{
    private const string JavinizerGo = """
        <?xml version="1.0" encoding="UTF-8"?>
        <!-- written by hand -->
        <movie>
          <title>ENC-001 An Example Title</title>
          <originaltitle>サンプルタイトル</originaltitle>
          <uniqueid type="contentid" default="true">ENC-001</uniqueid>
          <ratings>
            <rating name="r18dev" max="10" default="true"><value>8</value></rating>
          </ratings>
          <actor>
            <name>例 花子</name>
          </actor>
          <set>
            <name>シリーズ</name>
          </set>
          <custom kept="yes">独自 &amp; <![CDATA[<b>]]></custom>
        </movie>
        """;

    private const string Classic = """
        <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
        <movie>
            <title>ENC-001 Another Example Title</title>
            <originaltitle>別のタイトル</originaltitle>
            <rating></rating>
            <mpaa>XXX</mpaa>
            <set></set>
            <tag></tag>
            <actor>
                <name>例 花子</name>
                <thumb></thumb>
                <role>Actress</role>
            </actor>
        </movie>
        """;

    private readonly TestDbContextFactory factory = new();
    private readonly TempDirectory root = new();
    private readonly TestLocalLibrary library;
    private readonly NfoHistoryService history;
    private readonly NfoSyncService sync;
    private readonly string nfoPath;

    public NfoEncodingTests()
    {
        library = TestLocalLibrary.Over(factory, root.Path);
        var gate = new DatabaseMaintenanceGate();
        history = new NfoHistoryService(factory, library, gate, TimeProvider.System);
        sync = new NfoSyncService(factory, library, NullLogger<NfoSyncService>.Instance, gate, TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());
        nfoPath = Path.Combine(root.AddMovieFolder("ENC-001"), "ENC-001.nfo");
    }

    public void Dispose()
    {
        factory.Dispose();
        root.Dispose();
    }

    private static Encoding Get(string name) => CodePagesEncodingProvider.Instance.GetEncoding(name) ?? Encoding.GetEncoding(name);

    private static string Lines(string text, string lineEnding) => text.ReplaceLineEndings(lineEnding);

    private async Task<int> AddMovieAsync(string? title = null) =>
        (await factory.AddAsync(new Movie { Code = "ENC-001", Status = MovieStatus.Got, MetaTitle = title })).Id;

    public static TheoryData<string, string, bool, string> Files()
    {
        var data = new TheoryData<string, string, bool, string>();
        foreach (var dialect in new[] { "javinizer-go", "classic" })
        {
            foreach (var lineEnding in new[] { "\n", "\r\n" })
            {
                data.Add(dialect, "utf-8", false, lineEnding);
                data.Add(dialect, "utf-8", true, lineEnding);
                data.Add(dialect, "utf-16", true, lineEnding);
                data.Add(dialect, "utf-16", false, lineEnding);
                data.Add(dialect, "utf-16BE", true, lineEnding);
                data.Add(dialect, "shift_jis", false, lineEnding);
                data.Add(dialect, "euc-jp", false, lineEnding);
                data.Add(dialect, "iso-2022-jp", false, lineEnding);
            }
        }
        return data;
    }

    /// <summary>Writes the .nfo in an encoding its declaration names, and returns its text.</summary>
    private string WriteNfo(string dialect, string encoding, bool bom, string lineEnding)
    {
        var text = Lines(dialect == "classic" ? Classic : JavinizerGo, lineEnding);
        if (encoding != "utf-8") text = text.Replace("UTF-8", encoding);
        var target = Get(encoding);
        File.WriteAllBytes(nfoPath, [.. bom ? target.GetPreamble() : [], .. target.GetBytes(text)]);
        return text;
    }

    /// <summary>The .nfo as strict UTF-8 without a byte order mark.</summary>
    private string ReadUtf8()
    {
        var bytes = File.ReadAllBytes(nfoPath);
        Assert.False(bytes is [0xEF, 0xBB, 0xBF, ..]);
        return new UTF8Encoding(false, true).GetString(bytes);
    }

    private static string AsWritten(string text, string encoding) => encoding == "utf-8" ? text : text.Replace($"\"{encoding}\"", "\"utf-8\"");

    [Theory]
    [MemberData(nameof(Files))]
    public async Task RawEdit_KeepsEveryCharacter_InTheFileAndTheHistory_AndCanBeUndone(string dialect, string encoding, bool bom, string lineEnding)
    {
        var text = WriteNfo(dialect, encoding, bom, lineEnding);
        var movieId = await AddMovieAsync();

        var opened = await library.GetRawNfoAsync("ENC-001");
        Assert.Equal(text, opened);

        var edited = opened!.Replace("Example Title", "Edited Title");
        Assert.Equal(ConditionalNfoSaveResult.Saved, await history.SaveIfUnchangedAsync(movieId, opened, edited));
        Assert.Equal(AsWritten(edited, encoding), ReadUtf8());

        // The editor goes on with the text it saved, not with a new read.
        var again = edited.Replace("Edited", "Edited Twice");
        Assert.Equal(ConditionalNfoSaveResult.Saved, await history.SaveIfUnchangedAsync(movieId, edited, again));

        var generations = await history.GetGenerationsAsync(movieId);
        Assert.Equal([edited, text], generations.Select(g => g.Content));
        Assert.Equal(NfoRestoreResult.Restored, await history.RestoreAsync(movieId, generations[1].Id, again));
        Assert.Equal(AsWritten(text, encoding), ReadUtf8());
        Assert.Null((await LocalNfoParser.ParseAsync(nfoPath, CancellationToken.None)).Error);
    }

    [Theory]
    [MemberData(nameof(Files))]
    public async Task Push_ChangesOnlyItsField(string dialect, string encoding, bool bom, string lineEnding)
    {
        var text = WriteNfo(dialect, encoding, bom, lineEnding);
        var movieId = await AddMovieAsync("New title é");

        Assert.True(await sync.SyncMovieMetadataToNfoAsync(movieId));

        var oldTitle = dialect == "classic" ? "ENC-001 Another Example Title" : "ENC-001 An Example Title";
        // XmlWriter writes the declared encoding in lower case.
        var expected = AsWritten(text, encoding).Replace("UTF-8", "utf-8").Replace(oldTitle, "New title é");
        Assert.Equal(expected, ReadUtf8());
        Assert.Equal([text], (await history.GetGenerationsAsync(movieId)).Select(g => g.Content));
    }

    [Theory]
    [MemberData(nameof(Files))]
    public async Task Parser_ReadsTheSameText(string dialect, string encoding, bool bom, string lineEnding)
    {
        WriteNfo(dialect, encoding, bom, lineEnding);

        var (metadata, error) = await LocalNfoParser.ParseAsync(nfoPath, CancellationToken.None);

        Assert.Null(error);
        Assert.Equal("例 花子", Assert.Single(metadata!.Actors).Name);
    }

    public static TheoryData<string, byte[]> Uncertain => new()
    {
        { "unknown name", "<?xml version=\"1.0\" encoding=\"x-made-up\"?><movie><title>T</title></movie>"u8.ToArray() },
        { "UTF-8 declared as Shift_JIS", "<?xml version=\"1.0\" encoding=\"Shift_JIS\"?><movie><title>サンプル</title></movie>"u8.ToArray() },
        { "Latin 1 declared as ASCII", Encoding.Latin1.GetBytes("<?xml version=\"1.0\" encoding=\"us-ascii\"?><movie><title>Café</title></movie>") },
        { "Shift_JIS declared as UTF-8", Get("shift_jis").GetBytes("<?xml version=\"1.0\" encoding=\"UTF-8\"?><movie><title>サンプル</title></movie>") },
        { "Shift_JIS without a declaration", Get("shift_jis").GetBytes("<movie><title>サンプル</title></movie>") },
        { "half a UTF-16 character", [0xFF, 0xFE, (byte)'<', 0, (byte)'m'] },
        { "EBCDIC in name only", "<?xml version=\"1.0\" encoding=\"IBM037\"?><movie><title>T</title></movie>"u8.ToArray() },
    };

    [Theory]
    [MemberData(nameof(Uncertain))]
    public async Task AnUncertainEncoding_IsRefusedEverywhere_AndTheFileStaysAsItIs(string what, byte[] bytes)
    {
        _ = what;
        File.WriteAllBytes(nfoPath, bytes);
        var movieId = await AddMovieAsync("New title");

        await Assert.ThrowsAsync<NfoEncodingException>(() => library.GetRawNfoAsync("ENC-001"));
        Assert.NotNull((await LocalNfoParser.ParseAsync(nfoPath, CancellationToken.None)).Error);
        Assert.False(await sync.SyncMovieMetadataToNfoAsync(movieId));
        Assert.Null(await sync.GenerateProposedNfoAsync(movieId));
        Assert.True((await sync.CheckMovieNfoConflictAsync(movieId)).Unreadable);
        Assert.False((await sync.ImportMovieNfoAsync(movieId, "<movie/>")).Success);

        Assert.Equal(bytes, File.ReadAllBytes(nfoPath));
        Assert.Single(Directory.EnumerateFiles(Path.GetDirectoryName(nfoPath)!));
    }

    [Theory]
    [InlineData("utf-16")]
    [InlineData("utf8")]
    [InlineData("iso-8859-1")]
    [InlineData("latin1")]
    [InlineData("us-ascii")]
    public async Task Utf8TextUnderAnotherName_IsReadAndPutRight(string declared)
    {
        // What a .NET program writes that saves the text of a StringWriter as UTF-8.
        var text = $"<?xml version=\"1.0\" encoding=\"{declared}\"?>\n<movie><title>サンプル</title></movie>";
        File.WriteAllText(nfoPath, text);
        var movieId = await AddMovieAsync();

        Assert.Equal(text, await library.GetRawNfoAsync("ENC-001"));
        Assert.Equal("サンプル", (await LocalNfoParser.ParseAsync(nfoPath, CancellationToken.None)).Metadata?.Title);
        Assert.Equal(ConditionalNfoSaveResult.Saved, await history.SaveIfUnchangedAsync(movieId, text, text.Replace("プル", "プルー")));

        Assert.Equal("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<movie><title>サンプルー</title></movie>", ReadUtf8());
    }

    [Fact]
    public async Task RealLatin1Text_IsReadAsLatin1()
    {
        const string text = "<?xml version=\"1.0\" encoding=\"iso-8859-1\"?><movie><title>Café</title></movie>";
        File.WriteAllBytes(nfoPath, Encoding.Latin1.GetBytes(text));

        Assert.Equal(text, await library.GetRawNfoAsync("ENC-001"));
    }

    [Theory]
    [InlineData("<movie>\r\n  <title>Old</title>\n</movie>\n", "<movie>\r\n  <title>New</title>\r\n</movie>\r\n")]
    [InlineData("<movie>\n  <title>Old</title>\r\n</movie>\r\n", "<movie>\n  <title>New</title>\n</movie>\n")]
    public async Task Push_GivesMixedLineEndingsTheFirstLines(string text, string expected)
    {
        File.WriteAllText(nfoPath, text);

        Assert.True(await sync.SyncMovieMetadataToNfoAsync(await AddMovieAsync("New")));

        Assert.Equal(expected, ReadUtf8());
    }

    [Theory]
    [InlineData("<movie><title>サンプル")]
    [InlineData("<?xml version=\"1.0\" encoding=\"Shift_JIS\"?><movie><title>サンプル</movie>")]
    [InlineData("")]
    public async Task MalformedXml_OpensInTheEditorToBeRepaired_ButIsNeverPushedTo(string text)
    {
        var bytes = Get(text.Contains("Shift_JIS") ? "shift_jis" : "utf-8").GetBytes(text);
        File.WriteAllBytes(nfoPath, bytes);
        var movieId = await AddMovieAsync("New title");

        Assert.Equal(text, await library.GetRawNfoAsync("ENC-001"));
        Assert.False(await sync.SyncMovieMetadataToNfoAsync(movieId));
        Assert.Equal(bytes, File.ReadAllBytes(nfoPath));

        Assert.Equal(ConditionalNfoSaveResult.Saved, await history.SaveIfUnchangedAsync(movieId, text, "<movie><title>サンプル</title></movie>"));
        Assert.Equal("<movie><title>サンプル</title></movie>", ReadUtf8());
    }

    [Theory]
    [InlineData("<movie/>", "<movie/>")]
    [InlineData("<?xml version=\"1.0\"?><movie/>", "<?xml version=\"1.0\"?><movie/>")]
    [InlineData("<?xml version=\"1.0\" encoding=\"UTF-8\"?><movie/>", "<?xml version=\"1.0\" encoding=\"UTF-8\"?><movie/>")]
    [InlineData("<?xml version='1.0' encoding = 'EUC-JP' standalone='yes'?><movie/>", "<?xml version='1.0' encoding = 'utf-8' standalone='yes'?><movie/>")]
    [InlineData("<movie><plot>encoding=\"EUC-JP\"</plot></movie>", "<movie><plot>encoding=\"EUC-JP\"</plot></movie>")]
    [InlineData("<?xml version=\"1.0\"?><movie a=\"\" encoding=\"EUC-JP\"/>", "<?xml version=\"1.0\"?><movie a=\"\" encoding=\"EUC-JP\"/>")]
    public void DeclareUtf8_ChangesOnlyTheNameInTheDeclaration(string text, string expected) =>
        Assert.Equal(expected, NfoText.DeclareUtf8(text));
}
