using System.Text.Json;
using Javbuddy.Models;

namespace Javbuddy.Tests.TestSupport;

/// <summary>
/// For the records a page hands from its prerender to its interactive render through [PersistentState]
/// (docs/ui-guidelines.md, "Loading states"): Blazor serializes them as JSON, so an entity link that cycles back to
/// its parent without a [JsonIgnore] breaks the page.
/// </summary>
public static class HandoverJson
{
    /// <summary>
    /// Serializes the record and reads it back, the way [PersistentState] does between the two renders, and asserts
    /// nothing was lost: the copy serializes to the same JSON, so a member that's written but can't be read back (a
    /// get-only collection without Populate, a private setter) fails here without a test naming it.
    /// </summary>
    public static T RoundTrip<T>(T value)
    {
        var json = JsonSerializer.Serialize(value, JsonSerializerOptions.Web);
        var back = JsonSerializer.Deserialize<T>(json, JsonSerializerOptions.Web)!;
        Assert.Equal(json, JsonSerializer.Serialize(back, JsonSerializerOptions.Web));
        return back;
    }

    /// <summary>An actor with every link the database fills in, each pointing back to it, including a movie cast link.</summary>
    public static Actor LinkedActor()
    {
        var actor = new Actor { Id = 3, FirstName = "Yua", LastName = "Mikami", HeightCm = 159, IsFavorite = true };
        actor.Aliases.Add(new ActorAlias { Id = 1, ActorId = 3, Actor = actor, Name = "三上悠亜" });
        actor.CupSizePeriods.Add(new ActorCupSizePeriod { Id = 2, ActorId = 3, Actor = actor, EffectiveFrom = new DateTime(2020, 1, 1), CupSize = "F" });
        var movie = new Movie { Id = 5, Code = "SSIS-001", Status = MovieStatus.Got };
        var cast = new MovieActor { MovieId = 5, Movie = movie, ActorId = 3, Actor = actor };
        movie.MovieActors.Add(cast);
        actor.MovieActors.Add(cast);
        return actor;
    }

    /// <summary>Asserts the fields a handed-over actor needs survived the round trip.</summary>
    public static void AssertActorSurvived(Actor? back)
    {
        Assert.NotNull(back);
        Assert.Equal("Mikami Yua", back.DisplayName);
        Assert.Equal(159, back.HeightCm);
        Assert.True(back.IsFavorite);
        Assert.Equal("三上悠亜", Assert.Single(back.Aliases).Name);
        Assert.Equal("F", Assert.Single(back.CupSizePeriods).CupSize);
    }
}
