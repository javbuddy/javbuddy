using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Nfo;
using Javbuddy.Services.Scenes;
using Javbuddy.Services.Tags;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using NSubstitute;

namespace Javbuddy.Tests.Services.Tags;

/// <summary>What happens around the saves of an edit of a tag: the tag and its links are saved first, then the genre text of
/// its movies, a chunk at a time, all under one hold of the tag catalog lock. Hooks run other work at a given save, so
/// nothing here depends on timing.</summary>
[Collection(TagCatalogIsolatedCollection.Name)]
[Trait(SerialTests.Trait, SerialTests.Value)]
public sealed class TagEditInterleavingTests
{
    // Two chunks of the genre text rewrite: 250 and 2. The edit's first save is the tag's own, then comes one per chunk.
    private const int MovieCount = 252;

    private static readonly Dictionary<string, Func<Library, CancellationToken, Task>> Edits = new()
    {
        ["rename"] = (l, ct) => l.Tags.RenameAsync(l.Drama, "Romance", ct),
        ["rename a parent"] = (l, ct) => l.Tags.RenameAsync(l.Play, "Games", ct),
        ["nest"] = (l, ct) => l.Tags.SetParentAsync(l.Drama, l.Play, ct),
        ["merge"] = (l, ct) => l.Tags.MergeAsync(l.Drama, l.Comedy, ct: ct),
        ["merge a parent"] = (l, ct) => l.Tags.MergeAsync(l.Play, l.Comedy, ct: ct),
        ["merge many"] = (l, ct) => l.Tags.MergeManyAsync([l.Drama, l.Solo], l.Comedy, ct: ct),
        ["merge many parents"] = (l, ct) => l.Tags.MergeManyAsync([l.Drama, l.Play], l.Comedy, ct: ct),
        ["delete"] = (l, ct) => l.Tags.DeleteAsync(l.Drama, ct),
        ["ignore"] = (l, ct) => l.Tags.IgnoreAsync(l.Drama, ct),
        ["ignore many"] = (l, ct) => l.Tags.IgnoreManyAsync([l.Drama, l.Solo], ct),
        ["make it an actor tag"] = (l, ct) => TestServices.ActorTagService(l.Factory, driftChecks: l.DriftChecks).SetIsActorTagAsync(l.Drama, true, ct),
        ["tag a movie"] = (l, ct) => l.Tags.AddTagToMovieAsync(l.MovieIds[0], l.Comedy, ct),
        ["untag a movie"] = (l, ct) => l.Tags.RemoveTagFromMovieAsync(l.MovieIds[0], l.Drama, ct),
        ["untag a movie and its clips"] = (l, ct) => l.Tags.RemoveTagFromMovieAndClipsAsync(l.MovieIds[0], l.Drama, ct),
        ["roll up a clip's tag"] = async (l, ct) =>
        {
            await l.SaveAsync(db => db.Scenes.Add(new Scene { MovieId = l.MovieIds[0], StartSeconds = 0, SceneTags = { new SceneTag { TagId = l.Comedy } } }));
            await new ClipTagSyncService(l.Factory, Substitute.For<INfoSyncService>()).RefreshAsync(l.MovieIds[0], ct);
        },
    };

    public static TheoryData<string> EditNames => [.. Edits.Keys];

    /// <summary>A dropped API or MCP request cancels the edit's token. Once the tag is saved the genre text has to
    /// follow: the library pass goes by the text, so an old name left there would bring the old tag back.</summary>
    [Theory]
    [MemberData(nameof(EditNames))]
    public async Task AnEditCancelledOnceItsTagIsSaved_StillUpdatesTheGenreText(string name)
    {
        using var expected = await Library.SeedAsync(3);
        await Edits[name](expected, CancellationToken.None);
        using var library = await Library.SeedAsync(3);
        using var closed = new CancellationTokenSource();
        // The roll-up's own save comes after the clip's.
        library.Hooks.AfterAnySave(db => db.ChangeTracker.Entries<SceneTag>().Any() ? null : closed.Cancel);

        try
        {
            await Edits[name](library, closed.Token);
        }
        catch (OperationCanceledException)
        {
            // Fine once everything is saved: nobody waits for the answer any more.
        }

        Assert.True(closed.IsCancellationRequested);
        await library.AssertTextMatchesLinksAsync();
        Assert.Equal(await expected.TextsAsync(), await library.TextsAsync());
    }

