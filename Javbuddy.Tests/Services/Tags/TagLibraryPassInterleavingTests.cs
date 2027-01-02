using System.Data.Common;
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

/// <summary>What the library pass (<see cref="TagNormalization.ApplyToLibraryAsync"/>) does with an edit made between two of
/// its chunks. The edit queues for the tag catalog lock while the first chunk holds it, so it always runs right after that
/// chunk: nothing here depends on timing. Each movie must then be as if the edit had come after the whole pass (the movies of
/// the first chunk) or before it (the others).</summary>
[Collection(TagCatalogIsolatedCollection.Name)]
[Trait(SerialTests.Trait, SerialTests.Value)]
public sealed class TagLibraryPassInterleavingTests
{
    private const int ChunkSize = 2;
    private const int MovieCount = 6;

    /// <summary>Every edit, with the movies the pass reports and the tags left afterwards.</summary>
    private static readonly Dictionary<string, (Func<Library, Task> Edit, int Reprocessed, string Tags)> Edits = new()
    {
        ["rename a tag"] = (l => Ok(l.Tags.RenameAsync(l.Tag("Drama"), "Romance")), 6, "Comedy, Fresh, New, Play, Romance, Solo"),
        ["rename a rule's target"] = (l => Ok(l.Tags.RenameAsync(l.Tag("New"), "Newer")), 6, "Comedy, Drama, Fresh, Newer, Play, Solo"),
        ["rename a rule's source"] = (l => Ok(l.Tags.RenameAsync(l.Tag("Old"), "Older")), 6, "Comedy, Drama, Fresh, New, Older, Play, Solo"),
        ["merge a tag"] = (l => Ok(l.Tags.MergeAsync(l.Tag("Drama"), l.Tag("Comedy"))), 6, "Comedy, Fresh, New, Play, Solo"),
        ["merge a tag, with a rule"] = (l => Ok(l.Tags.MergeAsync(l.Tag("Drama"), l.Tag("Comedy"), createReplacementRule: true)), 6, "Comedy, Fresh, New, Play, Solo"),
        ["merge many, with the rule's target"] = (l => Ok(l.Tags.MergeManyAsync([l.Tag("Drama"), l.Tag("New")], l.Tag("Comedy"))), 6, "Comedy, Fresh, Play, Solo"),
        ["delete a tag"] = (l => Ok(l.Tags.DeleteAsync(l.Tag("Drama"))), 6, "Comedy, Fresh, New, Play, Solo"),
        ["delete a rule's target"] = (l => Ok(l.Tags.DeleteAsync(l.Tag("New"))), 6, "Comedy, Drama, Fresh, Old, Play, Solo"),
        ["nest a tag"] = (l => Ok(l.Tags.SetParentAsync(l.Tag("Drama"), l.Tag("Play"))), 6, "Comedy, Drama, Fresh, New, Play, Solo"),
        ["move a subtag to the top"] = (l => Ok(l.Tags.SetParentAsync(l.Tag("Solo"), null)), 6, "Comedy, Drama, Fresh, New, Play, Solo"),
        ["make a tag an actor tag"] = (l => Ok(TestServices.ActorTagService(l.Factory).SetIsActorTagAsync(l.Tag("Drama"), true)), 6, "Comedy, Drama, Fresh, New, Play, Solo"),
        ["ignore a tag"] = (l => Ok(l.Tags.IgnoreAsync(l.Tag("Drama"))), 6, "Comedy, Fresh, New, Play, Solo"),
        ["ignore many"] = (l => l.Tags.IgnoreManyAsync([l.Tag("Drama"), l.Tag("Solo")]), 6, "Comedy, Fresh, New, Play"),
        ["add to the ignore list"] = (l => l.Rules.AddIgnoredTagAsync("Drama", TagMatchMode.CaseInsensitive), 6, "Comedy, Drama, Fresh, New, Play, Solo"),
        ["take off the ignore list"] = (l => l.Rules.RemoveIgnoredTagAsync(l.IgnoredId), 6, "Comedy, Drama, Fresh, Junk, New, Play, Solo"),
        ["delete a rule"] = (l => l.Rules.DeleteReplacementRuleAsync(l.RuleId), 6, "Comedy, Drama, Fresh, New, Old, Play, Solo"),
        // These don't take the lock, so they take it here.
        ["add a rule"] = (l => l.LockedAsync(() => l.Rules.AddReplacementRuleAsync("Drama", TagMatchMode.CaseInsensitive, l.Tag("Comedy"))), 6, "Comedy, Drama, Fresh, New, Play, Solo"),
        ["add a movie"] = (l => l.LockedAsync(() => l.SaveAsync(db => db.Movies.Add(new Movie { Code = "NEW-001", MetaGenres = "Drama, Old" }))), 7, "Comedy, Drama, Fresh, New, Play, Solo"),
        ["edit a finished movie's title"] = (l => l.LockedAsync(() => l.SaveAsync(db => db.Movies.Single(m => m.Code == "MOV-1").MetaTitle = "Mine")), 6, "Comedy, Drama, Fresh, New, Play, Solo"),
        ["edit a later movie's title"] = (l => l.LockedAsync(() => l.SaveAsync(db => db.Movies.Single(m => m.Code == "MOV-4").MetaTitle = "Mine")), 6, "Comedy, Drama, Fresh, New, Play, Solo"),
        // With pages by offset, this would make the pass skip a movie.
        ["delete a finished movie"] = (l => l.LockedAsync(() => l.DeleteMovieAsync("MOV-1")), 6, "Comedy, Drama, Fresh, New, Play, Solo"),
        ["delete the next movie"] = (l => l.LockedAsync(() => l.DeleteMovieAsync("MOV-3")), 5, "Comedy, Drama, Fresh, New, Play, Solo"),
        ["delete the last movie"] = (l => l.LockedAsync(() => l.DeleteMovieAsync("MOV-6")), 5, "Comedy, Drama, New, Play, Solo"),
        ["import a finished movie again"] = (l => l.ImportAsync("MOV-2", "Drama", "Imported"), 6, "Comedy, Drama, Fresh, Imported, New, Play, Solo"),
        ["import a later movie again"] = (l => l.ImportAsync("MOV-5", "Drama", "Imported"), 6, "Comedy, Drama, Fresh, Imported, New, Play, Solo"),
        ["tag a finished movie"] = (l => Ok(l.Tags.AddTagToMovieAsync(l.Movie(1), l.Tag("Comedy"))), 6, "Comedy, Drama, Fresh, New, Play, Solo"),
        ["tag a later movie"] = (l => Ok(l.Tags.AddTagToMovieAsync(l.Movie(5), l.Tag("Comedy"))), 6, "Comedy, Drama, Fresh, New, Play, Solo"),
        ["untag a finished movie"] = (l => l.Tags.RemoveTagFromMovieAsync(l.Movie(1), l.Tag("Drama")), 6, "Comedy, Drama, Fresh, New, Play, Solo"),
        ["untag a later movie"] = (l => l.Tags.RemoveTagFromMovieAsync(l.Movie(5), l.Tag("Drama")), 6, "Comedy, Drama, Fresh, New, Play, Solo"),
        ["untag a later movie and its clips"] = (l => l.Tags.RemoveTagFromMovieAndClipsAsync(l.Movie(5), l.Tag("Old")), 6, "Comedy, Drama, Fresh, New, Play, Solo"),
        ["stop a later movie's tag passing down"] = (l => l.Tags.SetMovieTagPropagatesDownAsync(l.Movie(5), l.Tag("Old"), false), 6, "Comedy, Drama, Fresh, New, Play, Solo"),
        ["stop a later scene's tag passing down"] = (l => new ClipTagInheritanceService(l.Factory).SetSceneTagPropagatesDownAsync(l.Scene(5), l.Tag("Old"), false), 6, "Comedy, Drama, Fresh, New, Play, Solo"),
        ["opt a later clip back in"] = (l => new ClipTagInheritanceService(l.Factory).SetExcludedAsync(ClipKind.Apex, l.Apex(5), l.Tag("Old"), false), 6, "Comedy, Drama, Fresh, New, Play, Solo"),
        ["roll up a later movie's new clip tag"] = (l => l.TagSceneAsync(5, "Comedy"), 6, "Comedy, Drama, Fresh, New, Play, Solo"),
    };

