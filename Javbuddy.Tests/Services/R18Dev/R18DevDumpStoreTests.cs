using System.Diagnostics;
using Javbuddy.Services.Metrics;
using Javbuddy.Services.Movies;
using Javbuddy.Services.R18Dev;
using Javbuddy.Tests.TestSupport;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;

namespace Javbuddy.Tests.Services.R18Dev;

/// <summary>Exercises GetFilmographyForActorAsync against a real (temp-file) sidecar SQLite
/// database shaped like R18DevDumpImporter's schema — the actress-identity bootstrap logic runs
/// hand-written SQL directly against that file, so an in-memory EF context can't stand in for it.</summary>
[Collection(Javbuddy.Tests.TestSupport.SqlitePoolCollection.Name)]
[Trait(SerialTests.Trait, SerialTests.Value)]
public class R18DevDumpStoreTests : IDisposable
{
    private readonly string tempDir;
    private readonly IConfiguration configuration;

    public R18DevDumpStoreTests()
    {
        tempDir = Directory.CreateTempSubdirectory("r18devtest").FullName;
        var mainDbPath = Path.Combine(tempDir, "Test.db");
        var sidecarDbPath = Path.Combine(tempDir, "Test.r18dev.db");

        configuration = TestConfig.Of(("ConnectionStrings:Default", $"Data Source={mainDbPath}"));

        Assert.Equal(sidecarDbPath, R18DevDumpPaths.GetDbPath(configuration));
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(tempDir, recursive: true);
    }

    private string SidecarDbPath => R18DevDumpPaths.GetDbPath(configuration);

