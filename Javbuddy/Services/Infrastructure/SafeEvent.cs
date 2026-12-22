namespace Javbuddy.Services.Infrastructure;

/// <summary>
/// Raises a plain <see cref="Action"/> event so every subscriber runs even if one throws, and the
/// publisher never sees a subscriber's exception. A bare <c>Changed?.Invoke()</c> stops at the first
/// throwing handler and rethrows into the caller, which for a background job (a scheduled task, the
/// torrent sync) can abort the job or, from a hosted service, stop the app. Same pattern as
/// <c>SceneMediaQueue.RaiseGenerated</c>.
/// </summary>
public static class SafeEvent
{
    /// <summary>Invokes each of <paramref name="handlers"/> in its own try/catch, logging a failure.</summary>
    /// <param name="handlers">The event's delegate; null when nothing is subscribed.</param>
    /// <param name="logger">Where a subscriber's failure is logged.</param>
    /// <param name="eventName">The event, for the log ("MovieChangeNotifier.Changed").</param>
    public static void Raise(Action? handlers, ILogger logger, string eventName)
    {
        if (handlers is null) return;
        foreach (var handler in handlers.GetInvocationList().Cast<Action>())
        {
            try
            {
                handler();
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "A {EventName} subscriber failed", eventName);
            }
        }
    }

    /// <summary>The <see cref="Action{T}"/> form of <see cref="Raise(Action?, ILogger, string)"/>: hands each subscriber
    /// <paramref name="argument"/>.</summary>
    public static void Raise<T>(Action<T>? handlers, T argument, ILogger logger, string eventName)
    {
        if (handlers is null) return;
        foreach (var handler in handlers.GetInvocationList().Cast<Action<T>>())
        {
            try
            {
                handler(argument);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "A {EventName} subscriber failed", eventName);
            }
        }
    }
}