    public static TheoryData<string> EditNames => [.. Edits.Keys];

    [Theory]
    [MemberData(nameof(EditNames))]
    public async Task AnEditBetweenTwoChunks_IsAsIfItCameBeforeOrAfterThePass(string name)
    {
        var (edit, expectedCount, expectedTags) = Edits[name];
        using var before = await Library.SeedAsync();
        await edit(before);
        await before.ApplyAsync();
        using var after = await Library.SeedAsync();
        // The pass prunes "Old" and "Junk"; an edit of one of those can only come before it, or in between.
        await after.ApplyAsync(keepUnused: true);
        await edit(after);

        using var library = await Library.SeedAsync();
        Task? editing = null;
        library.OnChunk(1, () => editing = edit(library));
        var count = await library.ApplyAsync();
        await editing!;

        Assert.Equal(expectedCount, count);
        Assert.Equal(expectedTags, string.Join(", ", await library.TagNamesAsync()));
        var (edited, first, second) = (await library.SnapshotAsync(), await after.SnapshotAsync(), await before.SnapshotAsync());
        Assert.Equal(first.Where(m => IsInFirstChunk(m.Key)), edited.Where(m => IsInFirstChunk(m.Key)));
        Assert.Equal(second.Where(m => !IsInFirstChunk(m.Key)), edited.Where(m => !IsInFirstChunk(m.Key)));
        Assert.All(await library.ReadAsync(db => db.Movies.Select(m => m.ClipActorsStale)), Assert.True);
    }

