namespace Javbuddy.Components.Shared;

/// <summary>How a <see cref="PosterCard"/> should load its image.</summary>
public enum PosterImageLoading
{
    /// <summary>Plain <c>&lt;img src&gt;</c> — fetches immediately, and decodes atomically with
    /// the card. For small grids where every rendered card is worth loading up front.</summary>
    Eager,

    /// <summary>Browser-native <c>loading="lazy"</c> with a real <c>src</c> — for the windowed grids, whose
    /// overscan renders cards a few viewports away: the browser fetches the posters closest to the viewport.</summary>
    NativeLazy,
}
