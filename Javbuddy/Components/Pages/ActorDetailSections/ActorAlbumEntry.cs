using Javbuddy.Services.Actors;

namespace Javbuddy.Components.Pages.ActorDetailSections;

/// <summary>Part of an actor's gallery: an album, the photos in none, or (the default) all of them.</summary>
public readonly record struct ActorAlbumSelection(int? AlbumId, bool Uncategorized);

/// <summary>One of those parts, as <see cref="ActorAlbumCovers"/> and <see cref="ActorAlbumMenu"/> show it.</summary>
/// <param name="Selection">What it stands for.</param>
/// <param name="Name">The album's name, "All photos" or "Uncategorized".</param>
/// <param name="PhotoCount">How many photos it has.</param>
/// <param name="CoverPhotoIds">The photos on its cover: the first ones it shows, three at most.</param>
public sealed record ActorAlbumEntry(ActorAlbumSelection Selection, string Name, int PhotoCount, IReadOnlyList<int> CoverPhotoIds)
{
    private const int MaxCoverPhotos = 3;

    /// <summary>All photos, Uncategorized (also while it's empty), then the albums.</summary>
    public static IReadOnlyList<ActorAlbumEntry> ListOf(ActorPhotoGalleryData gallery)
    {
        var byAlbum = gallery.Photos.ToLookup(photo => photo.AlbumId, photo => photo.Id);
        return
        [
            new(default, "All photos", gallery.Photos.Count, [.. gallery.Photos.Take(MaxCoverPhotos).Select(photo => photo.Id)]),
            new(new(null, true), "Uncategorized", byAlbum[null].Count(), [.. byAlbum[null].Take(MaxCoverPhotos)]),
            // The photos come newest first, and an album shows its oldest first.
            .. gallery.Albums.Select(album => new ActorAlbumEntry(new(album.Id, false), album.Name, album.PhotoCount,
                [.. byAlbum[album.Id].TakeLast(MaxCoverPhotos).Reverse()]))
        ];
    }
}