    /// <summary>Creating a tag deletes the ignore entry for its name, which fails when somebody else deleted it since it was
    /// read. So a change of the list waits for the create.</summary>
    [Fact]
    public async Task AChangeOfTheIgnoreList_WaitsForTheCatalogLock()
    {
        using var factory = new TestDbContextFactory();
        var ignored = new IgnoredTag { Value = "Sample", MatchMode = TagMatchMode.CaseInsensitive };
        await factory.AddAsync(ignored);
        var rules = TestServices.TagRuleService(factory);
        Task removing, adding;
        using (await TagNormalization.LockCatalogAsync(default))
        {
            removing = rules.RemoveIgnoredTagAsync(ignored.Id);
            adding = rules.AddIgnoredTagAsync("Trailer", TagMatchMode.CaseInsensitive);
            Assert.False(removing.IsCompleted);
            Assert.False(adding.IsCompleted);
        }

        await Task.WhenAll(removing, adding);

        Assert.Equal(["Trailer"], (await rules.GetIgnoredTagsAsync()).Select(i => i.Value));
    }

    /// <summary>A merge moves the rules of the merged tags to its target, which fails when somebody else deleted one since it
    /// was read. So deleting a rule waits for the merge.</summary>
    [Fact]
    public async Task DeletingARule_WaitsForTheCatalogLock()
    {
        using var factory = new TestDbContextFactory();
        var rule = await factory.AddAsync(new TagReplacementRule { SourceValue = "Sample", TargetTag = new Tag { Name = "Target" } });
        var rules = TestServices.TagRuleService(factory);
        Task<TagRuleRow?> deleting;
        using (await TagNormalization.LockCatalogAsync(default))
        {
            deleting = rules.DeleteReplacementRuleAsync(rule.Id);
            Assert.False(deleting.IsCompleted);
        }

        Assert.Equal("Sample", (await deleting)?.Value);
        Assert.Empty(await rules.GetReplacementRulesAsync());
    }

    [Fact]
    public async Task ARename_SavesAChunkAtATime_AndOtherWritersGetInBetween()
    {
        using var library = await Library.SeedAsync(MovieCount);
        List<string?>? halfway = null;
        library.Hooks.After[2] = async () =>
        {
            halfway = await library.TextsAsync();
            await library.SaveAsync(db =>
            {
                db.Movies.Single(m => m.Id == library.MovieIds[0]).MetaTitle = "Finished";
                db.Movies.Single(m => m.Id == library.MovieIds[250]).MetaTitle = "Next";
                db.Movies.Remove(db.Movies.Single(m => m.Id == library.MovieIds[251]));
            });
        };

        await library.RenameAsync("Romance");

        Assert.Equal(250, halfway!.Count(t => t == "Play##Solo, Romance"));
        Assert.Equal(2, halfway!.Count(t => t == "Drama, Play##Solo"));
        var texts = await library.TextsAsync();
        Assert.Equal(MovieCount - 1, texts.Count);
        Assert.All(texts, t => Assert.Equal("Play##Solo, Romance", t));
        Assert.Equal(["Finished", "Next"], await library.ReadAsync(db => db.Movies.Where(m => m.MetaTitle != null).OrderBy(m => m.Id).Select(m => m.MetaTitle!)));
        // Each movie was edited, so a rescan working from the old text starts over.
        Assert.All(await library.ReadAsync(db => db.Movies.Select(m => m.Version)), v => Assert.True(v > 0));
        library.DriftChecks.Received(1).Enqueue(Arg.Is<IReadOnlyCollection<int>>(ids => ids.Count == MovieCount));
    }

