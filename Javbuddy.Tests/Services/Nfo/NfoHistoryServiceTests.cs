using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.LocalLibrary;
using Javbuddy.Services.Nfo;
using Javbuddy.Tests.TestSupport;
using NSubstitute;

namespace Javbuddy.Tests.Services.Nfo;

public class NfoHistoryServiceTests
{
    /// <summary>A local library whose single .nfo lives in memory: a conditional save swaps it
    /// while it holds the expected content, like the real client does through NfoFileWriter.</summary>
    private sealed class FakeNfo
    {
        public string? Content { get; set; } = "<movie>v0</movie>";

        public ITestLocalLibrary Client { get; } = Substitute.For<ITestLocalLibrary>();

        public FakeNfo()
        {
            Client.SaveRawNfoIfUnchangedAsync("ABC-123", Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns(call =>
                {
                    if (Content is null) return ConditionalNfoSaveResult.NotFoundOrUnwritable;
                    if (Content != call.ArgAt<string>(1)) return ConditionalNfoSaveResult.FileChanged;
                    Content = call.ArgAt<string>(2);
                    return ConditionalNfoSaveResult.Saved;
                });
        }
    }

    private static int SeedMovie(TestDbContextFactory factory)
    {
        using var db = factory.CreateDbContext();
        var movie = new Movie { Code = "ABC-123" };
        db.Movies.Add(movie);
        db.SaveChanges();
        return movie.Id;
    }

    [Fact]
    public async Task SaveIfUnchangedAsync_StoresNothing_WhenContentIsUnchanged()
    {
        using var factory = new TestDbContextFactory();
        var movieId = SeedMovie(factory);
        var service = new NfoHistoryService(factory, new FakeNfo().Client, new DatabaseMaintenanceGate(), TimeProvider.System);

        Assert.Equal(ConditionalNfoSaveResult.Saved, await service.SaveIfUnchangedAsync(movieId, "<movie>v0</movie>", "<movie>v0</movie>"));

        Assert.Empty(await service.GetGenerationsAsync(movieId));
    }

    [Fact]
    public async Task SaveIfUnchangedAsync_ReturnsNotFoundAndStoresNothing_WhenTheNfoCannotBeWritten()
    {
        using var factory = new TestDbContextFactory();
        var movieId = SeedMovie(factory);
        var nfo = new FakeNfo { Content = null };
        var service = new NfoHistoryService(factory, nfo.Client, new DatabaseMaintenanceGate(), TimeProvider.System);

        Assert.Equal(ConditionalNfoSaveResult.NotFoundOrUnwritable, await service.SaveIfUnchangedAsync(movieId, "<movie>v0</movie>", "<movie>v1</movie>"));

        Assert.Empty(await service.GetGenerationsAsync(movieId));
    }

    [Fact]
    public async Task SaveIfUnchangedAsync_KeepsOnlyTheNewestGenerations()
    {
        using var factory = new TestDbContextFactory();
        var movieId = SeedMovie(factory);
        var service = new NfoHistoryService(factory, new FakeNfo().Client, new DatabaseMaintenanceGate(), TimeProvider.System);

        for (var i = 1; i <= NfoHistoryService.GenerationsKept + 2; i++)
        {
            Assert.Equal(ConditionalNfoSaveResult.Saved, await service.SaveIfUnchangedAsync(movieId, $"<movie>v{i - 1}</movie>", $"<movie>v{i}</movie>"));
        }

        // v7 is on disk; v2–v6 are the five kept, newest first.
        Assert.Equal(
            ["<movie>v6</movie>", "<movie>v5</movie>", "<movie>v4</movie>", "<movie>v3</movie>", "<movie>v2</movie>"],
            (await service.GetGenerationsAsync(movieId)).Select(g => g.Content));
    }

