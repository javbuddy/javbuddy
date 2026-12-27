using Javbuddy.Models;

namespace Javbuddy.Services.Playback;

/// <summary>What a player plays: a movie, or one clip of it.</summary>
/// <param name="ClipId">The scene, highlight or apex; for grouped apexes, their leader.</param>
/// <param name="ClipSeconds">How long the clip is; null when that is unknown.</param>
public sealed record PlaybackTarget(int MovieId, PlaybackKind Kind = PlaybackKind.Movie, int? ClipId = null, double? ClipSeconds = null);
