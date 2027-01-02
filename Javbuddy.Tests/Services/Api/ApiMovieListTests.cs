using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Api;
using Javbuddy.Services.Mcp;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Tags;
using Javbuddy.Tests.TestSupport;
using NSubstitute;

namespace Javbuddy.Tests.Services.Api;

/// <summary>The movie list GET /movies and list_movies share: its release date, .nfo drift and studio filters, what each row
/// says, and how often it reads the database.</summary>
public sealed class ApiMovieListTests : IDisposable
{
    private readonly SelectCommandCounter selects = new();
    private readonly TestDbContextFactory factory;
    private readonly MovieGridQueryService grid;

    public ApiMovieListTests()
    {
        factory = new TestDbContextFactory(selects);
        grid = TestServices.MovieGridQueryService(factory);
    }

    public void Dispose() => factory.Dispose();

    private Task<ApiOutcome<Page<MovieSummary>>> TryListAsync(MovieListQuery query) =>
        ApiMovieOperations.ListAsync(query, grid, Substitute.For<IActorService>(), Substitute.For<ITagService>(), CancellationToken.None);

    private async Task<Page<MovieSummary>> ListAsync(MovieListQuery query)
    {
        var outcome = await TryListAsync(query);
        Assert.True(outcome.IsSuccess);
        return outcome.Value;
    }

    private async Task<Page<MovieSummary>> QueryAsync(MovieQueryFilter filter)
    {
        var outcome = await ApiMovieOperations.QueryAsync(
            new MovieQueryRequest(filter, Sort: "code"), grid, Substitute.For<IActorService>(), Substitute.For<ITagService>(), CancellationToken.None);
        Assert.True(outcome.IsSuccess);
        return outcome.Value;
    }

    private static string Codes(Page<MovieSummary> page) => string.Join(",", page.Items.Select(m => m.Code));

    /// <summary>Every page of two, each with the same total, which is the number of movies they hold together.</summary>
    private async Task<string> PagedAsync(MovieListQuery query)
    {
        var codes = new List<string>();
        int total;
        do
        {
            var page = await ListAsync(query with { Skip = codes.Count, Take = 2 });
            total = page.Total;
            codes.AddRange(page.Items.Select(m => m.Code));
            Assert.True(page.Items.Count == Math.Min(2, total - page.Skip), $"{page.Items.Count} of {total} from {page.Skip}");
        }
        while (codes.Count < total);
        return string.Join(",", codes);
    }

    private static Movie Released(string code, DateTime? date, MovieStatus status = MovieStatus.Missing, string? studio = null, NfoDriftKind drift = NfoDriftKind.None) => new()
    {
        Code = code,
        MetaReleaseDate = date is { } day ? DateTime.SpecifyKind(day, DateTimeKind.Utc) : null,
        Status = status,
        MetaStudio = studio,
        NfoDriftKind = drift,
    };

    private Task SeedDatesAsync() => factory.AddRangeAsync(
        Released("A-APR", new(2024, 4, 30, 23, 59, 59)),
        Released("B-MAY1", new(2024, 5, 1)),
        Released("C-MAY1", new(2024, 5, 1, 23, 59, 59)),
        Released("D-MAY2", new(2024, 5, 2), MovieStatus.Got),
        Released("E-MAY3", new(2024, 5, 3)),
        Released("F-NONE", null));

    [Theory]
    [InlineData("2024-05-01", "2024-05-02", "B-MAY1,C-MAY1,D-MAY2")]
    [InlineData("2024-05-01", "2024-05-01", "B-MAY1,C-MAY1")]
    [InlineData("2024-05-02", null, "D-MAY2,E-MAY3")]
    [InlineData(null, "2024-05-01", "A-APR,B-MAY1,C-MAY1")]
    [InlineData("2025-01-01", null, "")]
    // The ends of the calendar: every dated movie, and still no undated one.
    [InlineData("0001-01-01", null, "A-APR,B-MAY1,C-MAY1,D-MAY2,E-MAY3")]
    [InlineData(null, "9999-12-31", "A-APR,B-MAY1,C-MAY1,D-MAY2,E-MAY3")]
    public async Task Released_BothDaysAreIncluded_AndAnUndatedMovieNeverMatches(string? from, string? to, string expected)
    {
        await SeedDatesAsync();

        // Each sort picks its own query, and the default one keeps the date index out of it.
        foreach (var sort in new[] { "added", "release", "code" })
        {
            var codes = (await PagedAsync(new MovieListQuery(ReleasedFrom: from, ReleasedTo: to, Sort: sort))).Split(',').Order(StringComparer.Ordinal);
            Assert.Equal(expected, string.Join(",", codes));
        }
        Assert.Equal(expected, Codes(await QueryAsync(new MovieQueryFilter(ReleasedFrom: from, ReleasedTo: to))));
    }