    /// <summary>Each write by its trigger, on a file that starts as "0" and holds the write's number afterwards.</summary>
    [Theory]
    // The original and the version saved by hand (2) stay, however many automatic writes follow.
    [InlineData("AMAAAAAAAA", "0 2 7 8 9")]
    // Nothing an automatic write may remove, so there is one more until the next other write.
    [InlineData("MMMMMA", "0 1 2 3 4 5")]
    [InlineData("MMMMMAM", "2 3 4 5 6")]
    // Another write removes the automatic versions first as well.
    [InlineData("AAAAAM", "0 2 3 4 5")]
    public async Task AddGenerationAsync_AnAutomaticWrite_OnlyRemovesVersionsMadeAutomatically(string writes, string kept)
    {
        using var factory = new TestDbContextFactory();
        var movieId = SeedMovie(factory);
        for (var i = 0; i < writes.Length; i++)
        {
            await using var db = await factory.CreateDbContextAsync();
            await NfoHistoryService.AddGenerationAsync(db, movieId, $"{i}", $"{i + 1}",
                writes[i] == 'A' ? NfoWriteTrigger.AutoResolve : NfoWriteTrigger.ManualEdit, new DateTime(2026, 12, 1, 0, i, 0, DateTimeKind.Utc), CancellationToken.None);
            await db.SaveChangesAsync();
        }

        await using var read = await factory.CreateDbContextAsync();
        Assert.Equal(kept, string.Join(' ', read.NfoGenerations.AsEnumerable().OrderBy(g => g.Id).Select(g => g.Content)));
    }

    [Fact]
    public async Task SaveIfUnchangedAsync_WritesAndStoresTheReplacedVersion_WhenTheFileStillHoldsTheExpectedContent()
    {
        using var factory = new TestDbContextFactory();
        var movieId = SeedMovie(factory);
        var nfo = new FakeNfo();
        var service = new NfoHistoryService(factory, nfo.Client, new DatabaseMaintenanceGate(), TimeProvider.System);

        Assert.Equal(ConditionalNfoSaveResult.Saved, await service.SaveIfUnchangedAsync(movieId, "<movie>v0</movie>", "<movie>v1</movie>"));

        Assert.Equal("<movie>v1</movie>", nfo.Content);
        var generation = Assert.Single(await service.GetGenerationsAsync(movieId));
        Assert.Equal("<movie>v0</movie>", generation.Content);
        Assert.Equal(NfoWriteTrigger.ManualEdit, generation.Trigger);
    }

    [Fact]
    public async Task SaveIfUnchangedAsync_WritesAndStoresNothing_WhenTheFileChangedSinceItWasRead()
    {
        using var factory = new TestDbContextFactory();
        var movieId = SeedMovie(factory);
        var nfo = new FakeNfo { Content = "<movie>rewritten by an actor sync</movie>" };
        var service = new NfoHistoryService(factory, nfo.Client, new DatabaseMaintenanceGate(), TimeProvider.System);

        Assert.Equal(ConditionalNfoSaveResult.FileChanged, await service.SaveIfUnchangedAsync(movieId, "<movie>v0</movie>", "<movie>v1</movie>"));

        Assert.Equal("<movie>rewritten by an actor sync</movie>", nfo.Content);
        Assert.Empty(await service.GetGenerationsAsync(movieId));
    }

    [Fact]
    public async Task SaveIfUnchangedAsync_ReturnsNotFound_ForAnUnknownMovie()
    {
        using var factory = new TestDbContextFactory();
        var movieId = SeedMovie(factory);
        var nfo = new FakeNfo();
        var service = new NfoHistoryService(factory, nfo.Client, new DatabaseMaintenanceGate(), TimeProvider.System);

        Assert.Equal(ConditionalNfoSaveResult.NotFoundOrUnwritable, await service.SaveIfUnchangedAsync(movieId + 1, "<movie>v0</movie>", "<movie>v1</movie>"));

        Assert.Equal("<movie>v0</movie>", nfo.Content);
    }

