using Javbuddy.Models;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Movies;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Tests.Services.Movies;

/// <summary>The limits on what a person or an assistant saves as a movie's texts. What metadata brought in is held to none
/// of them, and stays as it is when another field is edited.</summary>
public sealed class MovieTextsTests : IDisposable
{
    private static readonly MovieMetadataUpdate Empty = new(null, null, null, null, null, null, null, null, null);

    private readonly TestDbContextFactory factory = new();

    public void Dispose() => factory.Dispose();

    private async Task<Movie> ReadAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        return await db.Movies.AsNoTracking().SingleAsync();
    }

    private static MovieMetadataUpdate With(MovieMetadataUpdate form, string field, string? text) => field switch
    {
        "title override" => form with { Title = text },
        "title" => form with { MetaTitle = text },
        "original title" => form with { MetaOriginalTitle = text },
        "studio" => form with { MetaStudio = text },
        "label" => form with { MetaLabel = text },
        "series" => form with { MetaSeries = text },
        "director" => form with { MetaDirector = text },
        "description" => form with { MetaDescription = text },
        _ => throw new ArgumentOutOfRangeException(nameof(field), field, null),
    };

    private static string? Of(Movie movie, string field) => field switch
    {
        "title override" => movie.Title,
        "title" => movie.MetaTitle,
        "original title" => movie.MetaOriginalTitle,
        "studio" => movie.MetaStudio,
        "label" => movie.MetaLabel,
        "series" => movie.MetaSeries,
        "director" => movie.MetaDirector,
        "description" => movie.MetaDescription,
        _ => throw new ArgumentOutOfRangeException(nameof(field), field, null),
    };

    [Theory]
    [InlineData("title override", 300, "300")]
    [InlineData("title", 1_000, "1,000")]
    [InlineData("original title", 1_000, "1,000")]
    [InlineData("studio", 200, "200")]
    [InlineData("label", 200, "200")]
    [InlineData("series", 200, "200")]
    [InlineData("director", 200, "200")]
    [InlineData("description", 20_000, "20,000")]
    public async Task ATextAtItsLimitIsSaved_AndOneCharacterMoreIsRefused(string field, int max, string shown)
    {
        var movie = await factory.AddAsync(new Movie { Code = "ABC-123" });
        var service = TestServices.MovieService(factory);
        var longest = new string('x', max);

        // The spaces around it are taken off first.
        var atLimit = await service.UpdateMetadataAsync(movie.Id, With(Empty, field, $"  {longest} "), loaded: Empty);
        var over = await service.UpdateMetadataAsync(movie.Id, With(Empty, field, new string('y', max + 1)), loaded: Empty);

        Assert.True(atLimit.Success, atLimit.ErrorMessage);
        Assert.False(over.Success);
        Assert.Equal($"The {field} can be at most {shown} characters.", over.ErrorMessage);
        Assert.Equal(new RefusedMovieText(field, $"can be at most {shown} characters."), Assert.Single(Assert.IsType<MovieTextsRefused>(over).Texts));
        Assert.Equal(longest, Of(await ReadAsync(), field));
    }

    // In one test, so that no control character ends up in a test's name.
    [Fact]
    public async Task EveryTextButTheDescription_HasToBeOnOneLine_WithoutControlCharacters()
    {
        var movie = await factory.AddAsync(new Movie { Code = "ABC-123", MetaTitle = "Before" });
        var service = TestServices.MovieService(factory);

        foreach (var field in new[] { "title override", "title", "original title", "studio", "label", "series", "director" })
        {
            foreach (var (text, character) in new[] { ("One\nTwo", "a line break"), ("One\u2028Two", "a line break"), ("One\u0007Two", "a control character (U+0007)"), ("One\tTwo", "a control character (U+0009)") })
            {
                var result = await service.UpdateMetadataAsync(movie.Id, With(Empty, field, text));

                Assert.False(result.Success);
                Assert.Equal($"The {field} can't contain {character}.", result.ErrorMessage);
            }
        }
        Assert.Equal("Before", (await ReadAsync()).MetaTitle);
    }

    [Fact]
    public async Task ADescriptionKeepsItsLineBreaksAndTabs()
    {
        var movie = await factory.AddAsync(new Movie { Code = "ABC-123" });

        var result = await TestServices.MovieService(factory).UpdateMetadataAsync(movie.Id, Empty with { MetaDescription = "One\r\nTwo\n\n\tThree\u2028Four" });

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal("One\r\nTwo\n\n\tThree\u2028Four", (await ReadAsync()).MetaDescription);
    }

    // In one test, so that no control character ends up in a test's name.
    [Fact]
    public async Task ADescriptionRefusesOtherControlCharacters()
    {
        var movie = await factory.AddAsync(new Movie { Code = "ABC-123", MetaDescription = "Before" });
        var service = TestServices.MovieService(factory);

        foreach (var c in "\0\u0007\v\f\u001b\u0085")
        {
            var result = await service.UpdateMetadataAsync(movie.Id, Empty with { MetaDescription = $"One\n{c}Two" });

            Assert.Equal((false, $"The description can't contain a control character (U+{(int)c:X4})."), (result.Success, result.ErrorMessage));
        }
        Assert.Equal("Before", (await ReadAsync()).MetaDescription);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ImportedControlCharacters_DontKeepAnotherFieldFromBeingEdited(bool withLoaded)
    {
        var movie = await factory.AddAsync(new Movie { Code = "ABC-123", MetaStudio = "One\u0007Two", MetaDescription = "Three\vFour" });
        var form = Empty with { MetaStudio = movie.MetaStudio, MetaDescription = movie.MetaDescription };

        var result = await TestServices.MovieService(factory).UpdateMetadataAsync(
            movie.Id, form with { MetaSeries = "A series" }, loaded: withLoaded ? form : null);

        Assert.True(result.Success, result.ErrorMessage);
        var stored = await ReadAsync();
        Assert.Equal(("One\u0007Two", "Three\vFour", "A series"), (stored.MetaStudio, stored.MetaDescription, stored.MetaSeries));
    }

    /// <summary>The API and the pages show the manual title while the movie has no other.</summary>
    [Fact]
    public async Task TheManualTitleShownAsTheTitle_CanBeSavedAsTheTitle_ButOnlyWhileItIsShown()
    {
        var old = "One\nTwo";
        var shown = await factory.AddAsync(new Movie { Code = "ABC-123", Title = old });
        var service = TestServices.MovieService(factory);

        var same = await service.UpdateMetadataAsync(shown.Id, Empty with { Title = old, MetaTitle = old });
        Assert.True(same.Success, same.ErrorMessage);
        Assert.Equal(old, (await ReadAsync()).MetaTitle);

        Assert.True((await service.UpdateMetadataAsync(shown.Id, Empty with { Title = old, MetaTitle = "Three" })).Success);
        Assert.Equal("The title can't contain a line break.", (await service.UpdateMetadataAsync(shown.Id, Empty with { Title = old, MetaTitle = old })).ErrorMessage);
    }

    [Fact]
    public async Task EveryRefusedFieldIsNamed_AndNoneOfTheOthersIsSaved()
    {
        var movie = await factory.AddAsync(new Movie { Code = "ABC-123", MetaLabel = "Before" });

        var result = await TestServices.MovieService(factory).UpdateMetadataAsync(
            movie.Id, Empty with { MetaTitle = "One\nTwo", MetaStudio = new string('x', 201), MetaLabel = "After" });

        Assert.Equal(["title", "studio"], Assert.IsType<MovieTextsRefused>(result).Texts.Select(t => t.Name));
        Assert.Equal("Before", (await ReadAsync()).MetaLabel);
    }

    /// <summary>The dialog sends every field (<paramref name="withLoaded"/>: with what it opened with).</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ImportedTexts_StayAsTheyAre_WhenAnotherFieldIsEdited(bool withLoaded)
    {
        var (title, studio, description) = ($"One\n{new string('x', 1_500)}", new string('s', 300), new string('d', 30_000));
        var movie = await factory.AddAsync(new Movie { Code = "ABC-123", MetaTitle = title, MetaStudio = studio, MetaDescription = description });
        var form = Empty with { MetaTitle = title, MetaStudio = studio, MetaDescription = description };
        var service = TestServices.MovieService(factory);

        var other = await service.UpdateMetadataAsync(movie.Id, form with { MetaSeries = "A series" }, loaded: withLoaded ? form : null);
        var edited = await service.UpdateMetadataAsync(movie.Id, form with { MetaSeries = "A series", MetaStudio = $"{studio}!" }, loaded: withLoaded ? form with { MetaSeries = "A series" } : null);
        var cleared = await service.UpdateMetadataAsync(movie.Id, form with { MetaSeries = "A series", MetaStudio = "" }, loaded: withLoaded ? form with { MetaSeries = "A series" } : null);

        Assert.True(other.Success, other.ErrorMessage);
        Assert.Equal("The studio can be at most 200 characters.", edited.ErrorMessage);
        Assert.True(cleared.Success, cleared.ErrorMessage);
        var stored = await ReadAsync();
        Assert.Equal((title, null, description, "A series"), (stored.MetaTitle, stored.MetaStudio, stored.MetaDescription, stored.MetaSeries));
    }

    /// <summary>Nobody types these: a person or an assistant picks which of the fetched fields to take.</summary>
    [Fact]
    public async Task FetchedMetadata_IsAppliedWhole()
    {
        var movie = await factory.AddAsync(new Movie { Code = "ABC-123" });
        var scraped = new MovieViewDto { OriginalTitle = $"One\n{new string('x', 1_500)}", Maker = new string('s', 300), Description = new string('d', 30_000) };

        var result = await TestServices.MovieService(factory).ApplyJavinizerMetadataAsync(
            movie.Id, scraped, new MovieMetadataImportOptions { ImportOriginalTitle = true, ImportStudio = true, ImportDescription = true });

        Assert.True(result.Success, result.ErrorMessage);
        var stored = await ReadAsync();
        Assert.Equal((scraped.OriginalTitle, scraped.Maker, scraped.Description), (stored.MetaOriginalTitle, stored.MetaStudio, stored.MetaDescription));
    }
}
