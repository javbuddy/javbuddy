using System.Text.Json.Serialization;
using Javbuddy.Services.MediaServer;

namespace Javbuddy.Services.Jellyfin;

// Mirrors Jellyfin's default (PascalCase) JSON API — unlike javinizer-go and
// Prowlarr, Jellyfin serializes as PascalCase by default (camelCase requires
// an explicit Accept header profile), so these DTOs use PascalCase names.

public sealed class JellyfinQueryResultDto
{
    [JsonPropertyName("Items")]
    public List<JellyfinItemDto>? Items { get; set; }
}

public sealed class JellyfinItemDto : MediaServerItemDto;

public sealed class JellyfinSystemInfoDto
{
    [JsonPropertyName("Id")]
    public string? Id { get; set; }

    [JsonPropertyName("Version")]
    public string? Version { get; set; }
}

public sealed class JellyfinTaskDto
{
    /// <summary>The same in every language, unlike the task's name.</summary>
    [JsonPropertyName("Key")]
    public string? Key { get; set; }

    /// <summary><c>Idle</c>, <c>Running</c> or <c>Cancelling</c>.</summary>
    [JsonPropertyName("State")]
    public string? State { get; set; }
}

public sealed class JellyfinPersonDto
{
    [JsonPropertyName("Id")]
    public string? Id { get; set; }

    [JsonPropertyName("Name")]
    public string? Name { get; set; }

    [JsonPropertyName("ServerId")]
    public string? ServerId { get; set; }
}
