using Bunit;
using Javbuddy.Components.Pages;
using Javbuddy.Services.Movies;
using Javbuddy.Services.R18Dev;
using Javbuddy.Tests.TestSupport;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Javbuddy.Tests.Components.Pages;

/// <summary>Add New's r18.dev catalog suggestions under the code box.</summary>
public class MovieAddTests : BunitContext
{
    private readonly IR18DevReleaseBrowseService catalog = Substitute.For<IR18DevReleaseBrowseService>();

    private readonly IMovieAddService addService = Substitute.For<IMovieAddService>();

    public MovieAddTests()
    {
        Services.AddSingleton(addService);
        Services.AddSingleton(catalog);
        catalog.SuggestAsync(default!, default, default).ReturnsForAnyArgs(Array.Empty<R18DevReleaseRow>());
    }

    private static R18DevReleaseRow Row(string code, string statusClass = "missing") =>
        new(new R18DevFilmographyEntry(code, "Title " + code, null, new DateOnly(2024, 2, 3), null),
            statusClass, statusClass == "missing" ? "2024-02-03" : "Got", $"/movies/{code}", code);

    [Fact]
    public void TypingACode_ListsCatalogMatches_AndPickingOneFillsTheBox()
    {
        catalog.SuggestAsync("ssis-00", Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(new[] { Row("SSIS-001"), Row("SSIS-002", "got") });
        var cut = Render<MovieAdd>();

        cut.Find("input.form-control").Input("ssis-00");

        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("button.add-suggestion").Count));
        Assert.Contains("2024-02-03", cut.FindAll("button.add-suggestion")[0].TextContent);
        Assert.Contains("In library (Got)", cut.FindAll("button.add-suggestion")[1].TextContent);

        cut.FindAll("button.add-suggestion")[0].Click();

