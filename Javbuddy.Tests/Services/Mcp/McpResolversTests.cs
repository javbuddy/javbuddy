using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Api;
using Javbuddy.Services.Mcp;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Tags;
using ModelContextProtocol.Protocol;
using NSubstitute;

namespace Javbuddy.Tests.Services.Mcp;

public sealed class McpResolversTests
{
    private readonly ILibraryCodeMatcher matcher = Substitute.For<ILibraryCodeMatcher>();
    private readonly IMovieDetailQueryService details = Substitute.For<IMovieDetailQueryService>();
    private readonly IActorService actors = Substitute.For<IActorService>();
    private readonly ITagService tags = Substitute.For<ITagService>();

    private static TagListItem TagItem(int id, string name, bool needsReview = false, string? parent = null) =>
        new(id, name, 0, needsReview, DateTime.UtcNow, parent is null ? null : 100, parent);

    // ---- movies ----

    [Fact]
    public async Task ResolveMovie_ById()
    {
        var movie = new Movie { Id = 7, Code = "ABP-7" };
        details.GetByIdAsync(7, Arg.Any<CancellationToken>()).Returns(movie);

        var outcome = await McpResolvers.ResolveMovieAsync(7, null, matcher, details, default);

        Assert.Same(movie, outcome.Value!.Movie);
        Assert.Null(outcome.Value.MatchedCode);
    }

    [Fact]
    public async Task ResolveMovie_UnknownId_IsNotFound()
    {
        var outcome = await McpResolvers.ResolveMovieAsync(7, null, matcher, details, default);

        Assert.Equal(ApiErrorKind.NotFound, outcome.Error!.Kind);
        Assert.Equal("No movie has the id 7.", outcome.Error.Message);
    }

    [Fact]
    public async Task ResolveMovie_ByCode_GoesThroughTheFuzzyMatcher_AndSaysWhatItMatched()
    {
        var movie = new Movie { Id = 1, Code = "ABP-1" };
        matcher.MatchAsync("118abp00001", Arg.Any<CancellationToken>())
            .Returns(new LibraryCodeMatch("118ABP-00001", "ABP1", new TrackedMovieRef(1, "ABP-1", MovieStatus.Missing), null));
        details.GetByCodeAsync("ABP-1", Arg.Any<CancellationToken>()).Returns(movie);

        var outcome = await McpResolvers.ResolveMovieAsync(null, " 118abp00001 ", matcher, details, default);

        Assert.Same(movie, outcome.Value!.Movie);
        Assert.Equal("ABP-1", outcome.Value.MatchedCode);
    }

    [Fact]
    public async Task ResolveMovie_UntrackedCode_IsNotFound()
    {
        matcher.MatchAsync("XYZ-1", Arg.Any<CancellationToken>()).Returns(new LibraryCodeMatch("XYZ-1", "XYZ1", null, null));

        var outcome = await McpResolvers.ResolveMovieAsync(null, "XYZ-1", matcher, details, default);

        Assert.Equal(ApiErrorKind.NotFound, outcome.Error!.Kind);
        Assert.Equal("The library has no movie matching XYZ-1. search_library finds movies by title.", outcome.Error.Message);
    }

    [Theory]
    [InlineData(1, "ABP-1", "Send either movieId or code, not both.")]
    [InlineData(null, null, "Send movieId or code.")]
    [InlineData(null, " ", "Send movieId or code.")]
    public async Task ResolveMovie_NeedsExactlyOneOfIdAndCode(int? id, string? code, string message)
    {
        var outcome = await McpResolvers.ResolveMovieAsync(id, code, matcher, details, default);

        Assert.Equal(ApiErrorKind.Invalid, outcome.Error!.Kind);
        Assert.Equal(message, outcome.Error.Message);
    }

    [Fact]
    public async Task ABlankTextBesideAnId_CountsAsNotSent()
    {
        details.GetByIdAsync(7, Arg.Any<CancellationToken>()).Returns(new Movie { Id = 7, Code = "ABP-7" });
        actors.GetByIdAsync(3, Arg.Any<CancellationToken>()).Returns(new Actor { Id = 3 });
        tags.GetTagItemAsync(4, Arg.Any<CancellationToken>()).Returns(TagItem(4, "Drama"));

        Assert.Equal(7, (await McpResolvers.ResolveMovieAsync(7, " ", matcher, details, default)).Value!.Movie.Id);
        Assert.Equal(3, (await McpResolvers.ResolveActorAsync(3, "", "actorName", actors, default)).Value!.Id);
        Assert.Equal(4, (await McpResolvers.ResolveTagAsync(4, " ", approvedOnly: true, tags, default)).Value!.Id);
    }