    /// <summary>Between a chunk's reads and its save, one movie of it is changed or deleted.</summary>
    [Theory]
    [InlineData("title")]
    [InlineData("genres")]
    [InlineData("delete")]
    public async Task AConflictOnOneMovie_LeavesTheOthersOfItsChunkAlone(string change)
    {
        using var library = await Library.SeedAsync(MovieCount);
        var id = library.MovieIds[100];
        library.Hooks.Before[2] = () => library.SaveAsync(db =>
        {
            var movie = db.Movies.Single(m => m.Id == id);
            if (change == "title") movie.MetaTitle = "Mine";
            else if (change == "genres") movie.MetaGenres = "Something else";
            else db.Movies.Remove(movie);
        });

        await library.RenameAsync("Romance");

        Assert.True(library.Hooks.AllRan);
        var texts = await library.TextsAsync();
        Assert.Equal(change == "delete" ? MovieCount - 1 : MovieCount, texts.Count);
        Assert.All(texts, t => Assert.Equal("Play##Solo, Romance", t));
        if (change == "title") Assert.Equal("Mine", await library.ReadOneAsync(db => db.Movies.Where(m => m.Id == id).Select(m => m.MetaTitle)));
    }

    /// <summary>A second tag edit, an import and the library pass all need the catalog lock, so they wait for the last chunk,
    /// not just for the tag's own save.</summary>
    [Theory]
    [InlineData("merge into it")]
    [InlineData("rename it again")]
    [InlineData("delete it")]
    [InlineData("apply rules")]
    [InlineData("rescan a later movie")]
    [InlineData("untag a later movie")]
    public async Task WhatStartsHalfwayThroughARename_ComesAfterIt(string other)
    {
        Task RunAsync(Library l) => other switch
        {
            "merge into it" => l.Tags.MergeAsync(l.Comedy, l.Drama),
            "rename it again" => l.Tags.RenameAsync(l.Drama, "Tragedy"),
            "delete it" => l.Tags.DeleteAsync(l.Drama),
            "apply rules" => l.ApplyRulesAsync(),
            "untag a later movie" => l.Tags.RemoveTagFromMovieAsync(l.MovieIds[251], l.Drama),
            _ => l.RescanAsync(l.MovieIds[251]),
        };
        using var expected = await Library.SeedAsync(MovieCount);
        await expected.RenameAsync("Romance");
        await RunAsync(expected);

        using var library = await Library.SeedAsync(MovieCount);
        Task? second = null;
        var endedInBetween = false;
        library.Hooks.After[2] = () =>
        {
            // Started, not awaited: it needs the lock this rename holds.
            second = RunAsync(library);
            return Task.CompletedTask;
        };
        library.Hooks.After[3] = () =>
        {
            endedInBetween = second!.IsCompleted;
            return Task.CompletedTask;
        };
        await library.RenameAsync("Romance");
        await second!;

        Assert.True(library.Hooks.AllRan);
        Assert.False(endedInBetween);
        await library.AssertTextMatchesLinksAsync();
        Assert.Equal(await expected.TextsAsync(), await library.TextsAsync());
        Assert.Equal(await expected.TagNamesAsync(), await library.TagNamesAsync());
    }