    [Theory]
    [InlineData("", " ", "A-APR,B-MAY1,C-MAY1,D-MAY2,E-MAY3,F-NONE")]
    [InlineData(" 2024-05-02 ", "", "D-MAY2,E-MAY3")]
    public async Task Released_BlankOrPadded_CountsAsLeftOutOrTrimmed_InAnArgument(string from, string to, string expected)
    {
        await SeedDatesAsync();

        Assert.Equal(expected, await PagedAsync(new MovieListQuery(ReleasedFrom: from, ReleasedTo: to, Sort: "code")));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData(" 2024-05-02")]
    [InlineData("2024-05-02 ")]
    public async Task Released_BlankOrPadded_IsRefused_InABody(string date)
    {
        var outcome = await ApiMovieOperations.QueryAsync(
            new MovieQueryRequest(new MovieQueryFilter(ReleasedFrom: date, ReleasedTo: date)), grid, Substitute.For<IActorService>(), Substitute.For<ITagService>(), CancellationToken.None);

        Assert.Equal(ApiErrorKind.Invalid, outcome.Error!.Kind);
        Assert.Equal(["filter.releasedFrom", "filter.releasedTo"], outcome.Error.FieldErrors!.Keys.Order());
    }

    [Fact]
    public async Task WantedMoviesThatAreAlreadyOut_TakeOneCall()
    {
        await SeedDatesAsync();

        var query = new MovieListQuery(Status: "wanted", ReleasedTo: "2024-05-02", Sort: "release", Desc: false);

        Assert.Equal("A-APR,B-MAY1,C-MAY1", Codes(await ListAsync(query)));
        Assert.Equal("A-APR,B-MAY1,C-MAY1", await PagedAsync(query));
    }

    [Theory]
    [InlineData("05/01/2024", null, "releasedFrom")]
    [InlineData("2024-5-1", null, "releasedFrom")]
    [InlineData("2024-02-30", null, "releasedFrom")]
    [InlineData("2024-05-01T00:00:00Z", null, "releasedFrom")]
    [InlineData(null, "today", "releasedTo")]
    public async Task Released_NotAnIsoDate_IsRefused(string? from, string? to, string field)
    {
        var error = (await TryListAsync(new MovieListQuery(ReleasedFrom: from, ReleasedTo: to))).Error!;

        Assert.Equal(ApiErrorKind.Invalid, error.Kind);
        Assert.Equal([$"{field} must be a date in the form yyyy-mm-dd, such as 2024-05-01."], Assert.Single(error.FieldErrors!, e => e.Key == field).Value);
        Assert.Single(error.FieldErrors!);
    }

    [Fact]
    public async Task Released_BothBad_NamesBoth_AndFromAfterTo_IsRefused()
    {
        var both = (await TryListAsync(new MovieListQuery(ReleasedFrom: "soon", ReleasedTo: "later"))).Error!;
        var turned = (await TryListAsync(new MovieListQuery(ReleasedFrom: "2024-05-02", ReleasedTo: "2024-05-01"))).Error!;

        Assert.Equal(["releasedFrom", "releasedTo"], both.FieldErrors!.Keys.Order());
        Assert.Equal(["releasedTo must not be before releasedFrom."], Assert.Single(turned.FieldErrors!).Value);
    }

    [Theory]
    [InlineData(McpNfoDrift.Any, "B,C,D,E")]
    [InlineData(McpNfoDrift.None, "A,F")]
    [InlineData(McpNfoDrift.JavbuddyChanged, "B")]
    [InlineData(McpNfoDrift.ExternalEdit, "C")]
    [InlineData(McpNfoDrift.BothChanged, "D")]
    [InlineData(McpNfoDrift.Unreadable, "E")]
    [InlineData(null, "A,B,C,D,E,F")]
    public async Task NfoDrift_FindsTheDriftEachRowShows(McpNfoDrift? drift, string expected)
    {
        await factory.AddRangeAsync(
            Released("A", null), Released("B", null, drift: NfoDriftKind.JavbuddyChanged), Released("C", null, drift: NfoDriftKind.ExternalEdit),
            Released("D", null, drift: NfoDriftKind.BothChanged), Released("E", null, drift: NfoDriftKind.Unreadable), Released("F", null));

        var query = new MovieListQuery(NfoDrift: McpMappers.ToApiNfoDrifts(drift), Sort: "code");

        Assert.Equal(expected, await PagedAsync(query));
        if (drift is { } one and not McpNfoDrift.Any)
        {
            Assert.All((await ListAsync(query)).Items, m => Assert.Equal(ApiEnum.Name(one), ApiEnum.Name(m.NfoDrift)));
        }
    }

    [Fact]
    public async Task NewFilters_Combine_WithEachOtherAndTheStatus()
    {
        await factory.AddRangeAsync(
            Released("A", new(2024, 5, 1), MovieStatus.Got, "Velvet Orbit", NfoDriftKind.ExternalEdit),
            Released("B", new(2024, 5, 2), MovieStatus.Got, "velvet orbit", NfoDriftKind.BothChanged),
            Released("C", new(2024, 5, 3), MovieStatus.Got, "VELVET ORBIT", NfoDriftKind.Unreadable),
            Released("D", new(2024, 5, 2), MovieStatus.Got, "Velvet Orbit"),
            Released("E", new(2024, 5, 2), MovieStatus.Got, "Northlight", NfoDriftKind.ExternalEdit),
            Released("F", new(2024, 5, 2), MovieStatus.Missing, "Velvet Orbit", NfoDriftKind.ExternalEdit),
            Released("G", new(2024, 6, 1), MovieStatus.Got, "Velvet Orbit", NfoDriftKind.ExternalEdit),
            Released("H", null, MovieStatus.Got, "Velvet Orbit", NfoDriftKind.ExternalEdit));

        Assert.Equal("A,B,C", await PagedAsync(new MovieListQuery(
            Status: "got", Studio: "Velvet orbit", ReleasedFrom: "2024-05-01", ReleasedTo: "2024-05-31", NfoDrift: McpMappers.ToApiNfoDrifts(McpNfoDrift.Any), Sort: "code")));
    }