    // ---- actors ----

    [Fact]
    public async Task ResolveActor_ByTheNameTheirPageUses()
    {
        var actor = new Actor { Id = 3, FirstName = "Yua", LastName = "Mikami" };
        actors.GetByRouteNameAsync("Mikami Yua", Arg.Any<CancellationToken>()).Returns(actor);

        var outcome = await McpResolvers.ResolveActorAsync(null, " Mikami Yua ", "actorName", actors, default);

        Assert.Same(actor, outcome.Value);
        await actors.DidNotReceiveWithAnyArgs().SearchActorsAsync(default!, default);
    }

    [Fact]
    public async Task ResolveActor_ElseASearchWithOneHit()
    {
        var actor = new Actor { Id = 3, FirstName = "Yua", LastName = "Mikami" };
        actors.SearchActorsAsync("Yua", Arg.Any<CancellationToken>()).Returns([new ActorSearchItem(3, "Mikami Yua", false)]);
        actors.GetByIdAsync(3, Arg.Any<CancellationToken>()).Returns(actor);

        var outcome = await McpResolvers.ResolveActorAsync(null, "Yua", "actorName", actors, default);

        Assert.Same(actor, outcome.Value);
    }

    [Fact]
    public async Task ResolveActor_SeveralHits_IsAnErrorListingThem()
    {
        actors.SearchActorsAsync("Yu", Arg.Any<CancellationToken>()).Returns([new ActorSearchItem(3, "Mikami Yua", false), new ActorSearchItem(4, "Yuki Aoi", false)]);

        var outcome = await McpResolvers.ResolveActorAsync(null, "Yu", "actorName", actors, default);

        Assert.Equal(ApiErrorKind.Invalid, outcome.Error!.Kind);
        Assert.Contains("Mikami Yua (id 3)", outcome.Error.Message);
        Assert.Contains("Yuki Aoi (id 4)", outcome.Error.Message);
        Assert.EndsWith("Send the right one's id as actorId instead.", outcome.Error.Message);
        Assert.Equal(["actorName"], outcome.Error.FieldErrors!.Keys);
    }

    [Fact]
    public async Task ResolveActor_NoHit_IsNotFound()
    {
        actors.SearchActorsAsync("Nobody", Arg.Any<CancellationToken>()).Returns([]);

        var outcome = await McpResolvers.ResolveActorAsync(null, "Nobody", "actorName", actors, default);

        Assert.Equal(ApiErrorKind.NotFound, outcome.Error!.Kind);
    }

    [Theory]
    [InlineData(3, "Mikami Yua", "Send either actorId or actorName, not both.")]
    [InlineData(null, null, "Send actorId or actorName.")]
    [InlineData(null, " ", "Send actorId or actorName.")]
    public async Task ResolveActor_NeedsExactlyOneOfIdAndName(int? id, string? name, string message)
    {
        var outcome = await McpResolvers.ResolveActorAsync(id, name, "actorName", actors, default);

        Assert.Equal(ApiErrorKind.Invalid, outcome.Error!.Kind);
        Assert.Equal(message, outcome.Error.Message);
    }

    // ---- tags ----

    [Fact]
    public async Task ResolveTag_ByExactName_IgnoringCase()
    {
        tags.GetTagsAsync("drama", TagSortOrder.NameAsc, Arg.Any<CancellationToken>()).Returns([TagItem(1, "Melodrama"), TagItem(2, "Drama")]);

        var outcome = await McpResolvers.ResolveTagAsync(null, "drama", approvedOnly: true, tags, default);

        Assert.Equal(2, outcome.Value!.Id);
    }