        // Wait for the pick's render rather than asserting at once: on a busy CI runner it has landed
        // after Click() returned (the box still empty), which made this test flaky.
        cut.WaitForAssertion(() =>
        {
            Assert.Equal("SSIS-001", cut.Find("input.form-control").GetAttribute("value"));
            Assert.Empty(cut.FindAll("button.add-suggestion"));
        });
    }

    [Fact]
    public void ClearingTheBox_HidesTheSuggestions()
    {
        catalog.SuggestAsync("ssis", Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(new[] { Row("SSIS-001") });
        var cut = Render<MovieAdd>();
        cut.Find("input.form-control").Input("ssis");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("button.add-suggestion")));

        cut.Find("input.form-control").Input("");

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("button.add-suggestion")));
    }

    [Fact]
    public void Adding_ShowsSearchingStatusUntilLookupFinishes()
    {
        var gate = new TaskCompletionSource<MovieAddOutcome>();
        addService.AddIfNotTrackedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(gate.Task);
        var cut = Render<MovieAdd>();
        Assert.DoesNotContain("Searching for metadata", cut.Markup);

        cut.Find("input.form-control").Change("IPX-535");
        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Contains("Searching for metadata", cut.Markup));
    }

    [Fact]
    public void Adding_WhenTheServiceThrows_ShowsTheErrorAndLetsTheUserRetry()
    {
        addService.AddIfNotTrackedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<MovieAddOutcome>(new InvalidOperationException("database is locked")));
        var cut = Render<MovieAdd>();

        cut.Find("input.form-control").Change("IPX-535");
        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Contains("Could not add the movie: database is locked", cut.Markup));
        Assert.DoesNotContain("Searching for metadata", cut.Markup);
    }

    [Fact]
    public void AddingAMovieWhoseNfoCantBeRead_SaysSo()
    {
        addService.AddIfNotTrackedAsync("ABC-123", Arg.Any<CancellationToken>())
            .Returns(new MovieAddOutcome(new MovieAddResult(new Javbuddy.Models.Movie { Code = "ABC-123" }, false, "it isn't valid XML", NfoUnreadable: true), null));
        var cut = Render<MovieAdd>();
        cut.Find("input.form-control").Change("ABC-123");

        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Contains("the .nfo in its folder couldn't be read (it isn't valid XML)", cut.Find(".alert").TextContent));
    }

    [Fact]
    public async Task AddingAMovieThatIsStillLookedUp_SaysSo()
    {
        addService.AddIfNotTrackedAsync("SIVR-505", Arg.Any<CancellationToken>())
            .Returns(new MovieAddOutcome(null, new Javbuddy.Models.Movie { Id = 7, Code = "SIVR-505" }) { Warning = MovieAddService.StillLookedUp });
        var cut = Render<MovieAdd>();
        cut.Find("input.form-control").Change("SIVR-505");

        await cut.Find("form").SubmitAsync();

        Assert.Contains(MovieAddService.StillLookedUp, cut.Find(".already-in-library").TextContent);
    }

    [Theory]
    [InlineData(Javbuddy.Models.MovieStatus.Got, "Got")]
    [InlineData(Javbuddy.Models.MovieStatus.Missing, "Wanted")]
    public async Task AddingAMovieTheLibraryHas_LinksToIt_AndStays(Javbuddy.Models.MovieStatus status, string label)
    {
        addService.AddIfNotTrackedAsync("SIVR0505", Arg.Any<CancellationToken>())
            .Returns(new MovieAddOutcome(null, new Javbuddy.Models.Movie { Id = 7, Code = "SIVR-505", Status = status }));
        var cut = Render<MovieAdd>();
        var address = Services.GetRequiredService<NavigationManager>().Uri;
        cut.Find("input.form-control").Change("SIVR0505");

        await cut.Find("form").SubmitAsync();

        Assert.Equal($"Already in your library as SIVR-505 ({label}).", cut.Find(".already-in-library").TextContent.Trim());
        Assert.Equal("/movies/SIVR-505", cut.Find(".already-in-library a").GetAttribute("href"));
        Assert.False(cut.Find("button[type=submit]").HasAttribute("disabled"));
        Assert.Equal(address, Services.GetRequiredService<NavigationManager>().Uri);
    }

    [Fact]
    public async Task SuggestionsThatThrow_ShowTheError_UntilTheNextLookupWorks()
    {
        catalog.SuggestAsync("ssis", Arg.Any<int>(), Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("database is locked"));
        catalog.SuggestAsync("ssis-0", Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(new[] { Row("SSIS-001") });
        var cut = Render<MovieAdd>();

        await cut.Find("input.form-control").InputAsync("ssis");
        Assert.Equal("Could not look up suggestions: database is locked", cut.Find(".alert").TextContent);

        await cut.Find("input.form-control").InputAsync("ssis-0");
        Assert.Empty(cut.FindAll(".alert"));
        Assert.Single(cut.FindAll("button.add-suggestion"));
    }

    [Fact]
    public async Task SuggestionError_GoesWhenTheBoxIsEmptied_AndWhenAMovieIsAdded()
    {
        catalog.SuggestAsync("ssis", Arg.Any<int>(), Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("database is locked"));
        addService.AddIfNotTrackedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new MovieAddOutcome(new MovieAddResult(new Javbuddy.Models.Movie { Code = "SSIS-001" }, false, "not found"), null));
        var cut = Render<MovieAdd>();

        await cut.Find("input.form-control").InputAsync("ssis");
        Assert.Single(cut.FindAll(".alert"));
        await cut.Find("input.form-control").InputAsync("");
        Assert.Empty(cut.FindAll(".alert"));

        await cut.Find("input.form-control").InputAsync("ssis");
        cut.Find("input.form-control").Change("SSIS-001");
        await cut.Find("form").SubmitAsync();
        Assert.StartsWith("Movie added, but no metadata found", cut.Find(".alert").TextContent);
    }

    [Fact]
    public async Task TypingTheNextCode_KeepsWhatBecameOfTheLastMovie_WhetherOrNotTheSuggestionsLoad()
    {
        addService.AddIfNotTrackedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new MovieAddOutcome(new MovieAddResult(new Javbuddy.Models.Movie { Code = "ABC-123" }, false, "not found"), null));
        catalog.SuggestAsync("bad", Arg.Any<int>(), Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("database is locked"));
        var cut = Render<MovieAdd>();
        cut.Find("input.form-control").Change("ABC-123");
        await cut.Find("form").SubmitAsync();

        await cut.Find("input.form-control").InputAsync("ssis");
        Assert.StartsWith("Movie added, but no metadata found", cut.Find(".alert").TextContent);

        await cut.Find("input.form-control").InputAsync("bad");
        Assert.Equal("Could not look up suggestions: database is locked", cut.Find(".add-suggestions-error").TextContent);
        Assert.Contains("Movie added, but no metadata found", cut.Markup);
    }

    [Fact]
    public async Task ACircuitResumedWhileTyping_BringsTheCodeBack_OverTheOneInTheAddress()
    {
        CircuitSnapshot snapshot;
        await using (var before = new BunitContext())
        {
            before.Services.AddSingleton(addService);
            before.Services.AddSingleton(catalog);
            var pause = new CircuitSnapshot().Start(before, resumed: false);
            // Typed, but the box was never left.
            before.Render<MovieAdd>().Find("input.form-control").Input("typed-1");
            snapshot = await pause();
        }
        snapshot.Start(this);
        Services.GetRequiredService<NavigationManager>().NavigateTo("/add/new?code=LINK-1");

        Assert.Equal("typed-1", Render<MovieAdd>().Find("input.form-control").GetAttribute("value"));
    }
}
