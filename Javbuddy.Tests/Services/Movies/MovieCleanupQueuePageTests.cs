using System.Data.Common;
using System.Text.Json;
using Javbuddy.Models;
using Javbuddy.Services.Api;
using Javbuddy.Services.LocalLibrary;
using Javbuddy.Services.Movies;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using NSubstitute;

namespace Javbuddy.Tests.Services.Movies;

/// <summary>The Cleanup queue a page at a time, as list_cleanup_queue and GET /movies/cleanup-queue give it: always what the
/// Cleanup page's own queue (<see cref="IMovieCleanupService.BuildQueueAsync"/>) is.</summary>
public sealed class MovieCleanupQueuePageTests : IDisposable
{
    private readonly SelectCommandCounter selects = new();
    private readonly BeforeDetailsRead beforeDetails = new();
    private readonly TestDbContextFactory factory;
    private readonly MovieCleanupSessionTracker sessions = TestServices.MovieCleanupSessionTracker();
    private readonly MovieCleanupService service;

    public MovieCleanupQueuePageTests()
    {
        factory = new TestDbContextFactory(selects, beforeDetails);
        service = TestServices.MovieCleanupService(factory, Substitute.For<ILibraryFolderResolver>(), sessionTracker: sessions);
    }

    public void Dispose() => factory.Dispose();

    private async Task<ApiOutcome<CleanupQueue>> AskAsync(string? order = null, int? actorId = null, bool? unreviewedOnly = null, int? skip = null, int? take = null) =>
        await ApiMovieOperations.GetCleanupQueueAsync(order, actorId, unreviewedOnly, skip, take, service, TestServices.ActorService(factory), CancellationToken.None);

    private async Task<CleanupQueue> ListAsync(string? order = null, int? actorId = null, bool? unreviewedOnly = null, int? skip = null, int? take = null)
    {
        var outcome = await AskAsync(order, actorId, unreviewedOnly, skip, take);
        Assert.True(outcome.IsSuccess);
        return outcome.Value;
    }

