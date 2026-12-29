using Javbuddy.Models;
using Javbuddy.Services.Javinizer;

namespace Javbuddy.Tests.Services.Javinizer;

public class MovieMetadataFetchDiffTests
{
    [Fact]
    public void Build_ComparesEachField_ChangedOnlyWhereTheScrapeHasADifferentValue()
    {
        var movie = new Movie
        {
            Code = "ABC-100",
            MetaTitle = "ABC-100 Same Title",
            MetaStudio = "Old Studio",
            MetaReleaseDate = new DateTime(2024, 6, 1, 15, 0, 0),
            MetaRuntimeMinutes = 120,
            MetaLabel = "Kept Label",
            MetaActresses = "Mikami Yua",
        };
        var scraped = new MovieViewDto
        {
            Title = " Same Title ",
            Maker = "New Studio",
            ReleaseDate = new DateTime(2024, 6, 1),
            Runtime = 130,
            Label = null,
            Genres = [new GenreViewDto { Name = "Drama" }],
        };

        var diff = MovieMetadataFetchDiff.Build(movie, scraped, "Mikami Yua").ToDictionary(d => d.Field);

        Assert.Equal(Enum.GetValues<MovieMetadataField>(), diff.Keys);
        Assert.False(diff[MovieMetadataField.Title].Changed);
        Assert.Equal(new MovieMetadataFieldDiff(MovieMetadataField.Studio, "Old Studio", "New Studio", true), diff[MovieMetadataField.Studio]);
        Assert.Equal(new MovieMetadataFieldDiff(MovieMetadataField.ReleaseDate, "2024-06-01", "2024-06-01", false), diff[MovieMetadataField.ReleaseDate]);
        Assert.Equal(new MovieMetadataFieldDiff(MovieMetadataField.Runtime, "120", "130", true), diff[MovieMetadataField.Runtime]);
        Assert.Equal(new MovieMetadataFieldDiff(MovieMetadataField.Label, "Kept Label", null, false), diff[MovieMetadataField.Label]);
        Assert.False(diff[MovieMetadataField.Cast].Changed);
        Assert.Equal(new MovieMetadataFieldDiff(MovieMetadataField.Genres, null, "Drama", true), diff[MovieMetadataField.Genres]);
        Assert.Equal(new MovieMetadataFieldDiff(MovieMetadataField.Cover, null, null, false), diff[MovieMetadataField.Cover]);
    }

    [Fact]
    public void Build_WithoutTheNormalizedCast_ComparesTheRawScrapedCast()
    {
        var movie = new Movie { Code = "ABC-100" };
        var scraped = new MovieViewDto { Actresses = [new ActressViewDto { FirstName = "Yua", LastName = "Mikami" }] };

        var cast = MovieMetadataFetchDiff.Build(movie, scraped, null).Single(d => d.Field == MovieMetadataField.Cast);

        Assert.True(cast.Changed);
        Assert.False(string.IsNullOrWhiteSpace(cast.Incoming));
    }

    [Theory]
    [InlineData(120, 0, false, null, false)] // javinizer-go doesn't know it
    [InlineData(null, 0, false, null, false)]
    [InlineData(120, -1, false, null, false)]
    [InlineData(95, 120, true, "120", false)] // the length before scenes were removed
    [InlineData(95, 120, false, "120", true)]
    [InlineData(0, 120, false, "120", true)]
    public void Build_Runtime_IsAChangeOnlyWhenItIsKnownAndThatOfTheMoviesVideo(int? stored, int scrapedRuntime, bool isShortened, string? incoming, bool changed)
    {
        var diff = MovieMetadataFetchDiff.Build(new Movie { Code = "ABC-100", MetaRuntimeMinutes = stored }, new MovieViewDto { Runtime = scrapedRuntime }, null, isShortened);

        var runtime = diff.Single(d => d.Field == MovieMetadataField.Runtime);
        Assert.Equal((incoming, changed), (runtime.Incoming, runtime.Changed));
    }

    [Fact]
    public void ToImportOptions_SelectsExactlyTheNamedFields()
    {
        var options = MovieMetadataFetchDiff.ToImportOptions([MovieMetadataField.Title, MovieMetadataField.Cast, MovieMetadataField.Cover]);

        Assert.True(options.ImportTitle);
        Assert.True(options.ImportActresses);
        Assert.True(options.ImportCover);
        Assert.False(options.ImportStudio);
        Assert.False(options.ImportGenres);
        Assert.False(options.ImportReleaseDate);

        var all = MovieMetadataFetchDiff.ToImportOptions(Enum.GetValues<MovieMetadataField>());
        Assert.True(all is { ImportTitle: true, ImportOriginalTitle: true, ImportReleaseDate: true, ImportStudio: true, ImportLabel: true, ImportSeries: true, ImportDirector: true, ImportRuntime: true, ImportDescription: true, ImportActresses: true, ImportGenres: true, ImportCover: true });
    }

    [Theory]
    [InlineData(null, "New", true)]
    [InlineData("Old", "New", true)]
    [InlineData("Same", " Same ", false)]
    [InlineData("Old", null, false)]
    [InlineData("Old", "  ", false)]
    public void Differs_NeedsAnIncomingValueThatIsNotTheCurrentOne(string? current, string? incoming, bool expected)
    {
        Assert.Equal(expected, MovieMetadataFetchDiff.Differs(current, incoming));
    }
}
