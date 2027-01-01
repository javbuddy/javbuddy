using Javbuddy.Models;

namespace Javbuddy.Services.Actors;

/// <summary>What a photo grid needs to know of an actor photo to lay it out and show its thumbnail.</summary>
public interface IActorPhotoTile
{
    int Id { get; }
    double AspectRatio { get; }
    ActorPhotoMediaKind MediaKind { get; }
}
