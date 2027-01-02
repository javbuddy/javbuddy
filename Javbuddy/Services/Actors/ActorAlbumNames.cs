using Javbuddy.Services.Common;

namespace Javbuddy.Services.Actors;

public static class ActorAlbumNames
{
    /// <summary>Why a photo album can't be given this name, or null when it can: a line break or a control character. The
    /// name it already has (<paramref name="currentName"/>) is always fine.</summary>
    public static string? Refuse(string name, string? currentName = null) =>
        name != currentName && TypedText.RefuseCharacters(name) is { } problem ? $"An album's name {problem}" : null;
}
