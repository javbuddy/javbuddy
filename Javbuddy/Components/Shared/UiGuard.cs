using Microsoft.AspNetCore.Components;

namespace Javbuddy.Components.Shared;

/// <summary>
/// Keeps one failed call from ending a Blazor Server circuit or silently killing a background
/// refresh. An exception escaping an event handler or a lifecycle method is fatal to the circuit,
/// and one escaping a discarded task (<c>_ = InvokeAsync(...)</c>, <c>_ = PollAsync(...)</c>) goes
/// unobserved, so the refresh it drove stops for good. These helpers catch, log and report instead.
/// </summary>
public static class UiGuard
{
    /// <summary>
    /// Runs a user action (an event handler's body). A failure is logged and handed to
    /// <paramref name="setError"/> as <c>"{failureMessage}: {exception message}"</c> rather than
    /// thrown, so the page keeps working. <paramref name="setError"/> is called with null first, to
    /// clear the previous failure. A cancellation (the page was left) is not a failure, except an
    /// HTTP timeout, which is reported. A <see cref="NavigationException"/> (a <c>NavigateTo</c> while
    /// the page renders statically) is rethrown, since the framework turns it into the redirect.
    /// Otherwise never throws, so a busy flag set before the call can simply be reset after it.
    /// </summary>
    /// <returns>True when the action completed.</returns>
    public static async Task<bool> RunAsync(Func<Task> action, ILogger logger, Action<string?> setError, string failureMessage)
    {
        setError(null);
        try
        {
            await action();
            return true;
        }
        catch (OperationCanceledException ex) when (ex.InnerException is not TimeoutException)
        {
            return false;
        }
        catch (Exception ex) when (ex is not NavigationException)
        {
            logger.LogError(ex, "{FailureMessage}", failureMessage);
            setError($"{failureMessage}: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Marshals <paramref name="work"/> onto a component's render context from another thread (a
    /// change notifier's callback) without awaiting it, logging a failure instead of losing it as an
    /// unobserved task exception. The next notification simply tries again.
    /// </summary>
    /// <param name="invokeAsync">The component's <c>InvokeAsync</c>.</param>
    /// <param name="work">What to run on the render context, typically reload + StateHasChanged.</param>
    /// <param name="logger">Where a failure is logged.</param>
    /// <param name="description">What the work does, for the log ("Refreshing the queue").</param>
    public static void Dispatch(Func<Func<Task>, Task> invokeAsync, Func<Task> work, ILogger logger, string description) =>
        _ = DispatchAsync(invokeAsync, work, logger, description);

    /// <summary>The awaitable form of <see cref="Dispatch"/>; the returned task never faults.</summary>
    public static async Task DispatchAsync(Func<Func<Task>, Task> invokeAsync, Func<Task> work, ILogger logger, string description)
    {
        try
        {
            await invokeAsync(work);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "{Description} failed", description);
        }
    }

    /// <summary>
    /// Runs <paramref name="tick"/> every <paramref name="interval"/> (waiting first) until it returns
    /// false or <paramref name="cancellationToken"/> is cancelled. A tick that throws is logged and
    /// the loop carries on, so a transient failure (a locked database, an unreachable client) doesn't
    /// freeze the page's live view. Only the first of a run of consecutive failures is logged as a
    /// warning; the rest go to Debug, so a long outage doesn't flood the log every interval.
    /// </summary>
    /// <param name="interval">Wait before each tick.</param>
    /// <param name="tick">One poll. Returns false to stop the loop. Marshal onto the render context
    /// with the component's <c>InvokeAsync</c> before touching its state.</param>
    /// <param name="logger">Where a failed tick is logged.</param>
    /// <param name="description">What a tick does, for the log ("Polling task progress").</param>
    /// <param name="cancellationToken">Cancelled when the component is disposed.</param>
    /// <param name="timeProvider">Clock for the wait; <see cref="TimeProvider.System"/> by default.</param>
    public static async Task PollAsync(TimeSpan interval, Func<CancellationToken, Task<bool>> tick, ILogger logger,
        string description, CancellationToken cancellationToken, TimeProvider? timeProvider = null)
    {
        var time = timeProvider ?? TimeProvider.System;
        var failing = false;
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(interval, time, cancellationToken);
                bool keepGoing;
                try
                {
                    keepGoing = await tick(cancellationToken);
                    failing = false;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    logger.Log(failing ? LogLevel.Debug : LogLevel.Warning, ex, "{Description} failed; retrying", description);
                    failing = true;
                    keepGoing = true;
                }
                if (!keepGoing) return;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }
}