    public static TheoryData<string, CleanupOrder, string?, bool, int> Queues()
    {
        var data = new TheoryData<string, CleanupOrder, string?, bool, int>();
        foreach (var (name, order) in new[] { ("largest", CleanupOrder.LargestFirst), ("oldest", CleanupOrder.OldestAdded) })
        {
            data.Add(name, order, null, false, 7);
            data.Add(name, order, null, true, 5);
            data.Add(name, order, "plain", false, 3);
            data.Add(name, order, "plain", true, 1);
            data.Add(name, order, "favorite", false, 2);
            data.Add(name, order, "favorite", true, 1);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Queues))]
    public async Task ThePagesTogether_AreThePagesQueue_WithRunningTotalsFromItsStart(string order, CleanupOrder pageOrder, string? actor, bool unreviewedOnly, int count)
    {
        var library = await CleanupQueueLibrary.SeedAsync(factory);
        int? actorId = actor switch { "plain" => library.PlainActorId, "favorite" => library.FavoriteActorId, _ => null };
        var expected = await service.BuildQueueAsync(pageOrder, actorId, CleanupMode.Cleanup, unreviewedOnly);
        await using var db = await factory.CreateDbContextAsync();
        var movies = await db.Movies.AsNoTracking().ToDictionaryAsync(m => m.Id);

        var items = new List<CleanupQueueMovie>();
        for (var skip = 0; skip < count; skip += 2)
        {
            var page = await ListAsync(order, actorId, unreviewedOnly, skip, take: 2);
            Assert.Equal((count, skip, 2), (page.Total, page.Skip, page.Take));
            Assert.Equal(expected.Sum(id => movies[id].LocalFileSizeBytes ?? 0), page.TotalSizeBytes);
            Assert.Equal(Math.Min(2, count - skip), page.Items.Count);
            items.AddRange(page.Items);
        }

        Assert.Equal(count, expected.Count);
        Assert.Equal(expected, items.Select(m => m.Id));
        long size = 0;
        foreach (var item in items)
        {
            var movie = movies[item.Id];
            size += movie.LocalFileSizeBytes ?? 0;
            Assert.Equal((movie.Code, movie.LocalFileSizeBytes, size), (item.Code, item.SizeBytes, item.CumulativeSizeBytes));
            Assert.Equal((movie.FileAddedAt ?? movie.CreatedAt, movie.LastReviewedAt), (item.AddedAt, item.LastReviewedAt));
            Assert.Equal(movie.IsFavorite, item.IsFavorite);
            Assert.Equal((await service.GetMovieActorsAsync(movie.Id, movie.MetaActresses)).Select(a => a.Name), item.CastNames);
            Assert.Equal(item.CastNames.Count, item.CastCount);
        }
    }

    [Fact]
    public async Task WithoutArguments_ItIsTheLargestFirst_UnknownSizesLastAsZero()
    {
        await CleanupQueueLibrary.SeedAsync(factory);

        var queue = await ListAsync();

        Assert.Equal(CleanupQueueLibrary.LargestFirst, queue.Items.Select(m => m.Code));
        Assert.Equal([9, 14, 19, 24, 24, 24, 24], queue.Items.Select(m => m.CumulativeSizeBytes / CleanupQueueLibrary.Gigabyte));
        Assert.Equal((7, 0, ApiPaging.DefaultTake, 24 * CleanupQueueLibrary.Gigabyte), (queue.Total, queue.Skip, queue.Take, queue.TotalSizeBytes));
        Assert.Equal([null, 0, null], queue.Items.TakeLast(3).Select(m => m.SizeBytes));
        var first = queue.Items[0];
        Assert.Equal("Example title", first.Title);
        // The linked actor's own name, as on the card, and not the one in the cast text.
        Assert.Equal(["Example Jane", "Unlinked Name"], first.CastNames);
        Assert.Null(queue.Items[1].Title);
        Assert.All(queue.Items, m => Assert.Equal(DateTimeKind.Utc, m.AddedAt.Kind));
        Assert.Equal(DateTimeKind.Utc, queue.Items[1].LastReviewedAt!.Value.Kind);
    }

    /// <summary>A favorite actor's movie isn't a favorite itself.</summary>
    [Fact]
    public async Task FavoriteMovies_AreInTheQueue_AndMarked()
    {
        var library = await CleanupQueueLibrary.SeedAsync(factory);

        Assert.Equal(["CLN-02", "CLN-01"], (await ListAsync()).Items.Where(m => m.IsFavorite).Select(m => m.Code));
        Assert.All((await ListAsync(actorId: library.FavoriteActorId)).Items, m => Assert.False(m.IsFavorite));
    }

    [Fact]
    public async Task OldestFirst_GoesByTheDateInAddedAt()
    {
        await CleanupQueueLibrary.SeedAsync(factory);

        var queue = await ListAsync(" OLDEST ");

        Assert.Equal(CleanupQueueLibrary.OldestFirst, queue.Items.Select(m => m.Code));
        Assert.Equal(queue.Items.Select(m => m.AddedAt).Order(), queue.Items.Select(m => m.AddedAt));
    }

    /// <summary>Saved with the highest id first, so that neither the order they were saved in nor chance gives this one.</summary>
    [Theory]
    [InlineData(CleanupOrder.LargestFirst)]
    [InlineData(CleanupOrder.OldestAdded)]
    public async Task TiesAreBrokenById_OnThePageToo(CleanupOrder order)
    {
        foreach (var id in new[] { 500, 300, 400, 100, 200 })
        {
            await factory.AddAsync(new Movie { Id = id, Code = $"TIE-{id}", Status = MovieStatus.Got, LocalFileSizeBytes = 5, FileAddedAt = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc) });
        }

        Assert.Equal([100, 200, 300, 400, 500], await service.BuildQueueAsync(order));
        Assert.Equal([300, 400], (await service.GetQueuePageAsync(order, null, false, 2, 2)).Rows.Select(r => r.Movie.Id));
    }

    [Fact]
    public async Task PastTheEnd_ThereAreNoItems_ButTheTotals()
    {
        await CleanupQueueLibrary.SeedAsync(factory);

        var queue = await ListAsync(skip: 7);

        Assert.Empty(queue.Items);
        Assert.Equal((7, 24 * CleanupQueueLibrary.Gigabyte), (queue.Total, queue.TotalSizeBytes));
    }

    [Fact]
    public async Task AnEmptyQueue_IsAnEmptyPage()
    {
        await factory.AddAsync(new Movie { Code = "CLN-99", Status = MovieStatus.Missing, LocalFileSizeBytes = 5 });

        var queue = await ListAsync();

        Assert.Empty(queue.Items);
        Assert.Equal((0, 0L), (queue.Total, queue.TotalSizeBytes));
    }

    /// <summary>It was in the queue that was read, so it still counts in the sizes and the total of this page.</summary>
    [Fact]
    public async Task AMovieDeletedWhileThePageIsRead_IsLeftOut_AndTheSizesStillAddUp()
    {
        var library = await CleanupQueueLibrary.SeedAsync(factory);
        var deletedId = library.MovieIds["CLN-01"];
        beforeDetails.Action = async () =>
        {
            await using var db = await factory.CreateDbContextAsync();
            Assert.Equal(1, await db.Movies.Where(m => m.Id == deletedId).ExecuteDeleteAsync());
        };

        var queue = await ListAsync();

        Assert.Null(beforeDetails.Action);
        Assert.Equal(CleanupQueueLibrary.LargestFirst.Where(c => c != "CLN-01"), queue.Items.Select(m => m.Code));
        Assert.Equal([9, 19, 24, 24, 24, 24], queue.Items.Select(m => m.CumulativeSizeBytes / CleanupQueueLibrary.Gigabyte));
        Assert.Equal((7, 24 * CleanupQueueLibrary.Gigabyte), (queue.Total, queue.TotalSizeBytes));

        var next = await ListAsync();
        Assert.Equal((6, 19 * CleanupQueueLibrary.Gigabyte), (next.Total, next.TotalSizeBytes));
        Assert.Equal([9, 14, 19, 19, 19, 19], next.Items.Select(m => m.CumulativeSizeBytes / CleanupQueueLibrary.Gigabyte));
    }

    [Fact]
    public async Task ALongCast_IsCut_AndCounted()
    {
        var names = Enumerable.Range(1, ApiMovieOperations.MaxCleanupCastNames + 2).Select(i => $"Name {i}").ToList();
        await factory.AddAsync(new Movie { Code = "CLN-98", Status = MovieStatus.Got, MetaActresses = string.Join(", ", names) });

        var movie = Assert.Single((await ListAsync()).Items);

        Assert.Equal(names.Take(ApiMovieOperations.MaxCleanupCastNames), movie.CastNames);
        Assert.Equal(names.Count, movie.CastCount);
        // The contract's description of castNames says so.
        Assert.Equal(10, ApiMovieOperations.MaxCleanupCastNames);
    }

    /// <summary>An unidentified performer, whom the cast text never names, is shown as on the card.</summary>
    [Fact]
    public async Task AnUnidentifiedPerformer_IsInTheCastNames()
    {
        var movie = await factory.AddAsync(new Movie { Code = "CLN-97", Status = MovieStatus.Got, MetaActresses = "Unlinked Name" });
        await factory.AddAsync(new Actor { FirstName = "Redhead", LastName = "CLN-97", PlaceholderMovieId = movie.Id, MovieActors = { new MovieActor { MovieId = movie.Id } } });

        var names = Assert.Single((await ListAsync()).Items).CastNames;

        Assert.Equal((await service.GetMovieActorsAsync(movie.Id, movie.MetaActresses)).Select(a => a.Name), names);
        Assert.Equal(2, names.Count);
    }

    [Fact]
    public async Task EveryWrongArgument_IsNamed()
    {
        var outcome = await AskAsync("random", actorId: 987654, skip: -1, take: ApiPaging.MaxTake + 1);

        Assert.False(outcome.IsSuccess);
        var errors = outcome.Error.FieldErrors!;
        Assert.Equal(["actorId", "order", "skip", "take"], errors.Keys.Order());
        Assert.Equal("order must be largest or oldest.", errors["order"].Single());
        Assert.Equal("No actor has the id 987654.", errors["actorId"].Single());
    }

    [Fact]
    public async Task TheNumberOfQueries_DoesNotGrowWithThePage()
    {
        await CleanupQueueLibrary.SeedAsync(factory);
        async Task<int> CountAsync(int take)
        {
            selects.Reset();
            await ListAsync(take: take);
            return selects.Count;
        }

        // The queue, the favorites, the page's movies and their cast.
        Assert.Equal((4, 4), (await CountAsync(1), await CountAsync(7)));
    }

    [Fact]
    public async Task AReviewSessionUnderWay_AndTheMovies_StayAsTheyAre()
    {
        await CleanupQueueLibrary.SeedAsync(factory);
        service.StartSession(await service.BuildQueueAsync(CleanupOrder.OldestAdded), CleanupOrder.OldestAdded);
        service.AdvanceSession((await service.GetQueueMovieAsync(service.ActiveSession!.Queue[0]))!, CleanupOutcome.Kept);
        var session = sessions.ActiveSession;
        var before = await StateAsync();

        await ListAsync();
        await ListAsync("oldest", unreviewedOnly: true, skip: 1, take: 1);

        Assert.Same(session, sessions.ActiveSession);
        Assert.Equal(before, await StateAsync());

        async Task<string> StateAsync()
        {
            await using var db = await factory.CreateDbContextAsync();
            return JsonSerializer.Serialize(new { Session = sessions.ActiveSession, Movies = await db.Movies.AsNoTracking().OrderBy(m => m.Id).ToListAsync() });
        }
    }

    [Fact]
    public async Task WithoutASession_NoneIsStarted()
    {
        await CleanupQueueLibrary.SeedAsync(factory);

        await ListAsync();

        Assert.Null(sessions.ActiveSession);
    }

    /// <summary>Runs <see cref="Action"/> once, between the read of the queue and that of the page's titles and dates.</summary>
    private sealed class BeforeDetailsRead : DbCommandInterceptor
    {
        public Func<Task>? Action { get; set; }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            // The queue itself is read without the titles.
            if (Action is { } action && command.CommandText.Contains("\"MetaTitle\"", StringComparison.Ordinal))
            {
                Action = null;
                await action();
            }
            return result;
        }
    }
}
