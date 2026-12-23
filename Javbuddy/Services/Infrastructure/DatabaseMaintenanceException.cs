namespace Javbuddy.Services.Infrastructure;

/// <summary>A save that couldn't get the database's write lock because the SQLite vacuum held it. The change was not saved, and
/// trying again once the vacuum is over works. Its message is written for the user: pages show it after what failed ("Could
/// not save the settings: …"), the API answers it as a 503 with <c>Retry-After</c>, an MCP tool as an error.</summary>
public sealed class DatabaseMaintenanceException(Exception? innerException = null) : Exception(UserMessage, innerException)
{
    public const string UserMessage = "Database maintenance is running, so changes can't be saved right now. Try again in a few minutes.";

    /// <summary>What the API suggests a client waits. How long a vacuum still takes isn't known.</summary>
    public static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(60);
}