    private SqliteConnection OpenSidecarForSeeding()
    {
        var connection = new SqliteConnection($"Data Source={SidecarDbPath}");
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE videos (
                content_id TEXT PRIMARY KEY,
                dvd_id TEXT,
                dvd_id_norm TEXT,
                title_en TEXT,
                title_ja TEXT,
                comment_en TEXT,
                comment_ja TEXT,
                runtime_mins INTEGER,
                release_date TEXT,
                jacket_full_url TEXT,
                jacket_thumb_url TEXT,
                gallery_full_first TEXT,
                gallery_full_last TEXT,
                gallery_thumb_first TEXT,
                gallery_thumb_last TEXT,
                maker_id INTEGER,
                label_id INTEGER,
                series_id INTEGER
            );
            CREATE TABLE actresses (id INTEGER PRIMARY KEY, name_romaji TEXT, name_kanji TEXT, name_kana TEXT);
            CREATE TABLE video_actresses (content_id TEXT NOT NULL, actress_id INTEGER NOT NULL, ordinality INTEGER, PRIMARY KEY (content_id, actress_id));
            CREATE TABLE directors (id INTEGER PRIMARY KEY, name_romaji TEXT, name_kanji TEXT);
            CREATE TABLE video_directors (content_id TEXT NOT NULL, director_id INTEGER NOT NULL, PRIMARY KEY (content_id, director_id));
            CREATE TABLE makers (id INTEGER PRIMARY KEY, name_en TEXT, name_ja TEXT);
            CREATE TABLE labels (id INTEGER PRIMARY KEY, name_en TEXT, name_ja TEXT);
            CREATE TABLE series (id INTEGER PRIMARY KEY, name_en TEXT, name_ja TEXT);
            CREATE TABLE categories (id INTEGER PRIMARY KEY, name_en TEXT, name_ja TEXT);
            CREATE TABLE video_categories (content_id TEXT NOT NULL, category_id INTEGER NOT NULL, PRIMARY KEY (content_id, category_id));
            CREATE TABLE trailers (content_id TEXT PRIMARY KEY, url TEXT);
            """;
        cmd.ExecuteNonQuery();
        return connection;
    }

    private static void InsertActress(SqliteConnection connection, int id, string? nameRomaji, string? kanji = null, string? kana = null)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "INSERT INTO actresses (id, name_romaji, name_kanji, name_kana) VALUES ($id, $name, $kanji, $kana)";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$name", (object?)nameRomaji ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$kanji", (object?)kanji ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$kana", (object?)kana ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    private static void InsertVideo(SqliteConnection connection, string dvdId)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "INSERT INTO videos (content_id, dvd_id, dvd_id_norm) VALUES ($id, $dvdId, $norm)";
        cmd.Parameters.AddWithValue("$id", dvdId);
        cmd.Parameters.AddWithValue("$dvdId", dvdId);
        cmd.Parameters.AddWithValue("$norm", CodeNormalization.Normalize(dvdId));
        cmd.ExecuteNonQuery();
    }

    private static void LinkActress(SqliteConnection connection, string contentId, int actressId)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "INSERT INTO video_actresses (content_id, actress_id) VALUES ($contentId, $actressId)";
        cmd.Parameters.AddWithValue("$contentId", contentId);
        cmd.Parameters.AddWithValue("$actressId", actressId);
        cmd.ExecuteNonQuery();
    }

    [Fact]
    public async Task GetFilmographyForActorAsync_LinkedMovieIsACollab_DoesNotPullInCoStarsUnrelatedFilmography()
    {
        using (var seed = OpenSidecarForSeeding())
        {
            InsertActress(seed, 1, "Miyashita Lena");
            InsertActress(seed, 2, "Some Other");

            // The user's one locally-linked movie for "Miyashita Lena" happens to be a collab —
            // both actresses are credited on it in the dump.
            InsertVideo(seed, "COLLAB-001");
            LinkActress(seed, "COLLAB-001", 1);
            LinkActress(seed, "COLLAB-001", 2);

            // Miyashita Lena's own solo work — not locally owned, should still surface as "missing".
            InsertVideo(seed, "SOLO-001");
            LinkActress(seed, "SOLO-001", 1);

            // The co-star's own unrelated solo work — must NOT leak into Miyashita Lena's filmography.
            InsertVideo(seed, "OTHER-001");
            LinkActress(seed, "OTHER-001", 2);
        }

        var store = new R18DevDumpStore(configuration);
        var result = await store.GetFilmographyForActorAsync(
            linkedMovieCodes: ["COLLAB-001"],
            actorNames: Names("Miyashita Lena"),
            r18DevNameOverride: null);

        Assert.True(result.DumpAvailable);
        var codes = result.Movies.Select(m => m.DvdId).ToList();
        Assert.Contains("COLLAB-001", codes);
        Assert.Contains("SOLO-001", codes);
        Assert.DoesNotContain("OTHER-001", codes);
    }

    [Fact]
    public async Task GetFilmographyForActorAsync_SoloLinkedMovie_StillFindsFullFilmography()
    {
        using (var seed = OpenSidecarForSeeding())
        {
            InsertActress(seed, 1, "Miyashita Lena");

            InsertVideo(seed, "SOLO-001");
            LinkActress(seed, "SOLO-001", 1);

            InsertVideo(seed, "SOLO-002");
            LinkActress(seed, "SOLO-002", 1);
        }

        var store = new R18DevDumpStore(configuration);
        var result = await store.GetFilmographyForActorAsync(
            linkedMovieCodes: ["SOLO-001"],
            actorNames: Names("Miyashita Lena"),
            r18DevNameOverride: null);

        Assert.True(result.DumpAvailable);
        Assert.Equal(["SOLO-001", "SOLO-002"], result.Movies.Select(m => m.DvdId).OrderBy(c => c));
    }

    [Fact]
    public async Task GetFilmographyForActorAsync_AmbiguousCollabWithNoNameMatch_FallsBackToFullBootstrapSet()
    {
        using (var seed = OpenSidecarForSeeding())
        {
            // Neither actress's dump name textually matches actorName below (simulating a
            // romanization the name-order heuristic can't bridge) — with no way to disambiguate,
            // the bootstrap set should still be returned rather than coming back empty.
            InsertActress(seed, 1, "Completely Different Spelling");
            InsertActress(seed, 2, "Another Different Spelling");

            InsertVideo(seed, "COLLAB-001");
            LinkActress(seed, "COLLAB-001", 1);
            LinkActress(seed, "COLLAB-001", 2);
        }

        var store = new R18DevDumpStore(configuration);
        var result = await store.GetFilmographyForActorAsync(
            linkedMovieCodes: ["COLLAB-001"],
            actorNames: Names("Miyashita Lena"),
            r18DevNameOverride: null);

        Assert.True(result.DumpAvailable);
        Assert.Single(result.Movies);
        Assert.Equal("COLLAB-001", result.Movies[0].DvdId);
        Assert.Equal(["Another Different Spelling", "Completely Different Spelling"], result.GuessedFrom);
    }

    private static R18DevActorNames Names(string displayName, string? kanji = null, string? kana = null, params string[] aliases) =>
        new(displayName, kanji, kana, aliases);

    /// <summary>Two collabs of performers 1 and 2, the second also with 3, and one release of each alone.</summary>
    private void SeedCollabs(string? secondRomaji = "Bee Second", string? secondKanji = null, string? secondKana = null)
    {
        using var seed = OpenSidecarForSeeding();
        InsertActress(seed, 1, "Ay First");
        InsertActress(seed, 2, secondRomaji, secondKanji, secondKana);
        InsertActress(seed, 3, "Cee Third");
        foreach (var (code, cast) in new (string, int[])[]
                 {
                     ("COLLAB-001", [1, 2]), ("COLLAB-002", [2, 3]), ("ALONE-001", [1]), ("ALONE-002", [2]), ("ALONE-003", [3])
                 })
        {
            InsertVideo(seed, code);
            foreach (var id in cast) LinkActress(seed, code, id);
        }
    }

    [Theory]
    [InlineData("例 花", null, "例花", null)]
    [InlineData(null, "れいはな", null, "れい\u3000はな")]
    public async Task GetFilmographyForActorAsync_Collab_FindsTheActorByTheirJapaneseName(string? dumpKanji, string? dumpKana, string? kanji, string? kana)
    {
        SeedCollabs("Romanized Differently", dumpKanji, dumpKana);

        var result = await new R18DevDumpStore(configuration).GetFilmographyForActorAsync(["COLLAB-001"], Names("Example Hana", kanji, kana), null);

        Assert.Equal(["ALONE-002", "COLLAB-001", "COLLAB-002"], result.Movies.Select(m => m.DvdId).Order());
        Assert.Empty(result.GuessedFrom);
    }

    [Theory]
    [InlineData("Second Bee")]
    [InlineData("例花")]
    public async Task GetFilmographyForActorAsync_Collab_FindsTheActorByAnAlias(string alias)
    {
        SeedCollabs(secondKanji: "例花");

        var result = await new R18DevDumpStore(configuration).GetFilmographyForActorAsync(["COLLAB-001"], Names("Example Hana", aliases: alias), null);

        Assert.Equal(["ALONE-002", "COLLAB-001", "COLLAB-002"], result.Movies.Select(m => m.DvdId).Order());
        Assert.Empty(result.GuessedFrom);
    }

    [Fact]
    public async Task GetFilmographyForActorAsync_AnOwnNameCountsBeforeAnAlias()
    {
        SeedCollabs();

        var result = await new R18DevDumpStore(configuration).GetFilmographyForActorAsync(["COLLAB-001"], Names("First Ay", aliases: "Second Bee"), null);

        Assert.Equal(["ALONE-001", "COLLAB-001"], result.Movies.Select(m => m.DvdId).Order());
    }

    /// <summary>1 has the actor's romaji and kanji, 2 shares only the reading, 3 has another actor's kanji.</summary>
    [Theory]
    [InlineData("Hana Rei", "例花", "れいはな")]
    [InlineData("Romanized Otherwise", "例花", "れいはな")]
    [InlineData("Hana Rei", null, "れいはな")]
    public async Task GetFilmographyForActorAsync_ASharedReading_DoesNotMixInAnotherPerformer(string displayName, string? kanji, string kana)
    {
        SeedReadings();
        var store = new R18DevDumpStore(configuration);

        foreach (string[] linked in new string[][] { ["COLLAB-001"], [] })
        {
            var result = await store.GetFilmographyForActorAsync(linked, Names(displayName, kanji, kana), null);

            Assert.Equal(["ALONE-001", "COLLAB-001"], result.Movies.Select(m => m.DvdId).Order());
            Assert.Empty(result.GuessedFrom);
        }
    }

    [Fact]
    public async Task GetFilmographyForActorAsync_OnlyTheReadingFits_TwoPerformers_PrefersTheOneOnMostLinkedMovies_AsAGuess()
    {
        SeedReadings();

        var result = await new R18DevDumpStore(configuration)
            .GetFilmographyForActorAsync(["COLLAB-001", "ALONE-002"], Names("Unknown Name", kana: "れいはな"), null);

        Assert.Equal(["ALONE-002", "COLLAB-001"], result.Movies.Select(m => m.DvdId).Order());
        Assert.Equal(["Ayaka Rei"], result.GuessedFrom);
    }

    [Fact]
    public async Task GetFilmographyForActorAsync_RomajiNamesakes_TheKanjiDecides()
    {
        using (var seed = OpenSidecarForSeeding())
        {
            InsertActress(seed, 1, "Rei Hana", "例花");
            InsertActress(seed, 2, "Rei Hana", "礼華");
            foreach (var id in new[] { 1, 2 })
            {
                InsertVideo(seed, $"ALONE-00{id}");
                LinkActress(seed, $"ALONE-00{id}", id);
            }
        }

        var result = await new R18DevDumpStore(configuration).GetFilmographyForActorAsync([], Names("Hana Rei", "例花"), null);

        Assert.Equal(["ALONE-001"], result.Movies.Select(m => m.DvdId));
        Assert.Empty(result.GuessedFrom);
    }

    [Theory]
    [InlineData("れいせい", null)]
    [InlineData(null, "Third Cee")]
    public async Task GetFilmographyForActorAsync_NoLinkedMovies_AMatchByReadingOrAliasAlone_IsAGuess(string? kana, string? alias)
    {
        SeedReadings();

        var result = await new R18DevDumpStore(configuration)
            .GetFilmographyForActorAsync([], Names("Unknown Name", kana: kana, aliases: alias is null ? [] : [alias]), null);

        Assert.Equal(["ALONE-003"], result.Movies.Select(m => m.DvdId));
        Assert.Equal(["Cee Third"], result.GuessedFrom);
    }

    private void SeedReadings()
    {
        using var seed = OpenSidecarForSeeding();
        InsertActress(seed, 1, "Rei Hana", "例花", "れいはな");
        InsertActress(seed, 2, "Ayaka Rei", "礼華", "れいはな");
        InsertActress(seed, 3, "Cee Third", "例星", "れいせい");
        foreach (var (code, cast) in new (string, int[])[] { ("COLLAB-001", [1, 2]), ("ALONE-001", [1]), ("ALONE-002", [2]), ("ALONE-003", [3]) })
        {
            InsertVideo(seed, code);
            foreach (var id in cast) LinkActress(seed, code, id);
        }
    }

    [Fact]
    public async Task GetFilmographyForActorAsync_NoNameFits_TakesTheOneOnMostLinkedMovies_AndSaysItIsAGuess()
    {
        SeedCollabs();

        var result = await new R18DevDumpStore(configuration).GetFilmographyForActorAsync(["COLLAB-001", "COLLAB-002"], Names("Example Hana"), null);

        Assert.Equal(["ALONE-002", "COLLAB-001", "COLLAB-002"], result.Movies.Select(m => m.DvdId).Order());
        Assert.Equal(["Bee Second"], result.GuessedFrom);
    }

    [Fact]
    public async Task GetFilmographyForActorAsync_NoLinkedMovies_NamesakesAreAGuess_ButOneMatchIsNot()
    {
        SeedCollabs(secondRomaji: "Ay First");
        var store = new R18DevDumpStore(configuration);

        Assert.Equal(["Ay First"], (await store.GetFilmographyForActorAsync([], Names("First Ay"), null)).GuessedFrom);
        var single = await store.GetFilmographyForActorAsync([], Names("Third Cee"), null);
        Assert.Empty(single.GuessedFrom);
        Assert.Equal(["ALONE-003", "COLLAB-002"], single.Movies.Select(m => m.DvdId).Order());
    }

    [Fact]
    public void DeleteDump_DumpAndJournalExist_DeletesBoth()
    {
        using (OpenSidecarForSeeding()) { }
        File.WriteAllText(SidecarDbPath + "-journal", string.Empty);

        var store = new R18DevDumpStore(configuration);
        Assert.True(store.IsAvailable());

        store.DeleteDump();

        Assert.False(store.IsAvailable());
        Assert.False(File.Exists(SidecarDbPath + "-journal"));
    }

    [Fact]
    public async Task DeleteDump_AfterARead_LeavesNoOpenConnectionToTheDeletedDump()
    {
        void Seed(string dvdId)
        {
            using var connection = OpenSidecarForSeeding();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "INSERT INTO videos (content_id, dvd_id, dvd_id_norm) VALUES ('id1', $code, $norm)";
            cmd.Parameters.AddWithValue("$code", dvdId);
            cmd.Parameters.AddWithValue("$norm", dvdId.Replace("-", ""));
            cmd.ExecuteNonQuery();
            // Only this test's own seeding connection, so the store's pool is left as DeleteDump leaves it.
            SqliteConnection.ClearPool(connection);
        }
        var store = new R18DevDumpStore(configuration);
        Seed("OLD-001");
        Assert.NotNull(await store.GetMovieByCodeAsync("OLD-001"));

        store.DeleteDump();
        Seed("NEW-001");

        Assert.NotNull(await store.GetMovieByCodeAsync("NEW-001"));
        Assert.Null(await store.GetMovieByCodeAsync("OLD-001"));
    }

    [Fact]
    public void DeleteDump_NoDumpPresent_DoesNotThrow()
    {
        var store = new R18DevDumpStore(configuration);
        Assert.False(store.IsAvailable());

        var exception = Record.Exception(() => store.DeleteDump());

        Assert.Null(exception);
    }

    [Theory]
    [InlineData("digital/video/mgmj00077/mgmj00077-1", "digital/video/mgmj00077/mgmj00077jp-1")]
    [InlineData("digital/video/mgmj00077/mgmj00077-20", "digital/video/mgmj00077/mgmj00077jp-20")]
    [InlineData("digital/video/mgmj00012/mgmj00012jp-1", "digital/video/mgmj00012/mgmj00012jp-1")]
    [InlineData("https://pics.dmm.co.jp/digital/video/mgmj00077/mgmj00077-1.jpg", "https://pics.dmm.co.jp/digital/video/mgmj00077/mgmj00077jp-1.jpg")]
    [InlineData("https://pics.dmm.co.jp/digital/video/mgmj00077/mgmj00077jp-1.jpg", "https://pics.dmm.co.jp/digital/video/mgmj00077/mgmj00077jp-1.jpg")]
    [InlineData("digital/video/433mbd00160-1/433mbd00160-1-1", "digital/video/433mbd00160-1/433mbd00160-1jp-1")]
    [InlineData("digital/amateur/bzdc020/bzdc020js-001", "digital/amateur/bzdc020/bzdc020jp-001")]
    [InlineData("digital/amateur/bzdc020/bzdc020jp-001", "digital/amateur/bzdc020/bzdc020jp-001")]
    [InlineData("other/sample-1", "other/sample-1")]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("   ", null)]
    public void NormalizeFullGalleryPath_NormalizesDmmGalleryThumbPathsToFullPreviewVariant(string? input, string? expected)
    {
        var result = R18DevDumpStore.NormalizeFullGalleryPath(input);
        Assert.Equal(expected, result);
    }

    [Fact]
    public async Task GetMovieByCodeAsync_DmmDigitalVideoWithThumbPathInFullRange_NormalizesGalleryUrlsAndPopulatesThumbs()
    {
        using (var seed = OpenSidecarForSeeding())
        {
            using var cmd = seed.CreateCommand();
            cmd.CommandText = """
                INSERT INTO videos (content_id, dvd_id, dvd_id_norm, gallery_full_first, gallery_full_last, gallery_thumb_first, gallery_thumb_last)
                VALUES ($cid, $dvd, $norm, $gff, $gfl, $gtf, $gtl);
                """;
            cmd.Parameters.AddWithValue("$cid", "mgmj077");
            cmd.Parameters.AddWithValue("$dvd", "MGMJ-077");
            cmd.Parameters.AddWithValue("$norm", CodeNormalization.Normalize("MGMJ-077"));
            cmd.Parameters.AddWithValue("$gff", "digital/video/mgmj00077/mgmj00077-1");
            cmd.Parameters.AddWithValue("$gfl", "digital/video/mgmj00077/mgmj00077-3");
            cmd.Parameters.AddWithValue("$gtf", "digital/video/mgmj00077/mgmj00077-1");
            cmd.Parameters.AddWithValue("$gtl", "digital/video/mgmj00077/mgmj00077-3");
            cmd.ExecuteNonQuery();
        }

        var store = new R18DevDumpStore(configuration);
        var movie = await store.GetMovieByCodeAsync("MGMJ-077");

        Assert.NotNull(movie);
        Assert.Equal(3, movie.GalleryUrls.Count);
        Assert.Equal("https://pics.dmm.co.jp/digital/video/mgmj00077/mgmj00077jp-1.jpg", movie.GalleryUrls[0]);
        Assert.Equal("https://pics.dmm.co.jp/digital/video/mgmj00077/mgmj00077jp-2.jpg", movie.GalleryUrls[1]);
        Assert.Equal("https://pics.dmm.co.jp/digital/video/mgmj00077/mgmj00077jp-3.jpg", movie.GalleryUrls[2]);

        Assert.NotNull(movie.GalleryThumbUrls);
        Assert.Equal(3, movie.GalleryThumbUrls.Count);
        Assert.Equal("https://pics.dmm.co.jp/digital/video/mgmj00077/mgmj00077-1.jpg", movie.GalleryThumbUrls[0]);
        Assert.Equal("https://pics.dmm.co.jp/digital/video/mgmj00077/mgmj00077-2.jpg", movie.GalleryThumbUrls[1]);
        Assert.Equal("https://pics.dmm.co.jp/digital/video/mgmj00077/mgmj00077-3.jpg", movie.GalleryThumbUrls[2]);
    }

    [Fact]
    public async Task GetMovieByCodeAsync_MissingFullRange_FallsBackToNormalizedThumbRange()
    {
        using (var seed = OpenSidecarForSeeding())
        {
            using var cmd = seed.CreateCommand();
            cmd.CommandText = """
                INSERT INTO videos (content_id, dvd_id, dvd_id_norm, gallery_full_first, gallery_full_last, gallery_thumb_first, gallery_thumb_last)
                VALUES ($cid, $dvd, $norm, NULL, NULL, $gtf, $gtl);
                """;
            cmd.Parameters.AddWithValue("$cid", "mgmj077");
            cmd.Parameters.AddWithValue("$dvd", "MGMJ-077");
            cmd.Parameters.AddWithValue("$norm", CodeNormalization.Normalize("MGMJ-077"));
            cmd.Parameters.AddWithValue("$gtf", "digital/video/mgmj00077/mgmj00077-1");
            cmd.Parameters.AddWithValue("$gtl", "digital/video/mgmj00077/mgmj00077-2");
            cmd.ExecuteNonQuery();
        }

        var store = new R18DevDumpStore(configuration);
        var movie = await store.GetMovieByCodeAsync("MGMJ-077");

        Assert.NotNull(movie);
        Assert.Equal(2, movie.GalleryUrls.Count);
        Assert.Equal("https://pics.dmm.co.jp/digital/video/mgmj00077/mgmj00077jp-1.jpg", movie.GalleryUrls[0]);
        Assert.Equal("https://pics.dmm.co.jp/digital/video/mgmj00077/mgmj00077jp-2.jpg", movie.GalleryUrls[1]);

        Assert.NotNull(movie.GalleryThumbUrls);
        Assert.Equal(2, movie.GalleryThumbUrls.Count);
        Assert.Equal("https://pics.dmm.co.jp/digital/video/mgmj00077/mgmj00077-1.jpg", movie.GalleryThumbUrls[0]);
        Assert.Equal("https://pics.dmm.co.jp/digital/video/mgmj00077/mgmj00077-2.jpg", movie.GalleryThumbUrls[1]);
    }

    [Fact]
    public async Task GetMovieByCodeAsync_RecordsOneR18DevSpanNamedForTheOperationNotTheCode()
    {
        using (var seed = OpenSidecarForSeeding())
        {
            InsertVideo(seed, "SPAN-001");
        }
        var store = new R18DevDumpStore(configuration);

        using var capture = new TraceCapture(JavbuddyTracing.SourceName);
        var movie = await store.GetMovieByCodeAsync("SPAN-001");

        Assert.NotNull(movie);
        var span = Assert.Single(capture.Spans);
        Assert.Equal("r18dev movie_by_code", span.DisplayName);
        Assert.Equal(ActivityKind.Internal, span.Kind);
        Assert.Equal("movie_by_code", span.GetTagItem("javbuddy.r18dev.operation"));
    }

    private static void InsertRelease(SqliteConnection connection, string contentId, string dvdId)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "INSERT INTO videos (content_id, dvd_id, dvd_id_norm) VALUES ($id, $dvdId, $norm)";
        cmd.Parameters.AddWithValue("$id", contentId);
        cmd.Parameters.AddWithValue("$dvdId", dvdId);
        cmd.Parameters.AddWithValue("$norm", CodeNormalization.Normalize(dvdId));
        cmd.ExecuteNonQuery();
    }

    [Theory]
    // Whatever the hyphen and the zero-padding.
    [InlineData("hrbp511", "HRBP-511")]
    [InlineData("hrbp00511", "HRBP-511")]
    [InlineData("HRBP 511", "HRBP-511")]
    [InlineData("savr-1195", "SAVR-01195")]
    [InlineData("t28585", "T28-585")]
    // Its own entry comes before the better looking one.
    [InlineData("ARMD-000710", "ARMD-000710")]
    [InlineData("armd710", "ARMD-710")]
    [InlineData("4ofje-600", "4OFJE600")]
    [InlineData("ofje600", "OFJE-600")]
    // A content id confirms the prefix.
    [InlineData("118ABW-001", "ABW-001")]
    [InlineData("118abw00001", "ABW-001")]
    [InlineData("h_068abcd-041", "ABCD-041")]
    // The same series without the prefix confirms nothing: 390JAC is another studio's.
    [InlineData("390JAC-012", null)]
    [InlineData("TKMIH-007", null)]
    [InlineData("S2MBD-012", null)]
    // Nor does the dump add a prefix or a suffix.
    [InlineData("WANZ-984", null)]
    [InlineData("IESP-049", null)]
    // Normalized alike, but another code.
    [InlineData("A1-234", null)]
    [InlineData("XYZ-999", null)]
    [InlineData("---", null)]
    public async Task FindCodeAsync_FindsTheSameReleaseOnly(string code, string? expected)
    {
        using (var seed = OpenSidecarForSeeding())
        {
            InsertRelease(seed, "h_001hrbp00511", "HRBP-511");
            InsertRelease(seed, "h_001savr01195", "SAVR-01195");
            InsertRelease(seed, "55t28585", "T28-585");
            InsertRelease(seed, "armd00710", "ARMD-710");
            InsertRelease(seed, "armd000710", "ARMD-000710");
            InsertRelease(seed, "4ofje00600", "4OFJE600");
            InsertRelease(seed, "ofje00600", "OFJE-600");
            InsertRelease(seed, "ofje600", "OFJE600");
            InsertRelease(seed, "118abw00001", "ABW-001");
            InsertRelease(seed, "h_068abcd00041", "ABCD-041");
            InsertRelease(seed, "jac00012", "JAC-012");
            InsertRelease(seed, "mih00007", "MIH-007");
            InsertRelease(seed, "mbd00012", "MBD-012");
            InsertRelease(seed, "tkwanz984", "TKWANZ-984");
            InsertRelease(seed, "iesp00049f", "IESP-049-F");
            InsertRelease(seed, "a01234", "A-1234");
        }

        Assert.Equal(expected, await new R18DevDumpStore(configuration).FindCodeAsync(code));
    }

    [Fact]
    public async Task FindCodeAsync_NoDump_IsNull() => Assert.Null(await new R18DevDumpStore(configuration).FindCodeAsync("HRBP-511"));
}
