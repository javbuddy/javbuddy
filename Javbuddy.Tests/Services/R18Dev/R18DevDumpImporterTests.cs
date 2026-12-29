using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.R18Dev;
using Javbuddy.Services.Tasks;
using Javbuddy.Startup;
using Javbuddy.Tests.TestSupport;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Javbuddy.Tests.Services.R18Dev;

/// <summary>Exercises R18DevDumpImporter.ImportAsync end to end against a small synthetic
/// pg_dump-format file (same text shape DumpParserTests builds for the parser alone), routed
/// through R18Dev:DumpSourceOverride so the test never touches the network. Focused on the
/// progress reporting added for the r18.dev import task's System &gt; Tasks live progress —
/// row counts and dump parsing itself are covered separately by DumpParserTests.</summary>
[Collection(SqlitePoolCollection.Name)]
[Trait(SerialTests.Trait, SerialTests.Value)]
public class R18DevDumpImporterTests : IDisposable
{
    private readonly string tempDir;
    private readonly TestDbContextFactory dbFactory = new();

    public R18DevDumpImporterTests()
    {
        tempDir = Directory.CreateTempSubdirectory("r18devimporttest").FullName;
    }

    public void Dispose()
    {
        dbFactory.Dispose();
        SqliteConnection.ClearAllPools();
        Directory.Delete(tempDir, recursive: true);
    }

    private const string SampleDump = """
        COPY public.derived_video (content_id, dvd_id) FROM stdin;
        abc123	SIVR-505
        def456	SIVR-506
        \.
        COPY public.derived_actress (id, name_romaji) FROM stdin;
        1	Actress One
        \.
        """;

    private R18DevDumpImporter CreateImporter(params (string Key, string? Value)[] settings)
    {
        var dumpPath = Path.Combine(tempDir, "dump.sql");
        File.WriteAllText(dumpPath, SampleDump);

        return CreateImporter(Substitute.For<IHttpClientFactory>(), dumpPath, settings);
    }