    /// <summary>A bulk edit lets go of the lock after every 50 movies, so another tag edit can come in between.</summary>
    [Fact]
    public async Task ATagDeletedHalfwayThroughABulkEdit_IsReportedForTheRest_AndLeavesNoNameBehind()
    {
        using var library = await Library.SeedAsync(60);
        Task? deleting = null;
        library.Hooks.After[1] = () =>
        {
            deleting = library.Tags.DeleteAsync(library.Comedy);
            return Task.CompletedTask;
        };

        var results = await library.Tags.EditMovieTagsAsync(library.MovieIds, [library.Comedy], [library.Drama]);
        await deleting!;

        Assert.All(library.MovieIds.Take(50), id => AssertEdit([library.Comedy], null, results[id]));
        // Each part that still can be applied is.
        Assert.All(library.MovieIds.Skip(50), id => AssertEdit([], "Tag not found.", results[id]));
        void AssertEdit(int[] added, string? error, MovieTagsEditResult result)
        {
            Assert.Equal((true, error), (result.Changed, result.ErrorMessage));
            Assert.Equal(added, result.AddedTagIds);
            Assert.Equal([library.Drama], result.RemovedTagIds);
        }
        Assert.All(await library.TextsAsync(), t => Assert.Equal("Play##Solo", t));
        await library.AssertTextMatchesLinksAsync();
    }

    [Fact]
    public async Task ABulkEditCancelledHalfway_LeavesEachMovieDoneOrUntouched()
    {
        using var library = await Library.SeedAsync(60);
        using var closed = new CancellationTokenSource();
        library.Hooks.After[1] = () =>
        {
            closed.Cancel();
            return Task.CompletedTask;
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => library.Tags.EditMovieTagsAsync(library.MovieIds, [library.Comedy], [library.Drama], closed.Token));

        var texts = await library.TextsAsync();
        Assert.All(texts.Take(50), t => Assert.Equal("Comedy, Play##Solo", t));
        Assert.All(texts.Skip(50), t => Assert.Equal("Drama, Play##Solo", t));
        await library.AssertTextMatchesLinksAsync();
        library.DriftChecks.Received(1).Enqueue(Arg.Is<IReadOnlyCollection<int>>(ids => ids.Count == 50));
    }

    /// <summary>As when the database fails for good, or the process is killed, halfway: the chunks done stay done, and
    /// saving the same name again finishes the rest.</summary>
    [Fact]
    public async Task ARenameThatFailsHalfway_ReleasesTheLock_AndIsFinishedByRunningItAgain()
    {
        using var library = await Library.SeedAsync(MovieCount);
        library.Hooks.Before[3] = () => throw new InvalidOperationException("boom");

        await Assert.ThrowsAsync<InvalidOperationException>(() => library.RenameAsync("Romance"));

        Assert.Equal(250, (await library.TextsAsync()).Count(t => t == "Play##Solo, Romance"));
        await library.RenameAsync("Romance").WaitAsync(TimeSpan.FromSeconds(30));
        await library.AssertTextMatchesLinksAsync();
    }

    /// <summary>Movies that have "Drama" and "Play##Solo", none "Comedy".</summary>
    private sealed class Library : IDisposable
    {
        public SaveHooks Hooks { get; } = new();
        public TestDbContextFactory Factory { get; }
        public INfoDriftCheckQueue DriftChecks { get; } = Substitute.For<INfoDriftCheckQueue>();
        public TagService Tags => TestServices.TagService(Factory, Substitute.For<INfoSyncService>(), DriftChecks);
        public int Drama { get; private set; }
        public int Comedy { get; private set; }
        public int Play { get; private set; }
        public int Solo { get; private set; }
        public List<int> MovieIds { get; private set; } = [];

        private Library() => Factory = TestDbContextFactory.WithConnectionPerContext(Hooks);

        public static async Task<Library> SeedAsync(int movies)
        {
            var library = new Library();
            await using var db = await library.Factory.CreateDbContextAsync();
            var (drama, comedy, play) = (new Tag { Name = "Drama" }, new Tag { Name = "Comedy" }, new Tag { Name = "Play" });
            var solo = new Tag { Name = "Solo", ParentTag = play };
            db.Tags.AddRange(drama, comedy, play, solo);
            var rows = Enumerable.Range(1, movies).Select(i => new Movie
            {
                Code = $"MOV-{i:0000}",
                MetaGenres = "Drama, Play##Solo",
                MovieTags = { new MovieTag { Tag = drama }, new MovieTag { Tag = solo } },
            }).ToList();
            db.Movies.AddRange(rows);
            await db.SaveChangesAsync();
            (library.Drama, library.Comedy, library.Play, library.Solo) = (drama.Id, comedy.Id, play.Id, solo.Id);
            library.MovieIds = [.. rows.Select(m => m.Id).Order()];
            library.Hooks.Start();
            return library;
        }