    [Fact]
    public async Task Studio_IgnoresCase_ButIsTheWholeName()
    {
        await factory.AddRangeAsync(
            Released("A", null, studio: "Velvet Orbit"), Released("B", null, studio: "VELVET ORBIT"), Released("C", null, studio: "Velvet Orbit Deluxe"),
            Released("D", null, studio: "Velvet"), Released("E", null));

        foreach (var spelling in new[] { "Velvet Orbit", "velvet orbit", " VELVET orbit " })
        {
            Assert.Equal("A,B", await PagedAsync(new MovieListQuery(Studio: spelling, Sort: "code")));
        }
        Assert.Equal("A,B,D", Codes(await QueryAsync(new MovieQueryFilter(Studios: ["velvet ORBIT", "velvet"]))));
        Assert.Equal("C,D,E", Codes(await QueryAsync(new MovieQueryFilter(ExcludedStudios: ["velvet ORBIT"]))));
        Assert.Equal(0, (await ListAsync(new MovieListQuery(Studio: "velvet%"))).Total);
    }

    [Fact]
    public async Task Rows_HaveTheSizeRuntimeDriftAndDownloadState()
    {
        var versions = new Movie { Code = "A", Status = MovieStatus.Got, LocalFileSizeBytes = 5_000_000_000, MetaRuntimeMinutes = 120, NfoDriftKind = NfoDriftKind.ExternalEdit };
        versions.MovieFiles.Add(new MovieFile { FileName = "a.mp4", FileSizeBytes = 3_000_000_000, IsPrimary = true });
        versions.MovieFiles.Add(new MovieFile { FileName = "b.mp4", FileSizeBytes = 2_000_000_000 });
        var (gotWithTorrent, downloading, failed) = (new Movie { Code = "B", Status = MovieStatus.Got }, new Movie { Code = "C" }, new Movie { Code = "D" });
        await factory.AddRangeAsync(
            versions, gotWithTorrent, downloading, failed, new Movie { Code = "E" },
            new TorrentDownload { Movie = gotWithTorrent, MovieCode = "B", Status = TorrentDownloadStatus.Seeding },
            new TorrentDownload { Movie = downloading, MovieCode = "C", Status = TorrentDownloadStatus.Downloading },
            new TorrentDownload { Movie = failed, MovieCode = "D", Status = TorrentDownloadStatus.Error });

        var rows = (await ListAsync(new MovieListQuery(Sort: "code"))).Items;

        Assert.Equal(
            [
                (5_000_000_000, 120, ApiNfoDrift.ExternalEdit, false),
                (null, null, ApiNfoDrift.None, false),
                (null, null, ApiNfoDrift.None, true),
                (null, null, ApiNfoDrift.None, false),
                (null, null, ApiNfoDrift.None, false),
            ],
            rows.Select(m => (m.SizeBytes, m.RuntimeMinutes, m.NfoDrift, m.IsDownloading)));
        // A downloading movie stays wanted.
        Assert.Equal([ApiMovieStatus.Got, ApiMovieStatus.Got, ApiMovieStatus.Wanted, ApiMovieStatus.Wanted, ApiMovieStatus.Wanted], rows.Select(m => m.Status));
    }

    [Fact]
    public async Task ReadsTheDatabaseAsOften_HoweverManyMoviesThereAre()
    {
        static Movie Wanted(int i) => new() { Code = $"Q-{i:D3}", MetaStudio = "Velvet Orbit", MetaReleaseDate = new DateTime(2024, 5, 1), NfoDriftKind = NfoDriftKind.ExternalEdit };
        static TorrentDownload Torrent(Movie movie) => new() { Movie = movie, MovieCode = movie.Code, Status = TorrentDownloadStatus.Downloading };
        var query = new MovieListQuery(Studio: "velvet orbit", ReleasedTo: "2024-05-01", NfoDrift: [ApiNfoDrift.ExternalEdit], Take: 100);
        await factory.AddAsync(Torrent(Wanted(0)));
        selects.Reset();
        Assert.True(Assert.Single((await ListAsync(query)).Items).IsDownloading);
        var forOne = selects.Count;
        await factory.AddRangeAsync(Enumerable.Range(1, 40).Select(i => Torrent(Wanted(i))));
        selects.Reset();

        var page = await ListAsync(query);

        Assert.Equal((41, 41), (page.Total, page.Items.Count(m => m.IsDownloading)));
        Assert.Equal(forOne, selects.Count);
    }
}