    [Theory]
    [InlineData("Genre › Drama")]
    [InlineData("genre##drama")]
    public async Task ResolveTag_ASubtagByItsLabel(string name)
    {
        tags.GetTagsAsync(Arg.Any<string>(), TagSortOrder.NameAsc, Arg.Any<CancellationToken>()).Returns([TagItem(5, "Drama", parent: "Genre")]);

        var outcome = await McpResolvers.ResolveTagAsync(null, name, approvedOnly: true, tags, default);

        Assert.Equal(5, outcome.Value!.Id);
        await tags.Received(1).GetTagsAsync(Arg.Is<string>(s => s.Equals("Drama", StringComparison.OrdinalIgnoreCase)), TagSortOrder.NameAsc, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ResolveTag_AwaitingReview_IsRefusedOnlyWhenApprovedOnly()
    {
        tags.GetTagsAsync("New", TagSortOrder.NameAsc, Arg.Any<CancellationToken>()).Returns([TagItem(9, "New", needsReview: true)]);

        var refused = await McpResolvers.ResolveTagAsync(null, "New", approvedOnly: true, tags, default);
        var allowed = await McpResolvers.ResolveTagAsync(null, "New", approvedOnly: false, tags, default);

        Assert.Equal(ApiErrorKind.Unprocessable, refused.Error!.Kind);
        Assert.Contains("awaiting review", refused.Error.Message);
        Assert.Equal(9, allowed.Value!.Id);
    }

    [Fact]
    public async Task ResolveTag_UnknownName_IsNotFound_AndNothingIsCreated()
    {
        tags.GetTagsAsync("Nope", TagSortOrder.NameAsc, Arg.Any<CancellationToken>()).Returns([TagItem(1, "Nope Not This")]);

        var outcome = await McpResolvers.ResolveTagAsync(null, "Nope", approvedOnly: true, tags, default);

        Assert.Equal(ApiErrorKind.NotFound, outcome.Error!.Kind);
        await tags.DidNotReceiveWithAnyArgs().CreateTagAsync(default!, default);
        await tags.DidNotReceiveWithAnyArgs().CreateTagAsync(default!, default, default);
    }

    [Fact]
    public async Task ResolveTag_ById_AndUnknownId()
    {
        tags.GetTagItemAsync(4, Arg.Any<CancellationToken>()).Returns(TagItem(4, "Drama"));

        Assert.Equal(4, (await McpResolvers.ResolveTagAsync(4, null, approvedOnly: false, tags, default)).Value!.Id);
        Assert.Equal(ApiErrorKind.NotFound, (await McpResolvers.ResolveTagAsync(5, null, approvedOnly: false, tags, default)).Error!.Kind);
        Assert.Equal(ApiErrorKind.Invalid, (await McpResolvers.ResolveTagAsync(4, "Drama", approvedOnly: false, tags, default)).Error!.Kind);
    }

    [Theory]
    [InlineData(4, "Drama", "Send either tagId or tagName, not both.")]
    [InlineData(null, null, "Send tagId or tagName.")]
    [InlineData(null, " ", "Send tagId or tagName.")]
    public async Task ResolveTag_NeedsExactlyOneOfIdAndName(int? id, string? name, string message)
    {
        var outcome = await McpResolvers.ResolveTagAsync(id, name, approvedOnly: false, tags, default);

        Assert.Equal(ApiErrorKind.Invalid, outcome.Error!.Kind);
        Assert.Equal(message, outcome.Error.Message);
    }

    // ---- list filters ----

    [Theory]
    [InlineData(null, null)]
    [InlineData(7, 4)]
    public async Task ResolveFilter_ABlankName_IsNoFilter(int? actorId, int? tagId)
    {
        var outcome = await McpResolvers.ResolveFilterAsync(actorId, " ", tagId, "", actors, tags, default);

        Assert.Equal(new ResolvedFilter(actorId, tagId), outcome.Value);
        Assert.Empty(actors.ReceivedCalls());
        Assert.Empty(tags.ReceivedCalls());
    }

    [Fact]
    public async Task ResolveFilter_LooksUpNames_ATagAwaitingReviewIncluded()
    {
        actors.GetByRouteNameAsync("Lena", Arg.Any<CancellationToken>()).Returns(new Actor { Id = 7, FirstName = "Lena" });
        tags.GetTagsAsync("Drama", TagSortOrder.NameAsc, Arg.Any<CancellationToken>()).Returns([TagItem(4, "Drama", needsReview: true)]);

        var outcome = await McpResolvers.ResolveFilterAsync(null, "Lena", null, "Drama", actors, tags, default);

        Assert.Equal(new ResolvedFilter(7, 4, "The actor is Lena (id 7)."), outcome.Value);
    }

    [Fact]
    public async Task ResolveFilter_PassesIdsOn_WithoutLookingThemUp()
    {
        var outcome = await McpResolvers.ResolveFilterAsync(7, null, null, null, actors, tags, default);

        Assert.Equal(new ResolvedFilter(7, null), outcome.Value);
        Assert.Empty(actors.ReceivedCalls());
    }

    [Fact]
    public async Task ResolveFilter_AnErrorIsTheOneItsResolverGives_TheActorsFirst()
    {
        var both = await McpResolvers.ResolveFilterAsync(7, "Lena", 4, "Drama", actors, tags, default);
        var tagOnly = await McpResolvers.ResolveFilterAsync(7, null, 4, "Drama", actors, tags, default);

        Assert.Equal("Send either actorId or actorName, not both.", both.Error!.Message);
        Assert.Equal("Send either tagId or tagName, not both.", tagOnly.Error!.Message);
    }

    [Fact]
    public async Task CheckApprovedTag_RefusesAsResolvingByIdDoes_WithoutCountingItsUses()
    {
        tags.GetByIdAsync(1, Arg.Any<CancellationToken>()).Returns(new Tag { Id = 1, Name = "Drama" });
        tags.GetByIdAsync(2, Arg.Any<CancellationToken>()).Returns(new Tag { Id = 2, Name = "New", NeedsReview = true, ParentTag = new Tag { Name = "Genre" } });
        tags.GetByIdAsync(3, Arg.Any<CancellationToken>()).Returns(new Tag { Id = 3, Name = "Tall", IsActorTag = true });

        Assert.Null(await McpResolvers.CheckApprovedTagAsync(1, tags, default));
        var awaiting = await McpResolvers.CheckApprovedTagAsync(2, tags, default);
        Assert.Equal(ApiErrorKind.Unprocessable, awaiting!.Kind);
        Assert.Contains("Genre › New", awaiting.Message);
        Assert.Equal("3 is an actor tag (Tall); these tools only change movie tags.", (await McpResolvers.CheckApprovedTagAsync(3, tags, default))!.Message);
        Assert.Equal(ApiErrorKind.NotFound, (await McpResolvers.CheckApprovedTagAsync(4, tags, default))!.Kind);
        await tags.DidNotReceiveWithAnyArgs().GetTagItemAsync(default, default);
    }

    [Fact]
    public async Task CheckNoActorTag_NamesTheFirstActorTag_WithItsNameAsItIs()
    {
        tags.GetUnknownActorTagIdsAsync(Arg.Any<IReadOnlyCollection<int>>(), Arg.Any<CancellationToken>()).Returns([1, 2]);
        tags.GetByIdAsync(9, Arg.Any<CancellationToken>()).Returns(new Tag { Id = 9, Name = "/Hair/Long", IsActorTag = true });

        var refused = await McpResolvers.CheckNoActorTagAsync([1, 9, 2], tags, default);
        var fine = await McpResolvers.CheckNoActorTagAsync([1, 2], tags, default);

        Assert.Equal(ApiErrorKind.Unprocessable, refused!.Kind);
        Assert.Equal("9 is an actor tag (/Hair/Long); these tools only change movie tags.", refused.MessageWithNames);
        Assert.Null(fine);
        Assert.Null(await McpResolvers.CheckNoActorTagAsync([], tags, default));
    }

    [Fact]
    public async Task ATooLongListOfTags_IsRefused_BeforeAnythingIsLookedUp()
    {
        var ids = Enumerable.Range(1, 501).ToArray();
        var library = new McpLibraryTools(actors, null!, tags, null!, null!, null!, matcher, null!, null!, details);
        var destructive = new McpLibraryDestructiveTools(null!, details, actors, null!, tags);

        CallToolResult[] results = [await library.ApproveTags(ids), await destructive.IgnoreTags(ids), await destructive.MergeTags(ids, 1)];

        Assert.All(results, r => Assert.Contains("must hold between 1 and 500 ids.", Assert.IsType<TextContentBlock>(r.Content[0]).Text));
        Assert.Empty(tags.ReceivedCalls());
    }

    [Fact]
    public void Name_IsTheArgumentsWireName_OrNullWhenLeftOut()
    {
        Assert.Equal("got", McpResolvers.Name<ApiMovieStatus>(ApiMovieStatus.Got));
        Assert.Equal("mostUsed", McpResolvers.Name<McpTagSort>(McpTagSort.MostUsed));
        Assert.Null(McpResolvers.Name<ApiMovieStatus>(null));
    }
}
