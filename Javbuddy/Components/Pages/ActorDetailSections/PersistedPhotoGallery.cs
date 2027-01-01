using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Infrastructure;

namespace Javbuddy.Components.Pages.ActorDetailSections;

/// <summary>An actor's whole photo gallery, as the prerender hands it to the interactive render, which would otherwise show
/// an empty frame while it loads the photos again. One short number per photo and field, so that it compresses to one or
/// two bytes a photo. The upload times are left out: the list is newest first, which is all the gallery needs.</summary>
/// <param name="IdSteps">How much lower each photo's id is than the one before it (the first one's from 0).</param>
/// <param name="AlbumIndexes">Each photo's place in <paramref name="Albums"/>, or -1.</param>
/// <param name="Ratios">The aspect ratios times 10,000: the grid uses four decimals.</param>
/// <param name="Kinds">The media kind, doubled, plus one when there is an original.</param>
public sealed record PersistedPhotoGallery(
    int ActorId, List<ActorPhotoAlbumSummary> Albums, List<int> IdSteps, List<int> AlbumIndexes, List<int> Ratios, List<int> Kinds)
{
    /// <summary>What <see cref="ToBytes"/> may come to, enough for over 10,000 photos. It shares the circuit's 128 KB start
    /// message (Program.cs) with the page's header and the filmography's first window, and base64 encoding along the way
    /// more than doubles it.</summary>
    public const int BudgetBytes = 24 * 1024;

    private const double RatioScale = 10_000;

    public static PersistedPhotoGallery From(int actorId, ActorPhotoGalleryData gallery)
    {
        var albumIndexes = gallery.Albums.Select((album, index) => (album.Id, index)).ToDictionary(a => a.Id, a => a.index);
        var previousId = 0;
        var idSteps = new List<int>(gallery.Photos.Count);
        foreach (var photo in gallery.Photos)
        {
            idSteps.Add(previousId - photo.Id);
            previousId = photo.Id;
        }
        return new(
            actorId,
            [.. gallery.Albums],
            idSteps,
            [.. gallery.Photos.Select(photo => photo.AlbumId is { } id ? albumIndexes.GetValueOrDefault(id, -1) : -1)],
            [.. gallery.Photos.Select(photo => (int)Math.Round(photo.AspectRatio * RatioScale))],
            [.. gallery.Photos.Select(photo => (int)photo.MediaKind * 2 + (photo.HasOriginal ? 1 : 0))]);
    }

    public ActorPhotoGalleryData ToGallery()
    {
        var id = 0;
        var photos = new List<ActorPhotoSummary>(IdSteps.Count);
        for (var i = 0; i < IdSteps.Count; i++)
        {
            id -= IdSteps[i];
            photos.Add(new(id, AlbumIndexes[i] < 0 ? null : Albums[AlbumIndexes[i]].Id, default,
                Ratios[i] / RatioScale, Kinds[i] % 2 == 1, (ActorPhotoMediaKind)(Kinds[i] / 2)));
        }
        return new(Albums, photos);
    }

    /// <summary>Null when it is over <see cref="BudgetBytes"/>: the interactive render then loads the gallery again.</summary>
    public byte[]? ToBytes() => CompressedJson.ToBytes(this) is { Length: <= BudgetBytes } bytes ? bytes : null;
}
