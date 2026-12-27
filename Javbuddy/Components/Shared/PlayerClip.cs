using System.Globalization;
using Javbuddy.Models;
using Javbuddy.Services.Playback;
using Javbuddy.Services.Scenes;

namespace Javbuddy.Components.Shared;

public enum PlayerClipKind
{
    Scene,
    Highlight,
    Apex,
}

/// <summary>A scene, highlight or apex the Scenes wall's ClipPlayerModal plays. A
/// scene without an effective end has no EndSeconds and plays to the end of the file.</summary>
public sealed record PlayerClip(
    PlayerClipKind Kind,
    int Id,
    int MovieId,
    string Code,
    string DisplayTitle,
    double StartSeconds,
    double? EndSeconds,
    string? JellyfinItemId,
    string? JellyfinServerId,
    double? DurationSeconds)
{
    public static PlayerClip FromScene(SceneWallCard card) =>
        new(PlayerClipKind.Scene, card.SceneId, card.MovieId, card.Code, card.DisplayTitle, card.StartSeconds, card.EffectiveEndSeconds,
            card.JellyfinItemId, card.JellyfinServerId, card.DurationSeconds);

    public static PlayerClip FromHighlight(HighlightWallCard card) =>
        new(PlayerClipKind.Highlight, card.HighlightId, card.MovieId, card.Code, card.DisplayTitle, card.StartSeconds, card.EndSeconds,
            card.JellyfinItemId, card.JellyfinServerId, card.DurationSeconds);

    public static PlayerClip FromPlaylist(PlayerClipKind kind, WallPlaylistClip clip) =>
        new(kind, clip.Id, clip.MovieId, clip.Code, clip.DisplayTitle, clip.StartSeconds, clip.EndSeconds,
            clip.JellyfinItemId, clip.JellyfinServerId, clip.DurationSeconds);

    /// <summary>The few seconds around an apex (or the merged range of a grouped apex), see ApexRanges.ClipFor.</summary>
    public static PlayerClip FromApex(ApexWallCard card)
    {
        var (start, end) = card is { StartSeconds: { } s, EndSeconds: { } e }
            ? (s, e)
            : ApexRanges.ClipFor(card.Seconds, card.Window, card.DurationSeconds);
        return new(PlayerClipKind.Apex, card.ApexId, card.MovieId, card.Code, card.DisplayTitle, start, end,
            card.JellyfinItemId, card.JellyfinServerId, card.DurationSeconds);
    }

    /// <summary>Movie Detail's deep link, which opens its player with the editor; an
    /// apex has none of its own, so its clip's start time (?t=) stands in.</summary>
    public string EditUrl => EditUrlFor(Kind, Id, Code, StartSeconds);

    public static string EditUrlFor(PlayerClipKind kind, int id, string code, double startSeconds) => kind switch
    {
        PlayerClipKind.Apex => $"/movies/{Uri.EscapeDataString(code)}?t={startSeconds.ToString("0.###", CultureInfo.InvariantCulture)}",
        PlayerClipKind.Highlight => $"/movies/{Uri.EscapeDataString(code)}?highlight={id}",
        _ => $"/movies/{Uri.EscapeDataString(code)}?scene={id}",
    };

    /// <summary>What playing it is recorded as.</summary>
    public PlaybackTarget PlaybackTarget => new(
        MovieId,
        Kind switch
        {
            PlayerClipKind.Apex => PlaybackKind.Apex,
            PlayerClipKind.Highlight => PlaybackKind.Highlight,
            _ => PlaybackKind.Scene,
        },
        Id,
        (EndSeconds ?? DurationSeconds) - StartSeconds is > 0 and var length ? length : null);
}