    private static bool IsInFirstChunk(string code) => code is "MOV-1" or "MOV-2";

    [Fact]
    public async Task WhoeverWaits_GoesBeforeTheNextChunk_InTurn()
    {
        using var library = await Library.SeedAsync();
        var order = new List<string>();
        var waiting = new List<Task>();
        for (var chunk = 1; chunk <= 3; chunk++)
        {
            var number = chunk;
            library.OnChunk(number, () =>
            {
                order.Add($"chunk {number}");
                if (number == 1) waiting.AddRange(Enumerable.Range(1, 3).Select(i => library.LockedAsync(() => { order.Add($"edit {i}"); return Task.CompletedTask; })));
            });
        }

        await library.ApplyAsync();
        await Task.WhenAll(waiting);

        Assert.Equal(["chunk 1", "edit 1", "edit 2", "edit 3", "chunk 2", "chunk 3"], order);
    }

    [Fact]
    public async Task ASecondPass_StartedMeanwhile_ChangesNothingMore()
    {
        using var alone = await Library.SeedAsync();
        await alone.ApplyAsync();
        using var library = await Library.SeedAsync();
        Task<int>? second = null;
        library.OnChunk(1, () => second = library.ApplyAsync());

        Assert.Equal(MovieCount, await library.ApplyAsync());
        Assert.Equal(MovieCount, await second!);

        Assert.Equal(await alone.SnapshotAsync(), await library.SnapshotAsync());
        Assert.Equal(await alone.TagNamesAsync(), await library.TagNamesAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task APassStoppedHalfway_LeavesEachMovieDoneOrUntouched_AndTheNextOneFinishes(bool cancelled)
    {
        using var alone = await Library.SeedAsync();
        var untouched = await alone.SnapshotAsync();
        await alone.ApplyAsync();
        var done = await alone.SnapshotAsync();
        using var library = await Library.SeedAsync();
        using var stop = new CancellationTokenSource();
        // In the middle of the second chunk: its movies and scenes are saved by then, but not committed.
        library.OnChunkSaved(2, () =>
        {
            if (!cancelled) throw new InvalidOperationException("boom");
            stop.Cancel();
        });

        if (cancelled) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => library.ApplyAsync(stop.Token));
        else await Assert.ThrowsAsync<InvalidOperationException>(() => library.ApplyAsync());

        var stopped = await library.SnapshotAsync();
        Assert.Equal(done.Where(m => IsInFirstChunk(m.Key)), stopped.Where(m => IsInFirstChunk(m.Key)));
        Assert.Equal(untouched.Where(m => !IsInFirstChunk(m.Key)), stopped.Where(m => !IsInFirstChunk(m.Key)));
        // Nothing is pruned, and only the finished movies wait for the stored-actor refresh.
        Assert.Contains("Old", await library.TagNamesAsync());
        Assert.Equal(["MOV-1", "MOV-2"], await library.ReadAsync(db => db.Movies.Where(m => m.ClipActorsStale).OrderBy(m => m.Code).Select(m => m.Code)));

        // The lock is free again.
        Assert.Equal(MovieCount, await library.ApplyAsync().WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.Equal(done, await library.SnapshotAsync());
        Assert.Equal(await alone.TagNamesAsync(), await library.TagNamesAsync());
    }

    /// <summary>These save a movie's links first and its genre text second. The pass goes by the text, so if it could start
    /// in between it would undo them.</summary>
    [Theory]
    [InlineData("tag")]
    [InlineData("untag")]
    [InlineData("untag clip")]
    public async Task APassStartedInTheMiddleOfATagEdit_DoesNotUndoIt(string edit)
    {
        Task EditAsync(Library l) => edit switch
        {
            "tag" => Ok(l.Tags.AddTagToMovieAsync(l.Movie(1), l.Tag("Comedy"))),
            "untag" => l.Tags.RemoveTagFromMovieAsync(l.Movie(1), l.Tag("Drama")),
            _ => TestServices.MovieSceneService(l.Factory, clipTags: new ClipTagSyncService(l.Factory, Substitute.For<INfoSyncService>())).RemoveSceneTagAsync(l.Scene(1), l.Tag("Comedy")),
        };
        using var before = await Library.SeedAsync();
        using var library = await Library.SeedAsync();
        if (edit == "untag clip")
        {
            foreach (var l in new[] { before, library })
            {
                await l.TagSceneAsync(1, "Comedy");
                await l.SaveAsync(db => db.Movies.Single(m => m.Code == "MOV-1").MetaGenres += ", Comedy");
            }
        }
        await EditAsync(before);
        await before.ApplyAsync();
        Task<int>? pass = null;
        library.AfterLinksSaved(() => pass = library.ApplyAsync());

        await EditAsync(library);

        Assert.Equal(MovieCount, await pass!);
        Assert.Equal(await before.SnapshotAsync(), await library.SnapshotAsync());
    }

    [Fact]
    public async Task ASupersededTag_PutOnAClipAfterItsChunk_IsNotPruned()
    {
        using var library = await Library.SeedAsync();
        Task? editing = null;
        // Only the highlight's own link: its roll-up to the movie is a save of its own, which may come later.
        library.OnChunk(3, () => editing = library.LockedAsync(() => library.SaveAsync(db =>
            db.MovieHighlights.Add(new MovieHighlight { MovieId = library.Movie(1), StartSeconds = 200, EndSeconds = 210, HighlightTags = { new HighlightTag { TagId = library.Tag("Old") } } }))));

        await library.ApplyAsync();
        await editing!;

        Assert.Equal(1, Assert.Single(await library.ReadAsync(db => db.HighlightTags.GroupBy(t => t.Tag.Name).Select(g => g.Count()))));
        Assert.Contains("Old", await library.TagNamesAsync());
    }

    /// <summary>The genre text names a subtag with its parent, so it changes when the pass prunes that parent.</summary>
    [Fact]
    public async Task PruningATag_RewritesTheGenresOfMoviesWithItsSubtags()
    {
        using var library = await Library.SeedAsync();
        await library.SaveAsync(db => db.Movies.Add(new Movie
        {
            Code = "SUB-1",
            MetaGenres = "Old##Older",
            MovieTags = { new MovieTag { Tag = new Tag { Name = "Older", ParentTagId = library.Tag("Old") } } },
        }));

        await library.ApplyAsync();

        Assert.DoesNotContain("Old", await library.TagNamesAsync());
        Assert.Equal([null], await library.ReadAsync(db => db.Tags.Where(t => t.Name == "Older").Select(t => t.ParentTagId)));
        Assert.Equal(["Older"], await library.ReadAsync(db => db.Movies.Where(m => m.Code == "SUB-1").Select(m => m.MetaGenres)));
    }

    /// <summary>Pruning first moves the tag's subtags to the top level. A tag that stays after all must keep them.</summary>
    [Fact]
    public async Task APassThatFailsWhilePruning_LeavesTheSubtagsWhereTheyWere()
    {
        var pruning = new BeforePruning();
        using var library = await Library.SeedAsync(pruning);
        await library.SaveAsync(db => db.Tags.Add(new Tag { Name = "Older", ParentTagId = library.Tag("Old") }));
        pruning.Run = () => throw new InvalidOperationException("boom");

        await Assert.ThrowsAsync<InvalidOperationException>(() => library.ApplyAsync());

        Assert.Equal([library.Tag("Old")], await library.ReadAsync(db => db.Tags.Where(t => t.Name == "Older").Select(t => t.ParentTagId)));
    }

    /// <inheritdoc cref="APassThatFailsWhilePruning_LeavesTheSubtagsWhereTheyWere"/>
    [PostgresFact]
    public async Task ASupersededTag_PutOnAClipWhilePruning_KeepsItsSubtags()
    {
        var pruning = new BeforePruning();
        using var library = await Library.SeedAsync(pruning);
        await library.SaveAsync(db => db.Tags.Add(new Tag { Name = "Older", ParentTagId = library.Tag("Old") }));
        pruning.Run = () => library.SaveAsync(db =>
            db.MovieHighlights.Add(new MovieHighlight { MovieId = library.Movie(1), StartSeconds = 200, EndSeconds = 210, HighlightTags = { new HighlightTag { TagId = library.Tag("Old") } } }));

        await library.ApplyAsync();

        Assert.Null(pruning.Run);
        Assert.Equal([library.Tag("Old")], await library.ReadAsync(db => db.Tags.Where(t => t.Name == "Older").Select(t => t.ParentTagId)));
        Assert.DoesNotContain("Junk", await library.TagNamesAsync());
    }

    [Fact]
    public async Task AnActorTagInUse_OnTheIgnoreList_IsNotPruned()
    {
        using var library = await Library.SeedAsync();
        await library.SaveAsync(db =>
        {
            var actor = new Actor { FirstName = "Aika" };
            var blonde = new Tag { Name = "Blonde", IsActorTag = true };
            db.AddRange(actor, blonde, new Tag { Name = "Tall", IsActorTag = true });
            db.IgnoredTags.AddRange(new IgnoredTag { Value = "Blonde" }, new IgnoredTag { Value = "Tall" });
            db.MovieActors.Add(new MovieActor { MovieId = library.Movie(1), Actor = actor });
            db.SaveChanges();
            db.MovieActorTags.Add(new MovieActorTag { MovieId = library.Movie(1), ActorId = actor.Id, TagId = blonde.Id });
        });

        await library.ApplyAsync();

        Assert.Equal(["Blonde"], (await library.TagNamesAsync()).Intersect(["Blonde", "Tall"]));
    }

    [Fact]
    public async Task ACancelledPass_WakesTheActorRefresh_ForTheMoviesItDid()
    {
        using var library = await Library.SeedAsync();
        // One more chunk than a pass at its real size.
        await library.SaveAsync(db => db.Movies.AddRange(Enumerable.Range(0, 300).Select(i => new Movie { Code = $"PAD-{i}" })));
        using var stop = new CancellationTokenSource();
        library.OnChunk(2, stop.Cancel);
        var signal = new ClipActorRefreshSignal();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new TagRuleService(library.Factory, signal).ApplyReplacementRulesToLibraryAsync(stop.Token));

        await signal.WaitAsync(new CancellationTokenSource(TimeSpan.FromSeconds(10)).Token);
    }

    /// <summary>Saves that don't take the lock can land inside a chunk on Postgres, between its reads and its save. (On
    /// SQLite the chunk's transaction keeps them out.) The chunk then takes the movie as they left it.</summary>
    [PostgresTheory]
    [InlineData("title")]
    [InlineData("genres")]
    [InlineData("delete movie")]
    [InlineData("delete scene")]
    [InlineData("add scene tag")]
    [InlineData("remove scene tag")]
    public async Task AnEditInsideAChunk_IsKept(string edit)
    {
        Task EditAsync(Library l) => l.SaveAsync(db =>
        {
            var movie = db.Movies.Single(m => m.Code == "MOV-3");
            switch (edit)
            {
                case "title": movie.MetaTitle = "Mine"; break;
                case "genres": movie.MetaGenres = "Drama, Old, Comedy"; break;
                case "delete movie": db.Movies.Remove(movie); break;
                case "delete scene": db.Scenes.Remove(db.Scenes.Single(s => s.MovieId == movie.Id)); break;
                case "add scene tag": db.SceneTags.Add(new SceneTag { SceneId = l.Scene(3), TagId = l.Tag("New") }); break;
                default: db.SceneTags.Remove(db.SceneTags.Single(t => t.SceneId == l.Scene(3))); break;
            }
        });
        using var before = await Library.SeedAsync();
        await EditAsync(before);
        var expected = await before.ApplyAsync();

        using var library = await Library.SeedAsync();
        library.BeforeChunkSave(2, () => EditAsync(library));

        Assert.Equal(expected, await library.ApplyAsync());
        Assert.True(library.AllHooksRan);
        Assert.Equal(await before.SnapshotAsync(), await library.SnapshotAsync());
        Assert.Equal(await before.TagNamesAsync(), await library.TagNamesAsync());
    }

    private static async Task Ok(Task<TagOperationResult> edit)
    {
        var result = await edit;
        Assert.True(result.Success, result.ErrorMessage);
    }

    /// <summary>Five movies tagged "Drama", "Junk" (on the ignore list), "Old" (a rule makes it "New") and "Play##Solo". "Old" passes
    /// down from the movie, and is also on its scene, where an apex opted out of it. "MOV-6" only lists a genre that has no tag yet.</summary>
    private sealed class Library : IDisposable
    {
        private readonly PassHooks hooks = new();
        private Dictionary<string, int> tagIds = [];
        private readonly List<int> movieIds = [], sceneIds = [], apexIds = [];

        private Library(IInterceptor[] interceptors) => Factory = TestDbContextFactory.WithConnectionPerContext([hooks, hooks.Saves, .. interceptors]);

        public TestDbContextFactory Factory { get; }
        public TagService Tags => TestServices.TagService(Factory, Substitute.For<INfoSyncService>());
        public TagRuleService Rules => TestServices.TagRuleService(Factory);
        public bool AllHooksRan => hooks.AllRan;
        public int IgnoredId { get; private set; }
        public int RuleId { get; private set; }

        // As seeded, so an edit names a tag the same way before and after the pass.
        public int Tag(string name) => tagIds[name];
        public int Movie(int number) => movieIds[number - 1];
        public int Scene(int number) => sceneIds[number - 1];
        public int Apex(int number) => apexIds[number - 1];

        public static async Task<Library> SeedAsync(params IInterceptor[] interceptors)
        {
            var library = new Library(interceptors);
            await using var db = await library.Factory.CreateDbContextAsync();
            var tags = new[] { "Drama", "Junk", "Old", "New", "Comedy", "Play" }.ToDictionary(n => n, n => new Tag { Name = n });
            tags["Solo"] = new Tag { Name = "Solo", ParentTag = tags["Play"] };
            db.Tags.AddRange(tags.Values);
            await db.SaveChangesAsync();
            var rule = new TagReplacementRule { SourceValue = "Old", TargetTagId = tags["New"].Id };
            db.TagReplacementRules.Add(rule);
            var ignored = new IgnoredTag { Value = "Junk" };
            db.IgnoredTags.Add(ignored);
            for (var i = 1; i <= MovieCount; i++)
            {
                var movie = new Movie { Code = $"MOV-{i}", MediaDurationSeconds = 900, MetaGenres = i == MovieCount ? "Fresh" : "Drama, Junk, Old, Play##Solo" };
                if (i == MovieCount)
                {
                    db.Movies.Add(movie);
                    await db.SaveChangesAsync();
                    break;
                }
                foreach (var name in new[] { "Drama", "Junk", "Old", "Solo" })
                {
                    movie.MovieTags.Add(new MovieTag { TagId = tags[name].Id, PropagatesDown = name == "Old", FromClips = name == "Old" });
                }
                db.Movies.Add(movie);
                await db.SaveChangesAsync();
                var scene = new Scene { MovieId = movie.Id, StartSeconds = 0, SceneTags = { new SceneTag { TagId = tags["Old"].Id, PropagatesDown = true } } };
                var apex = new MovieApex { MovieId = movie.Id, Seconds = 20 };
                db.AddRange(scene, apex);
                await db.SaveChangesAsync();
                db.ApexTagExclusions.Add(new ApexTagExclusion { ApexId = apex.Id, MovieId = movie.Id, TagId = tags["Old"].Id });
                library.movieIds.Add(movie.Id);
                library.sceneIds.Add(scene.Id);
                library.apexIds.Add(apex.Id);
            }
            await db.SaveChangesAsync();
            await db.Movies.ExecuteUpdateAsync(s => s.SetProperty(m => m.ClipActorsStale, false));
            library.tagIds = tags.ToDictionary(t => t.Key, t => t.Value.Id);
            library.IgnoredId = ignored.Id;
            library.RuleId = rule.Id;
            return library;
        }

        public void OnChunk(int number, Action run) => hooks.Starting[number] = run;
        public void BeforeChunkSave(int number, Func<Task> run) => hooks.Saves.Saving[number] = run;
        public void OnChunkSaved(int number, Action run) => hooks.Saves.Saved[number] = run;

        public void AfterLinksSaved(Action run) => hooks.Saves.LinksSaved = run;

        /// <summary>Runs the pass, a few movies at a time. With <paramref name="keepUnused"/> the tags it prunes stay.</summary>
        public async Task<int> ApplyAsync(CancellationToken ct = default, bool keepUnused = false)
        {
            await using var db = await Factory.CreateDbContextAsync(ct);
            hooks.Pass ??= db;
            if (keepUnused) await SaveAsync(other => other.Movies.Add(new Movie { Code = "KEEP", MovieTags = { new MovieTag { TagId = Tag("Old") }, new MovieTag { TagId = Tag("Junk") } } }));
            var count = await TagNormalization.ApplyToLibraryAsync(db, ct, ChunkSize);
            if (keepUnused) await DeleteMovieAsync("KEEP");
            return count;
        }

        /// <summary>Queues for the catalog lock right away, as the tag services do, and runs the edit once it's held.</summary>
        public async Task LockedAsync(Func<Task> edit)
        {
            using var catalog = await TagNormalization.LockCatalogAsync(default);
            await edit();
        }

        public async Task SaveAsync(Action<AppDbContext> edit)
        {
            await using var db = await Factory.CreateDbContextAsync();
            edit(db);
            await db.SaveChangesAsync();
        }

        public Task DeleteMovieAsync(string code) => SaveAsync(db => db.Movies.Remove(db.Movies.Single(m => m.Code == code)));

        /// <summary>What a rescan does with a movie's .nfo.</summary>
        public Task ImportAsync(string code, params string[] genres) => MovieConcurrency.RetryAsync(async () =>
        {
            await using var db = await Factory.CreateDbContextAsync();
            // Read before the lock, so this may be the movie from before the pass got to it.
            var movie = db.Movies.Single(m => m.Code == code);
            movie.MetaGenres = string.Join(", ", genres);
            await TagNormalization.ApplyToMovieAsync(db, movie, genres);
        });

        /// <summary>The clip's tag is saved without the lock, and rolls up to its movie under it.</summary>
        public Task TagSceneAsync(int number, string tag) => LockedAsync(() => SaveAsync(db =>
        {
            db.SceneTags.Add(new SceneTag { SceneId = Scene(number), TagId = Tag(tag) });
            db.MovieTags.Add(new MovieTag { MovieId = Movie(number), TagId = Tag(tag), IsExplicit = false, FromClips = true });
        }));

        public async Task<List<T>> ReadAsync<T>(Func<AppDbContext, IQueryable<T>> query)
        {
            await using var db = await Factory.CreateDbContextAsync();
            return await query(db).ToListAsync();
        }

        public async Task<List<string>> TagNamesAsync() => [.. (await ReadAsync(db => db.Tags.Select(t => t.Name))).Order(StringComparer.Ordinal)];

        /// <summary>Everything about each movie the pass or an edit may change, by its code.</summary>
        public async Task<Dictionary<string, string>> SnapshotAsync()
        {
            await using var db = await Factory.CreateDbContextAsync();
            var links = (await db.MovieTags.Select(l => new { l.Movie.Code, Text = $"{l.Tag.Name} {l.IsExplicit} {l.FromClips} {l.PropagatesDown}" }).ToListAsync()).ToLookup(l => l.Code, l => l.Text);
            var scenes = (await db.SceneTags.Select(l => new { l.Scene.Movie.Code, Text = $"{l.Tag.Name} {l.PropagatesDown}" }).ToListAsync()).ToLookup(l => l.Code, l => l.Text);
            // An opt-out of a tag nothing uses goes with the tag when it's pruned, which is up to the end of the pass.
            var optOuts = (await db.ApexTagExclusions.Where(e => e.Tag.Name != "Old").Select(e => new { e.Apex.Movie.Code, e.Tag.Name }).ToListAsync()).ToLookup(e => e.Code, e => e.Name);
            static string Sorted(IEnumerable<string> items) => string.Join(", ", items.Order(StringComparer.Ordinal));
            return (await db.Movies.OrderBy(m => m.Code).Select(m => new { m.Code, m.MetaTitle, m.MetaGenres }).ToListAsync()).ToDictionary(m => m.Code,
                m => $"{m.MetaTitle} | {m.MetaGenres} | {Sorted(links[m.Code])} | {Sorted(scenes[m.Code])} | {Sorted(optOuts[m.Code])}");
        }

        public void Dispose() => Factory.Dispose();
    }

    /// <summary>Runs something once, right before the pass deletes the tags it prunes.</summary>
    private sealed class BeforePruning : DbCommandInterceptor
    {
        public Func<Task>? Run { get; set; }

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Run is { } run && command.CommandText.StartsWith("DELETE FROM \"Tags\"", StringComparison.Ordinal))
            {
                Run = null;
                await run();
            }
            return result;
        }
    }

    /// <summary>Runs something once when the pass opens the transaction of a given chunk. It holds the catalog lock then.</summary>
    private sealed class PassHooks : DbTransactionInterceptor
    {
        private int chunk;

        /// <summary>The context of the (first) pass. A pass run by the service makes its own, which is known by tracking
        /// nothing when it opens a transaction, unlike a plain save.</summary>
        public AppDbContext? Pass { get; set; }

        private bool IsPass(DbContext? context) => Pass is null ? context is not null && !context.ChangeTracker.Entries().Any() : context == Pass;

        public PassHooks() => Saves = new SaveHooks(this);

        public Dictionary<int, Action> Starting { get; } = [];
        public SaveHooks Saves { get; }
        public bool AllRan => Starting.Count == 0 && Saves.Saving.Count == 0 && Saves.Saved.Count == 0;

        public override ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(
            DbConnection connection, TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
        {
            // The pass opens one transaction per try at a chunk.
            if (IsPass(eventData.Context))
            {
                chunk++;
                if (Starting.Remove(chunk, out var run)) run();
            }
            return ValueTask.FromResult(result);
        }

        public sealed class SaveHooks(PassHooks pass) : SaveChangesInterceptor
        {
            public Dictionary<int, Func<Task>> Saving { get; } = [];
            public Dictionary<int, Action> Saved { get; } = [];
            public Action? LinksSaved { get; set; }
            private DbContext? savingLinks;

            public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
            {
                if (eventData.Context == pass.Pass && Saving.Remove(pass.chunk, out var run)) await run();
                if (LinksSaved is not null && eventData.Context!.ChangeTracker.Entries<MovieTag>().Any(e => e.State is EntityState.Added or EntityState.Deleted)) savingLinks = eventData.Context;
                return result;
            }

            public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
            {
                if (eventData.Context == pass.Pass && Saved.Remove(pass.chunk, out var run)) run();
                if (LinksSaved is { } linksSaved && eventData.Context == savingLinks)
                {
                    LinksSaved = null;
                    linksSaved();
                }
                return ValueTask.FromResult(result);
            }
        }
    }
}