    [Fact]
    public async Task RestoreAsync_WritesTheOldContentBack_AndKeepsTheReplacedVersion()
    {
        using var factory = new TestDbContextFactory();
        var movieId = SeedMovie(factory);
        var nfo = new FakeNfo();
        var service = new NfoHistoryService(factory, nfo.Client, new DatabaseMaintenanceGate(), TimeProvider.System);
        await service.SaveIfUnchangedAsync(movieId, "<movie>v0</movie>", "<movie>v1</movie>");
        var v0 = Assert.Single(await service.GetGenerationsAsync(movieId));

        Assert.Equal(NfoRestoreResult.Restored, await service.RestoreAsync(movieId, v0.Id, "<movie>v1</movie>"));

        Assert.Equal("<movie>v0</movie>", nfo.Content);
        var newest = (await service.GetGenerationsAsync(movieId))[0];
        Assert.Equal(NfoWriteTrigger.Restore, newest.Trigger);
        Assert.Equal("<movie>v1</movie>", newest.Content);
    }

    [Fact]
    public async Task RestoreAsync_ReturnsVersionNotFound_ForAnotherMoviesGeneration()
    {
        using var factory = new TestDbContextFactory();
        var movieId = SeedMovie(factory);
        var nfo = new FakeNfo();
        var service = new NfoHistoryService(factory, nfo.Client, new DatabaseMaintenanceGate(), TimeProvider.System);
        await service.SaveIfUnchangedAsync(movieId, "<movie>v0</movie>", "<movie>v1</movie>");
        var generation = Assert.Single(await service.GetGenerationsAsync(movieId));

        Assert.Equal(NfoRestoreResult.VersionNotFound, await service.RestoreAsync(movieId + 1, generation.Id, "<movie>v1</movie>"));
        Assert.Equal("<movie>v1</movie>", nfo.Content);
    }

    [Fact]
    public async Task RestoreAsync_FromASecondTab_IsRefused_AndLosesNothing()
    {
        using var factory = new TestDbContextFactory();
        var movieId = SeedMovie(factory);
        var nfo = new FakeNfo();
        var service = new NfoHistoryService(factory, nfo.Client, new DatabaseMaintenanceGate(), TimeProvider.System);
        await service.SaveIfUnchangedAsync(movieId, "<movie>v0</movie>", "<movie>v1</movie>");
        await service.SaveIfUnchangedAsync(movieId, "<movie>v1</movie>", "<movie>v2</movie>");
        // Both tabs show the history next to v2.
        var generations = await service.GetGenerationsAsync(movieId);
        var v1 = generations[0];
        var v0 = generations[1];

        Assert.Equal(NfoRestoreResult.Restored, await service.RestoreAsync(movieId, v0.Id, "<movie>v2</movie>"));
        Assert.Equal(NfoRestoreResult.FileChanged, await service.RestoreAsync(movieId, v1.Id, "<movie>v2</movie>"));

        Assert.Equal("<movie>v0</movie>", nfo.Content);
        Assert.Equal(["<movie>v2</movie>", "<movie>v1</movie>", "<movie>v0</movie>"], (await service.GetGenerationsAsync(movieId)).Select(g => g.Content));
    }

    [Fact]
    public async Task RestoreAsync_KeepsTheVersion_WhenTheNfoWasDeleted()
    {
        using var factory = new TestDbContextFactory();
        var movieId = SeedMovie(factory);
        var nfo = new FakeNfo();
        var service = new NfoHistoryService(factory, nfo.Client, new DatabaseMaintenanceGate(), TimeProvider.System);
        await service.SaveIfUnchangedAsync(movieId, "<movie>v0</movie>", "<movie>v1</movie>");
        var v0 = Assert.Single(await service.GetGenerationsAsync(movieId));
        nfo.Content = null;

        Assert.Equal(NfoRestoreResult.NotFoundOrUnwritable, await service.RestoreAsync(movieId, v0.Id, "<movie>v1</movie>"));

        Assert.Null(nfo.Content);
        Assert.Equal(v0, Assert.Single(await service.GetGenerationsAsync(movieId)));
    }

