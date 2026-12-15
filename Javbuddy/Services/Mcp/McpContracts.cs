using Javbuddy.Services.Api;

namespace Javbuddy.Services.Mcp;

// The few results only the MCP tools have, each wrapping the REST contracts (Services/Api) rather than defining new
// shapes. A tool's structured content is always a JSON object, so a list comes wrapped in McpList.

/// <summary>A list result: <c>items</c>, in order.</summary>
public sealed record McpList<T>(IReadOnlyList<T> Items);

/// <summary>add_movie and add_discovery_candidate: the movie, and whether this call added it (false: the library
/// already tracked it, under <c>matchedCode</c>).</summary>
public sealed record McpMovieAdd(bool Added, string? MatchedCode, MovieDetail Movie);

/// <summary>dismiss_discovery_candidate: the candidate is dismissed (it already was, or is now).</summary>
public sealed record McpDiscoveryDismiss(int CandidateId, bool Dismissed);
