namespace Javbuddy.Services.Infrastructure;

/// <summary>Application-owned execution for user-triggered work that must outlive the click
/// handler (and the page) that started it. Each job gets its own DI scope for exactly its own
/// lifetime, has its exceptions observed and logged here, and receives a token that fires on
/// application shutdown — <see cref="StopAsync"/> cancels it and waits (bounded by the host's
/// shutdown timeout) for in-flight jobs to finish. Callers pass a self-contained delegate over
/// immutable inputs, so a job never retains the component that queued it. A job holds shared access to the
/// <see cref="DatabaseMaintenanceGate"/> while it runs, so one queued during a database vacuum starts after it.</summary>
public sealed class BackgroundJobRunner(IServiceScopeFactory scopeFactory, ILogger<BackgroundJobRunner> logger, DatabaseMaintenanceGate? maintenanceGate = null) : IHostedService
{
    private readonly IServiceScopeFactory scopeFactory = scopeFactory;
    private readonly ILogger<BackgroundJobRunner> logger = logger;
    private readonly CancellationTokenSource stopping = new();
    private readonly Lock gate = new();
    private readonly HashSet<Task> running = [];

    /// <summary>Starts <paramref name="work"/> on the thread pool and returns immediately. The
    /// returned task completes when the job ends and never faults — failures are logged here —
    /// so fire-and-forget callers can safely discard it. Jobs queued after shutdown has begun
    /// are dropped.</summary>
    /// <param name="entersMaintenanceGate">False when <paramref name="work"/> enters the
    /// <see cref="DatabaseMaintenanceGate"/> itself (a scheduled task's run).</param>
    public Task Enqueue(string jobName, Func<IServiceProvider, CancellationToken, Task> work, bool entersMaintenanceGate = true)
    {
        ArgumentNullException.ThrowIfNull(work);

        lock (gate)
        {
            if (stopping.IsCancellationRequested)
            {
                logger.LogWarning("Background job {JobName} was not started because the application is shutting down.", jobName);
                return Task.CompletedTask;
            }

            var job = Task.Run(() => RunAsync(jobName, work, entersMaintenanceGate, stopping.Token));
            running.Add(job);
            _ = job.ContinueWith(Forget, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            return job;
        }
    }

    /// <summary>Runs <paramref name="work"/> as a job of this runner and hands back its outcome, for a
    /// tracker that keeps the job's own Task (result, exception or cancellation) for a page to await.
    /// The work gets the job's DI scope and a token that fires on either <paramref name="jobToken"/>
    /// (the user's Cancel) or application shutdown, so shutdown cancels it and waits for its cleanup.
    /// If the application is already shutting down the job never runs and the Task is cancelled.
    /// With no runner (unit tests constructing a tracker by hand) the work runs directly, with an
    /// empty service provider and only <paramref name="jobToken"/>.</summary>
    public static Task<T> RunTracked<T>(
        BackgroundJobRunner? runner,
        string jobName,
        CancellationToken jobToken,
        Func<IServiceProvider, CancellationToken, Task<T>> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (runner is null)
        {
            return work(EmptyServiceProvider.Instance, jobToken);
        }

        var outcome = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var queued = runner.Enqueue(jobName, async (services, stopping) =>
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(jobToken, stopping);
            try
            {
                outcome.TrySetResult(await work(services, linked.Token));
            }
            catch (OperationCanceledException ex)
            {
                outcome.TrySetCanceled(ex.CancellationToken);
            }
            catch (Exception ex)
            {
                outcome.TrySetException(ex);
            }
        });

        // Settled above before the job ends; this only fires for a job dropped at shutdown.
        _ = queued.ContinueWith(_ => outcome.TrySetCanceled(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        return outcome.Task;
    }

    private sealed class EmptyServiceProvider : IServiceProvider
    {
        public static EmptyServiceProvider Instance { get; } = new();

        public object? GetService(Type serviceType) => null;
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        Task[] inFlight;
        lock (gate)
        {
            stopping.Cancel();
            inFlight = [.. running];
        }

        try
        {
            await Task.WhenAll(inFlight).WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Shutdown timed out with {Count} background job(s) still running.", inFlight.Count(t => !t.IsCompleted));
        }
    }

    private async Task RunAsync(string jobName, Func<IServiceProvider, CancellationToken, Task> work, bool entersMaintenanceGate, CancellationToken ct)
    {
        try
        {
            using var access = entersMaintenanceGate && maintenanceGate is not null ? await maintenanceGate.EnterSharedAsync(ct) : null;
            await using var scope = scopeFactory.CreateAsyncScope();
            await work(scope.ServiceProvider, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            logger.LogInformation("Background job {JobName} was cancelled by application shutdown.", jobName);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Background job {JobName} failed.", jobName);
        }
    }

    private void Forget(Task job)
    {
        lock (gate)
        {
            running.Remove(job);
        }
    }
}
