using Javbuddy.Models;
using Javbuddy.Services.Scenes;
using Javbuddy.Tests.TestSupport;

namespace Javbuddy.Tests.Services.Scenes;

public class MovieClipServiceTests
{
    private static string Show(SceneItem i) => $"{i.Id} {i.DisplayTitle} {string.Join(",", i.EffectiveActors.Actors.Select(a => a.Name))}";

    private static string Show(HighlightItem i) => $"{i.Id} {i.DisplayTitle} {string.Join(",", i.EffectiveActors.Actors.Select(a => a.Name))}";

    private static string Show(ApexItem i) => $"{i.Id} {i.DisplayLabel} {string.Join(",", i.EffectiveActors.Actors.Select(a => a.Name))}";

    [Fact]
    public async Task GetClipsAsync_ReturnsWhatTheThreeServicesReturn()
    {
        using var factory = new TestDbContextFactory();
        var scenes = TestServices.MovieSceneService(factory);
        var highlights = TestServices.MovieHighlightService(factory);
        var apexes = TestServices.MovieApexService(factory);
        int movieId;
        await using (var db = await factory.CreateDbContextAsync())
        {
            var aika = new Actor { FirstName = "Aika" };
            var movie = new Movie { Code = "CLP-001", MediaDurationSeconds = 600 };
            db.AddRange(aika, movie);
            await db.SaveChangesAsync();
            db.MovieActors.Add(new MovieActor { MovieId = movie.Id, ActorId = aika.Id });
            await db.SaveChangesAsync();
            movieId = movie.Id;
        }
        await scenes.AddSceneAsync(movieId, 0, 100, "Intro");
        await highlights.AddHighlightAsync(movieId, 10, 20, null);
        await apexes.AddApexAsync(movieId, 15, []);
        var service = new MovieClipService(factory, scenes, highlights, apexes);

        var clips = await service.GetClipsAsync(movieId);

        // The items hold lists, so they are compared by what they show.
        Assert.Equal((await scenes.GetScenesAsync(movieId)).Select(Show), clips.Scenes.Select(Show));
        Assert.Equal((await highlights.GetHighlightsAsync(movieId)).Select(Show), clips.Highlights.Select(Show));
        Assert.Equal((await apexes.GetApexesAsync(movieId)).Select(Show), clips.Apexes.Select(Show));
        Assert.Equal("Aika", Assert.Single(clips.Highlights[0].EffectiveActors.Actors).Name);
        Assert.Single(clips.Scenes);
        Assert.Single(clips.Highlights);
        Assert.Single(clips.Apexes);
    }

    [Fact]
    public async Task GetClipsAsync_AMovieWithNoClips_IsEmptyNotMissing()
    {
        using var factory = new TestDbContextFactory();
        var service = new MovieClipService(factory, TestServices.MovieSceneService(factory), TestServices.MovieHighlightService(factory), TestServices.MovieApexService(factory));

        var clips = await service.GetClipsAsync(12345);

        Assert.Empty(clips.Scenes);
        Assert.Empty(clips.Highlights);
        Assert.Empty(clips.Apexes);
    }

    [Fact]
    public async Task GetClipsWithTagsAsync_ResolvesTheMovieTagsTheClipsInherit()
    {
        using var factory = new TestDbContextFactory();
        var scenes = TestServices.MovieSceneService(factory);
        var highlights = TestServices.MovieHighlightService(factory);
        var apexes = TestServices.MovieApexService(factory);
        int movieId;
        int tagId;
        await using (var db = await factory.CreateDbContextAsync())
        {
            var passed = new Tag { Name = "Outdoor" };
            var kept = new Tag { Name = "Solo" };
            var movie = new Movie { Code = "CLP-002", MediaDurationSeconds = 600 };
            db.AddRange(passed, kept, movie);
            await db.SaveChangesAsync();
            db.MovieTags.Add(new MovieTag { MovieId = movie.Id, TagId = passed.Id, PropagatesDown = true });
            db.MovieTags.Add(new MovieTag { MovieId = movie.Id, TagId = kept.Id });
            await db.SaveChangesAsync();
            (movieId, tagId) = (movie.Id, passed.Id);
        }
        await scenes.AddSceneAsync(movieId, 0, 100, null);
        await apexes.AddApexAsync(movieId, 15, []);
        var service = new MovieClipService(factory, scenes, highlights, apexes);

        var clips = await service.GetClipsWithTagsAsync(movieId);

        var scene = Assert.Single(clips.Clips.Scenes);
        Assert.Equal([tagId], clips.SceneTags[scene.Id].Inherited.Select(t => t.TagId));
        Assert.Equal([tagId], clips.ApexTags[Assert.Single(clips.Clips.Apexes).Id].Inherited.Select(t => t.TagId));
        Assert.Empty(clips.SceneTags[scene.Id].Own);
    }

    [Fact]
    public async Task GetClipsWithTagsAsync_AMovieThatDoesNotExist_IsEmpty()
    {
        using var factory = new TestDbContextFactory();
        var service = new MovieClipService(factory, TestServices.MovieSceneService(factory), TestServices.MovieHighlightService(factory), TestServices.MovieApexService(factory));

        var clips = await service.GetClipsWithTagsAsync(12345);

        Assert.Empty(clips.Clips.Scenes);
        Assert.Empty(clips.SceneTags);
    }
}
