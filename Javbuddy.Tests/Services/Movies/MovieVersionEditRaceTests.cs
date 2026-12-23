using System.Text.Json;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Api;
using Javbuddy.Services.Movies;
using Javbuddy.Services.SceneMedia;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using NSubstitute;

namespace Javbuddy.Tests.Services.Movies;

/// <summary>PATCH /movies/{id}/files/{fileId} (and MCP set_movie_version) while another writer changes the movie's
/// versions: the edit is applied whole or not at all.</summary>
public sealed class MovieVersionEditRaceTests : IDisposable
{
    private const string EverythingBody = """{"contentType":"decensored","vrType":"VR180 TB","isPrimary":true}""";

    private readonly BeforeVrSave before = new();
    private readonly TestDbContextFactory factory;
    private readonly MovieChangeNotifier notifier = TestServices.MovieChangeNotifier();
    private readonly IMainVideoChangeHandler mainVideoChanged = Substitute.For<IMainVideoChangeHandler>();
    private int notified;

    public MovieVersionEditRaceTests()
    {
        factory = new TestDbContextFactory(before);
        notifier.Changed += () => notified++;
    }

    public void Dispose() => factory.Dispose();

    /// <summary>Runs another writer's change before each save that sets a VR format by hand: the middle part of the
    /// edit.</summary>
    private sealed class BeforeVrSave : SaveChangesInterceptor
    {
        public Func<int, Task>? Action { get; set; }
        public int Runs { get; private set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Action is { } run && eventData.Context!.ChangeTracker.Entries<MovieFile>().Any(e => e.State == EntityState.Modified && e.Property(f => f.VrTypePinned).IsModified))
            {
                await run(++Runs);
            }
            return result;
        }
    }

    private async Task<(int MovieId, int PrimaryId, int OtherId)> SeedAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        var primary = new MovieFile { FileName = "RACE-001.mp4", IsPrimary = true };
        var other = new MovieFile { FileName = "RACE-001-2D.mp4", VersionTag = "2D" };
        var movie = new Movie { Code = "RACE-001", Status = MovieStatus.Got, MovieFiles = { primary, other } };
        db.Movies.Add(movie);
        await db.SaveChangesAsync();
        return (movie.Id, primary.Id, other.Id);
    }

    private async Task<Movie> ReadAsync(int id)
    {
        await using var db = await factory.CreateDbContextAsync();
        return await db.Movies.AsNoTracking().Include(m => m.MovieFiles).SingleAsync(m => m.Id == id);
    }

    private async Task EditAsync(int id, Action<Movie> edit)
    {
        await using var db = await factory.CreateDbContextAsync();
        edit(await db.Movies.Include(m => m.MovieFiles).SingleAsync(m => m.Id == id));
        await db.SaveChangesAsync();
    }

    private Task<ApiOutcome<IReadOnlyList<MovieVersion>>> PatchAsync(int movieId, int fileId, string json) =>
        ApiMovieWriteOperations.PatchFileAsync(
            movieId, fileId, JsonSerializer.Deserialize<JsonElement>(json),
            TestServices.MovieService(factory, notifier, mainVideoChanged: mainVideoChanged),
            TestServices.MovieDetailQueryService(factory), CancellationToken.None);

    [Fact]
    public async Task AConflictThatKeepsComingBack_LeavesNothingApplied()
    {
        var (movieId, primaryId, otherId) = await SeedAsync();
        before.Action = run => EditAsync(movieId, m => m.LocalFileSizeBytes = run);

        var outcome = await PatchAsync(movieId, otherId, EverythingBody);

        Assert.False(outcome.IsSuccess);
        Assert.Equal(ApiErrorKind.Conflict, outcome.Error.Kind);
        Assert.Equal(MovieConcurrency.MaxAttempts, before.Runs);
        var files = (await ReadAsync(movieId)).MovieFiles.ToDictionary(f => f.Id);
        Assert.Equal((MovieContentType.Censored, false, null, false), (files[otherId].ContentType, files[otherId].VrTypePinned, files[otherId].VrType, files[otherId].IsPrimary));
        Assert.True(files[primaryId].IsPrimary);
        Assert.Equal(0, notified);
        await mainVideoChanged.DidNotReceiveWithAnyArgs().OnMovieFilesChangedAsync(default, default, default, default);
    }

    [Fact]
    public async Task AConflictThatPasses_AppliesEverything_AndAnnouncesItOnce()
    {
        var (movieId, _, otherId) = await SeedAsync();
        before.Action = run => run == 1 ? EditAsync(movieId, m => m.Status = MovieStatus.Missing) : Task.CompletedTask;

        var outcome = await PatchAsync(movieId, otherId, EverythingBody);

        Assert.True(outcome.IsSuccess);
        Assert.Equal(2, before.Runs);
        var stored = await ReadAsync(movieId);
        Assert.Equal((MovieStatus.Missing, MovieContentType.Decensored, "VR180 TB"), (stored.Status, stored.ContentType, stored.VrType));
        Assert.Equal([otherId], stored.MovieFiles.Where(f => f.IsPrimary).Select(f => f.Id));
        Assert.Equal(1, notified);
        await mainVideoChanged.ReceivedWithAnyArgs(1).OnMovieFilesChangedAsync(default, default, default, default);
    }

    [Fact]
    public async Task AVersionDeletedMeanwhile_IsRefused_AndTheMovieKeepsItsContentType()
    {
        var (movieId, primaryId, _) = await SeedAsync();
        before.Action = _ => EditAsync(movieId, m => m.MovieFiles.Remove(m.MovieFiles.Single(f => f.Id == primaryId)));

        var outcome = await PatchAsync(movieId, primaryId, """{"contentType":"decensored","vrType":"VR180 TB"}""");

        Assert.False(outcome.IsSuccess);
        Assert.Equal(ApiErrorKind.Unprocessable, outcome.Error.Kind);
        Assert.Equal(1, before.Runs);
        var stored = await ReadAsync(movieId);
        Assert.Equal((MovieContentType.Censored, null), (stored.ContentType, stored.VrType));
        Assert.Equal(0, notified);
    }
}
