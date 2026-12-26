using System.Text.Json.Serialization;
using Javbuddy.Services.Infrastructure;

namespace Javbuddy.Services.MediaServer;

public class MediaServerItemDto
{
    [JsonPropertyName("Id")]
    public string? Id { get; set; }

    [JsonPropertyName("ServerId")]
    public string? ServerId { get; set; }

    [JsonPropertyName("Name")]
    public string? Name { get; set; }

    /// <summary>Only returned when the lookup asks for it (<c>fields=</c>), as is <see cref="Path"/>.</summary>
    [JsonPropertyName("OriginalTitle")]
    public string? OriginalTitle { get; set; }

    /// <summary>The item's file path on the media server.</summary>
    [JsonPropertyName("Path")]
    public string? Path { get; set; }
}

public sealed record MediaServerLookupResult(bool Success, IReadOnlyList<MediaServerItemDto>? Items, string? ErrorMessage);
public sealed record MediaServerTestResult(bool Success, string Message, string? Version = null, string? ServerId = null)
    : ConnectionTestResult(Success, Message, Version);