    [Fact]
    public async Task RestoreAsync_PutsTheFileBack_WhenTheReplacedVersionCouldNotBeKept()
    {
        using var factory = new TestDbContextFactory();
        var movieId = SeedMovie(factory);
        var nfo = new FakeNfo();
        var service = new NfoHistoryService(factory, nfo.Client, new DatabaseMaintenanceGate(), TimeProvider.System);
        await service.SaveIfUnchangedAsync(movieId, "<movie>v0</movie>", "<movie>v1</movie>");
        var v0 = Assert.Single(await service.GetGenerationsAsync(movieId));
        // Cancelled right after the file was written, so saving the generation fails.
        using var cts = new CancellationTokenSource();
        nfo.Client.When(c => c.SaveRawNfoIfUnchangedAsync("ABC-123", "<movie>v1</movie>", "<movie>v0</movie>", Arg.Any<CancellationToken>()))
            .Do(_ => cts.Cancel());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.RestoreAsync(movieId, v0.Id, "<movie>v1</movie>", cts.Token));

        Assert.Equal("<movie>v1</movie>", nfo.Content);
        Assert.Equal(v0, Assert.Single(await service.GetGenerationsAsync(movieId)));
    }

    [Theory]
    [InlineData(false, "put back as it was")]
    [InlineData(true, "something else has changed the .nfo since")]
    public async Task SaveIfUnchangedAsync_SaysWhatTheFileHolds_WhenTheReplacedVersionCouldNotBeKept(bool changedMeanwhile, string message)
    {
        using var factory = new TestDbContextFactory();
        var movieId = SeedMovie(factory);
        var nfo = new FakeNfo();
        var service = new NfoHistoryService(factory, nfo.Client, new DatabaseMaintenanceGate(), TimeProvider.System);
        // The movie is deleted right after the file was written, so the database refuses its generation.
        nfo.Client.When(c => c.SaveRawNfoIfUnchangedAsync("ABC-123", "<movie>v0</movie>", "<movie>v1</movie>", Arg.Any<CancellationToken>()))
            .Do(_ =>
            {
                using var db = factory.CreateDbContext();
                db.Movies.Remove(db.Movies.Single(m => m.Id == movieId));
                db.SaveChanges();
            });
        if (changedMeanwhile)
        {
            nfo.Client.When(c => c.SaveRawNfoIfUnchangedAsync("ABC-123", "<movie>v1</movie>", "<movie>v0</movie>", Arg.Any<CancellationToken>()))
                .Do(_ => nfo.Content = "<movie>outside</movie>");
        }

        var ex = await Assert.ThrowsAsync<NfoHistoryNotStoredException>(() => service.SaveIfUnchangedAsync(movieId, "<movie>v0</movie>", "<movie>v1</movie>"));

        Assert.Contains(message, ex.Message);
        Assert.Equal(changedMeanwhile ? "<movie>outside</movie>" : "<movie>v0</movie>", nfo.Content);
    }

    [Fact]
    public async Task DeletingTheMovie_DeletesItsHistory()
    {
        using var factory = new TestDbContextFactory();
        var movieId = SeedMovie(factory);
        var service = new NfoHistoryService(factory, new FakeNfo().Client, new DatabaseMaintenanceGate(), TimeProvider.System);
        await service.SaveIfUnchangedAsync(movieId, "<movie>v0</movie>", "<movie>v1</movie>");

        using (var db = factory.CreateDbContext())
        {
            db.Movies.Remove(db.Movies.Single(m => m.Id == movieId));
            db.SaveChanges();
        }

        Assert.Empty(await service.GetGenerationsAsync(movieId));
    }

    [Fact]
    public async Task Saving_DuringDatabaseMaintenance_IsRefusedBeforeTheFileIsOverwritten()
    {
        using var factory = new TestDbContextFactory();
        var movieId = SeedMovie(factory);
        var nfo = new FakeNfo();
        var gate = new DatabaseMaintenanceGate();
        var service = new NfoHistoryService(factory, nfo.Client, gate, TimeProvider.System);
        using var vacuum = await gate.EnterExclusiveAsync();

        await Assert.ThrowsAsync<DatabaseMaintenanceException>(() => service.SaveIfUnchangedAsync(movieId, "<movie>v0</movie>", "<movie>v1</movie>"));

        Assert.Equal("<movie>v0</movie>", nfo.Content);
    }
}