    private R18DevDumpImporter CreateImporter(IHttpClientFactory httpClientFactory, string source, params (string Key, string? Value)[] settings)
    {
        var mainDbPath = Path.Combine(tempDir, "Test.db");
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Default"] = $"Data Source={mainDbPath}",
                ["R18Dev:DumpSourceOverride"] = source,
            })
            .AddInMemoryCollection(settings.Select(s => KeyValuePair.Create(s.Key, s.Value)))
            .Build();

        return new R18DevDumpImporter(httpClientFactory, dbFactory, configuration, TimeProvider.System) { DownloadIdleTimeout = TimeSpan.FromMilliseconds(200) };
    }

    private string LiveDbPath => Path.Combine(tempDir, "Test.r18dev.db");

    private static string DumpWithVideos(int count) =>
        "COPY public.derived_video (content_id, dvd_id) FROM stdin;\n"
        + string.Concat(Enumerable.Range(1, count).Select(i => $"id{i}\tABC-{i}\n"))
        + "\\.\n";

    private Task<R18DevImportResult> ImportTextAsync(string dump)
    {
        var path = Path.Combine(tempDir, "custom.sql");
        File.WriteAllText(path, dump);
        return CreateImporter(Substitute.For<IHttpClientFactory>(), path)
            .ImportAsync(new ImmediateProgress<TaskProgress>(_ => { }));
    }

    private long LiveVideoCount()
    {
        using var connection = new SqliteConnection($"Data Source={LiveDbPath};Mode=ReadOnly;Pooling=False");
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM videos";
        return (long)cmd.ExecuteScalar()!;
    }

    private static IHttpClientFactory ServingDump(Func<HttpResponseMessage> respond)
    {
        var factory = Substitute.For<IHttpClientFactory>();
        factory.CreateClient(Arg.Any<string>()).Returns(_ => new HttpClient(new StubHandler(_ => respond())));
        return factory;
    }

    [Theory]
    [InlineData("<!DOCTYPE html><title>Just a moment...</title>", "holds no movies")]
    [InlineData("COPY public.renamed_video (content_id) FROM stdin;\nabc\n\\.\n", "holds no movies")]
    [InlineData("COPY public.derived_video (content_id, dvd_id) FROM stdin;\nabc\tABC-1\n", "middle of the derived_video table")]
    public async Task ImportAsync_BrokenDump_FailsAndKeepsTheImportedOne(string dump, string error)
    {
        Assert.True((await ImportTextAsync(DumpWithVideos(2))).Success);

        var result = await ImportTextAsync(dump);

        Assert.False(result.Success);
        Assert.Contains(error, result.ErrorMessage);
        Assert.Equal(2, LiveVideoCount());
        Assert.Empty(Directory.GetFiles(tempDir, "*.importing-*"));
    }

    [Theory]
    [InlineData(10, 4, false)]
    [InlineData(10, 5, true)]
    [InlineData(11, 5, false)]
    public async Task ImportAsync_RefusesLessThanHalfTheImportedMovies(int importedCount, int newCount, bool accepted)
    {
        Assert.True((await ImportTextAsync(DumpWithVideos(importedCount))).Success);

        var result = await ImportTextAsync(DumpWithVideos(newCount));

        Assert.Equal(accepted, result.Success);
        Assert.Equal(accepted ? newCount : importedCount, LiveVideoCount());
    }

    [Fact]
    public async Task ImportAsync_OverADumpThatWasRead_IsWhatTheNextReadSees()
    {
        var store = new R18DevDumpStore(TestConfig.Of(("ConnectionStrings:Default", $"Data Source={Path.Combine(tempDir, "Test.db")}")));
        Assert.True((await ImportTextAsync(DumpWithVideos(1))).Success);
        Assert.Null(await store.GetMovieByCodeAsync("ABC-2"));

        Assert.True((await ImportTextAsync(DumpWithVideos(2))).Success);

        Assert.NotNull(await store.GetMovieByCodeAsync("ABC-2"));
    }

    [Fact]
    public async Task ImportAsync_DetectsGzipByContent_WhenTheFinalUrlHasNoExtension()
    {
        var compressed = new MemoryStream();
        using (var gzip = new GZipStream(compressed, CompressionMode.Compress, leaveOpen: true))
        {
            gzip.Write(Encoding.UTF8.GetBytes(DumpWithVideos(3)));
        }
        var http = ServingDump(() => new HttpResponseMessage { Content = new ByteArrayContent(compressed.ToArray()) });

        var result = await CreateImporter(http, "https://dumps.invalid/latest").ImportAsync(new ImmediateProgress<TaskProgress>(_ => { }));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(3, result.VideoCount);
    }

    [Fact]
    public async Task ImportAsync_CutOffGzip_FailsAndKeepsTheImportedOne()
    {
        Assert.True((await ImportTextAsync(DumpWithVideos(2))).Success);
        var compressed = new MemoryStream();
        using (var gzip = new GZipStream(compressed, CompressionMode.Compress, leaveOpen: true))
        {
            gzip.Write(Encoding.UTF8.GetBytes(DumpWithVideos(5_000)));
        }
        // GZipStream reports no error for a missing end by default, so the parser has to notice.
        var path = Path.Combine(tempDir, "cut-off.sql.gz");
        File.WriteAllBytes(path, compressed.ToArray()[..(int)(compressed.Length / 2)]);

        var result = await CreateImporter(Substitute.For<IHttpClientFactory>(), path)
            .ImportAsync(new ImmediateProgress<TaskProgress>(_ => { }));

        Assert.False(result.Success);
        Assert.Contains("middle of the derived_video table", result.ErrorMessage);
        Assert.Equal(2, LiveVideoCount());
    }

    [Fact]
    public async Task ImportAsync_StalledDownload_FailsAfterTheIdleTimeoutAndDisposesTheResponse()
    {
        var body = new StalledStream(Encoding.UTF8.GetBytes("COPY public.derived_video (content_id) FROM stdin;\nabc\n"));
        var http = ServingDump(() => new HttpResponseMessage { Content = new StreamContent(body) });

        var result = await CreateImporter(http, "https://dumps.invalid/latest")
            .ImportAsync(new ImmediateProgress<TaskProgress>(_ => { }))
            .WaitAsync(TimeSpan.FromSeconds(30));

        Assert.False(result.Success);
        Assert.Contains("stalled", result.ErrorMessage);
        Assert.True(body.IsDisposed);
    }

    [Fact]
    public async Task ImportAsync_ErrorStatus_DisposesTheResponse()
    {
        var body = new StalledStream([]);
        var http = ServingDump(() => new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StreamContent(body) });

        var result = await CreateImporter(http, "https://dumps.invalid/latest").ImportAsync(new ImmediateProgress<TaskProgress>(_ => { }));

        Assert.False(result.Success);
        Assert.True(body.IsDisposed);
    }

    [Fact]
    public async Task ImportAsync_SendsTheAppsUserAgent()
    {
        string? userAgent = null;
        var services = new ServiceCollection();
        services.AddJavbuddyHttpClients();
        services.AddHttpClient(string.Empty).ConfigurePrimaryHttpMessageHandler(() => new StubHandler(request =>
        {
            userAgent = request.Headers.UserAgent.ToString();
            return new HttpResponseMessage { Content = new StringContent(DumpWithVideos(1)) };
        }));
        await using var provider = services.BuildServiceProvider();

        var result = await CreateImporter(provider.GetRequiredService<IHttpClientFactory>(), "https://dumps.invalid/latest")
            .ImportAsync(new ImmediateProgress<TaskProgress>(_ => { }));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(AppUserAgent.Value, userAgent);
    }

    [Fact]
    public async Task ImportAsync_CloudflareChallenge_SaysSoAndKeepsTheImportedOne()
    {
        Assert.True((await ImportTextAsync(DumpWithVideos(2))).Success);
        var http = ServingDump(() =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent("<title>Just a moment...</title>") };
            response.Headers.Add("cf-mitigated", "challenge");
            return response;
        });

        var result = await CreateImporter(http, "https://dumps.invalid/latest").ImportAsync(new ImmediateProgress<TaskProgress>(_ => { }));

        Assert.False(result.Success);
        Assert.Equal("dumps.invalid blocked the download with a bot challenge (Cloudflare).", result.ErrorMessage);
        Assert.Equal(2, LiveVideoCount());
    }

    [Fact]
    public async Task ImportAsync_ReportsRowProgressEveryTenThousandRows()
    {
        var path = Path.Combine(tempDir, "big.sql");
        File.WriteAllText(path, DumpWithVideos(25_000));
        var reports = new List<TaskProgress>();

        var result = await CreateImporter(Substitute.For<IHttpClientFactory>(), path)
            .ImportAsync(new ImmediateProgress<TaskProgress>(reports.Add));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal([0, 10_000, 20_000, 25_000],
            reports.Where(r => r.Stage == "Importing r18.dev dump").Select(r => r.Current));
    }

    /// <summary>The import commits every <see cref="R18DevDumpImporter.BatchSize"/> rows and goes on in a new transaction, as with any real dump.</summary>
    [Fact]
    public async Task ImportAsync_MoreRowsThanOneTransactionHolds_KeepsTheRowsOfEveryTableFromBothSidesOfTheCommit()
    {
        (string Table, string Stored, string Columns, string Row)[] tables =
        [
            ("derived_video", "videos", "content_id, dvd_id", "id{0}\tABC-{0}"),
            ("derived_actress", "actresses", "id, name_romaji", "{0}\tActress"),
            ("derived_video_actress", "video_actresses", "content_id, actress_id", "id{0}\t{0}"),
            ("derived_maker", "makers", "id, name_en", "{0}\tMaker"),
            ("derived_label", "labels", "id, name_en", "{0}\tLabel"),
            ("derived_series", "series", "id, name_en", "{0}\tSeries"),
            ("derived_director", "directors", "id, name_romaji", "{0}\tDirector"),
            ("derived_video_director", "video_directors", "content_id, director_id", "id{0}\t{0}"),
            ("derived_category", "categories", "id, name_en", "{0}\tCategory"),
            ("derived_video_category", "video_categories", "content_id, category_id", "id{0}\t{0}"),
            ("source_dmm_trailer", "trailers", "content_id, url", "id{0}\thttps://example.com/{0}.mp4"),
        ];
        static string Copy(string table, string columns, IEnumerable<string> rows) =>
            $"COPY public.{table} ({columns}) FROM stdin;\n{string.Concat(rows.Select(r => r + "\n"))}\\.\n";
        string OneRowEach(int id) => string.Concat(tables.Select(t => Copy(t.Table, t.Columns, [string.Format(CultureInfo.InvariantCulture, t.Row, id)])));
        // Enough for one progress report after the commit. Rows of a table with two short columns take the least time.
        const int fillerRows = R18DevDumpImporter.BatchSize + R18DevDumpImporter.ProgressEveryRows;
        var filler = Copy("derived_category", "id, name_en", Enumerable.Range(1_000, fillerRows).Select(i => $"{i}\tx"));
        var path = Path.Combine(tempDir, "custom.sql");
        await File.WriteAllTextAsync(path, OneRowEach(1) + filler + OneRowEach(2));
        long? committedMidway = null;

        var result = await CreateImporter(Substitute.For<IHttpClientFactory>(), path).ImportAsync(new ImmediateProgress<TaskProgress>(report =>
        {
            if (committedMidway is null && report.Current > R18DevDumpImporter.BatchSize) committedMidway = CountCommitted();
        }));

        Assert.True(result.Success, result.ErrorMessage);
        // The first batch: one row of each table, the rest categories.
        Assert.Equal(R18DevDumpImporter.BatchSize - (tables.Length - 1), committedMidway);
        Assert.Equal((2, 2), (result.VideoCount, result.ActressCount));
        await using var connection = new SqliteConnection($"Data Source={LiveDbPath};Mode=ReadOnly;Pooling=False");
        await connection.OpenAsync();
        foreach (var table in tables)
        {
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = $"SELECT COUNT(*) FROM {table.Stored}";
            Assert.Equal((table.Stored, table.Stored == "categories" ? fillerRows + 2L : 2L), (table.Stored, (long)(await cmd.ExecuteScalarAsync())!));
        }

        // Another connection only sees what is committed.
        long CountCommitted()
        {
            using var other = new SqliteConnection($"Data Source={Assert.Single(Directory.GetFiles(tempDir, "*.importing-*"), f => !f.EndsWith("-journal", StringComparison.Ordinal))};Mode=ReadOnly;Pooling=False");
            other.Open();
            using var cmd = other.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM categories";
            return (long)cmd.ExecuteScalar()!;
        }
    }

    [Fact]
    public async Task ImportAsync_OnPostgres_CreatesTheDataFolderItLivesIn()
    {
        // With Postgres there's no database file to sit next to: the dump goes in Data:Path, which may not exist yet.
        var dataFolder = Path.Combine(tempDir, "not", "there", "yet");
        var importer = CreateImporter(
            ("Database:Provider", "Postgres"),
            ("ConnectionStrings:Default", "Host=db;Database=javbuddy"),
            ("Data:Path", dataFolder));

        var result = await importer.ImportAsync(new ImmediateProgress<TaskProgress>(_ => { }));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.True(File.Exists(Path.Combine(dataFolder, "Javbuddy.r18dev.db")));
    }

    [Fact]
    public async Task ImportAsync_ReportsDownloadThenImportStages()
    {
        var importer = CreateImporter();
        var reports = new List<TaskProgress>();
        var progress = new ImmediateProgress<TaskProgress>(reports.Add);

        var result = await importer.ImportAsync(progress);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(2, result.VideoCount);
        Assert.Equal(1, result.ActressCount);

        Assert.Contains(reports, r => r.Stage == "Downloading r18.dev dump");
        Assert.Contains(reports, r => r.Stage == "Importing r18.dev dump");

        var importStages = reports.Where(r => r.Stage == "Importing r18.dev dump").ToList();
        Assert.Equal(3, importStages[^1].Current); // 2 videos + 1 actress row processed
        Assert.Null(importStages[^1].Total); // total row count isn't known up front for a streamed dump
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = respond(request);
            response.RequestMessage = request;
            return Task.FromResult(response);
        }
    }

    /// <summary>Delivers its bytes, then nothing until the read is cancelled.</summary>
    private sealed class StalledStream(byte[] head) : MemoryStream(head)
    {
        public bool IsDisposed { get; private set; }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Position < Length) return Read(buffer.Span);
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }

        protected override void Dispose(bool disposing)
        {
            IsDisposed = true;
            base.Dispose(disposing);
        }
    }
}
