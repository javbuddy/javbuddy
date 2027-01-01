using Javbuddy.Services.Actors;

namespace Javbuddy.Components.Shared;

/// <summary>Photos <see cref="ActorPhotoGrid"/> shows together, under <paramref name="Heading"/> unless that is null.</summary>
public sealed record ActorPhotoGroup(string? Heading, IReadOnlyList<IActorPhotoTile> Photos)
{
    /// <summary>How many photos the group has, when <see cref="Photos"/> is only its first ones, until the rest is loaded.</summary>
    public int Count { get; init; } = Photos.Count;
}

/// <summary>The height of <see cref="ActorPhotoGrid"/>'s tiles; phones get smaller ones.</summary>
public enum ActorPhotoTileSize { Small, Medium, Large }
