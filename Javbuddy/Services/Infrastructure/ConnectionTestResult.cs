namespace Javbuddy.Services.Infrastructure;

/// <summary>What an integration client's <c>TestConnectionAsync</c> found: the message to show, and the server's version
/// when it answered with one.</summary>
public record ConnectionTestResult(bool Success, string Message, string? Version = null);