        public async Task RenameAsync(string name)
        {
            var result = await Tags.RenameAsync(Drama, name);
            Assert.True(result.Success, result.ErrorMessage);
        }

        public async Task ApplyRulesAsync()
        {
            await using var db = await Factory.CreateDbContextAsync();
            await TagNormalization.ApplyToLibraryAsync(db);
        }

        /// <summary>As a rescan does: the movie is read before the lock, and its genres come from what's stored.</summary>
        public Task RescanAsync(int movieId) => MovieConcurrency.RetryAsync(async () =>
        {
            await using var db = await Factory.CreateDbContextAsync();
            // Synchronous, so it has the movie from before the rename got to it.
            var movie = db.Movies.Single(m => m.Id == movieId);
            await TagNormalization.ApplyToMovieAsync(db, movie);
        });

        public async Task SaveAsync(Action<AppDbContext> edit)
        {
            await using var db = await Factory.CreateDbContextAsync();
            edit(db);
            await db.SaveChangesAsync();
        }

        public async Task<List<T>> ReadAsync<T>(Func<AppDbContext, IQueryable<T>> query)
        {
            await using var db = await Factory.CreateDbContextAsync();
            return await query(db).ToListAsync();
        }

        public async Task<T> ReadOneAsync<T>(Func<AppDbContext, IQueryable<T>> query) => Assert.Single(await ReadAsync(query));

        public Task<List<string?>> TextsAsync() => ReadAsync(db => db.Movies.OrderBy(m => m.Id).Select(m => m.MetaGenres));

        public async Task<List<string>> TagNamesAsync() => [.. (await ReadAsync(db => db.Tags.Select(t => t.Name))).Order(StringComparer.Ordinal)];

        public async Task AssertTextMatchesLinksAsync()
        {
            var links = (await ReadAsync(db => db.MovieTags.Select(l => new { l.MovieId, l.Tag.Name, Parent = l.Tag.ParentTag!.Name })))
                .ToLookup(l => l.MovieId, l => l.Parent is null ? l.Name : $"{l.Parent}##{l.Name}");
            Assert.All(await ReadAsync(db => db.Movies.Select(m => new { m.Id, m.MetaGenres })), m =>
                Assert.Equal(string.Join(", ", links[m.Id].Order(StringComparer.OrdinalIgnoreCase)), m.MetaGenres ?? ""));
        }

        public void Dispose() => Factory.Dispose();
    }

    /// <summary>Runs something before or after the n-th save of the first context that saves once the hooks are started.</summary>
    private sealed class SaveHooks : SaveChangesInterceptor
    {
        private bool started;
        private DbContext? edit;
        private int saves;
        private Func<AppDbContext, Action?>? afterAny;

        public Dictionary<int, Func<Task>> Before { get; } = [];
        public Dictionary<int, Func<Task>> After { get; } = [];
        public bool AllRan => Before.Count == 0 && After.Count == 0;

        public void Start() => started = true;

        /// <summary>After every save, whichever context it is of, runs what <paramref name="hook"/> returns, if anything.</summary>
        public void AfterAnySave(Func<AppDbContext, Action?> hook) => afterAny = hook;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (started && (edit ??= eventData.Context) == eventData.Context && Before.Remove(++saves, out var run)) await run();
            return result;
        }

        public override async ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            if (started) afterAny?.Invoke((AppDbContext)eventData.Context!)?.Invoke();
            if (started && edit == eventData.Context && After.Remove(saves, out var run)) await run();
            return result;
        }
    }
}
