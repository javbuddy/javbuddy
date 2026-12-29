using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Movies;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Javbuddy.Tests.Services.Actors;

/// <summary>An edit of an actor's names is saved first, and what the movies credit and link after it. A dropped
/// API request in between must not leave the movies with the old names.</summary>
public sealed class ActorEditCancellationTests
{
    [Theory]
    [InlineData("rename")]
    [InlineData("r18.dev name")]
    [InlineData("add alias")]
    [InlineData("remove alias")]
    [InlineData("create")]
    [InlineData("delete")]
    [InlineData("merge")]
    public async Task AnEditCancelledOnceTheActorIsSaved_StillUpdatesTheMovies(string edit)
    {
        var expected = await RunAsync(edit, cancel: false);

        Assert.Equal(expected, await RunAsync(edit, cancel: true));
    }

    private static async Task<List<string>> RunAsync(string edit, bool cancel)
    {
        using var closed = new CancellationTokenSource();
        var hook = new AfterNextSave();
        using var factory = new TestDbContextFactory(hook);
        var actor = new Actor { FirstName = "Yui", LastName = "Hatano", Aliases = { new ActorAlias { Name = "Old Alias" } } };
        var other = new Actor { FirstName = "Aika" };
        // Answers to the alias too, so a movie crediting it is linked to both until one of them loses it.
        await factory.AddRangeAsync(actor, other, new Actor { FirstName = "Old Alias" },
            new Movie { Code = "ABC-001", MetaActresses = "Hatano Yui, Old Alias" },
            new Movie { Code = "ABC-002", MetaActresses = "Old Alias" },
            new Movie { Code = "ABC-003", MetaActresses = "New Name" },
            new Movie { Code = "ABC-004", MetaActresses = "Aika" });
        await using (var db = await factory.CreateDbContextAsync())
        {
            await MovieActorAssociation.SynchronizeAllAsync(db);
        }
        var before = await SnapshotAsync(factory);
        var actors = TestServices.ActorService(factory);
        if (cancel) hook.Run = closed.Cancel;

        try
        {
            var result = edit switch
            {
                "rename" => await actors.UpdateAsync(new ActorUpdateModel { Id = actor.Id, FirstName = "Name", LastName = "New" }, closed.Token),
                "r18.dev name" => await actors.SetR18DevNameAsync(actor.Id, "New Name", closed.Token),
                "add alias" => await actors.AddAliasAsync(actor.Id, "New Name", closed.Token),
                "remove alias" => await actors.RemoveAliasAsync(actor.Id, actor.Aliases.Single().Id, closed.Token),
                "create" => await actors.CreateAsync("Name", "New", closed.Token),
                "merge" => await TestServices.ActorMergeService(factory).MergeAsync(actor.Id, other.Id, ct: closed.Token),
                _ => await DeleteAsync(),
            };
            Assert.True(result.Success, result.ErrorMessage);
        }
        catch (OperationCanceledException) when (cancel)
        {
        }

        Assert.Equal(cancel, closed.IsCancellationRequested);
        var after = await SnapshotAsync(factory);
        Assert.NotEqual(before, after);
        return after;

        async Task<ActorOperationResult> DeleteAsync()
        {
            await actors.DeleteAsync(actor.Id, closed.Token);
            return ActorOperationResult.Ok(actor);
        }
    }

    private static async Task<List<string>> SnapshotAsync(TestDbContextFactory factory)
    {
        await using var db = await factory.CreateDbContextAsync();
        var links = (await db.MovieActors.Select(l => new { l.MovieId, l.ActorId }).ToListAsync()).ToLookup(l => l.MovieId, l => l.ActorId);
        return [.. (await db.Movies.OrderBy(m => m.Id).Select(m => new { m.Id, m.MetaActresses, m.UnmatchedActorNames }).ToListAsync())
            .Select(m => $"{m.MetaActresses} | {m.UnmatchedActorNames} | {string.Join(",", links[m.Id].Order())}")];
    }

    private sealed class AfterNextSave : SaveChangesInterceptor
    {
        public Action? Run { get; set; }

        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            Run?.Invoke();
            Run = null;
            return ValueTask.FromResult(result);
        }
    }
}
