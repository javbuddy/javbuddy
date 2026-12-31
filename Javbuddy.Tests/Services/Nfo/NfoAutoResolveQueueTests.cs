using System.Collections.Concurrent;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Nfo;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace Javbuddy.Tests.Services.Nfo;

public sealed class NfoAutoResolveQueueTests : IDisposable
{
    /// <summary>Queued last in every test, and always resolved, so once it is done the others have had their turn.</summary>
    private const int Last = 99;

    private readonly INfoSyncService nfo = Substitute.For<INfoSyncService>();
    private readonly INfoSettingsService settings = Substitute.For<INfoSettingsService>();
    private readonly FakeTimeProvider time = new(DateTimeOffset.UtcNow);
    private readonly ConcurrentQueue<int> resolved = new();
    private readonly TaskCompletionSource lastResolved = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ListLogger<NfoAutoResolveQueue> logger = new();
    private readonly ServiceProvider services;
    private readonly NfoAutoResolveQueue queue;

    public NfoAutoResolveQueueTests()
    {
        nfo.ResolveOwnDriftAsync(Arg.Any<int>(), Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            var id = call.Arg<int>();
            if (id == 13) throw new IOException("the share went away");
            resolved.Enqueue(id);
            if (id == Last) lastResolved.TrySetResult();
            return id < 10 ? NfoAutoResolveResult.NotWritten : NfoAutoResolveResult.Written;
        });
        services = new ServiceCollection().AddSingleton(nfo).AddSingleton(settings).BuildServiceProvider();
        queue = new NfoAutoResolveQueue(services.GetRequiredService<IServiceScopeFactory>(), logger,
            new DatabaseMaintenanceGate(), TestServices.MovieChangeNotifier(), time);
    }

    public void Dispose()
    {
        queue.Dispose();
        services.Dispose();
    }

    private void Use(NfoAutoResolveMode mode) =>
        settings.GetEffectiveAsync(Arg.Any<CancellationToken>()).Returns(new NfoSettings { AutoResolveDrift = mode });

    [Theory]
    [InlineData(NfoAutoResolveMode.OnImport, true)]
    [InlineData(NfoAutoResolveMode.Always, false)]
    public async Task OnImport_IsOnlyAboutImports(NfoAutoResolveMode mode, bool onlyImported)
    {
        Use(mode);
        queue.Enqueue([Last]);
        time.Advance(NfoAutoResolveQueue.QuietTime);

        await queue.StartAsync(CancellationToken.None);
        await lastResolved.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await queue.StopAsync(CancellationToken.None);

        await nfo.Received(1).ResolveOwnDriftAsync(Last, onlyImported, Arg.Any<CancellationToken>());
        await nfo.DidNotReceive().ForgetImportsAsync(Arg.Any<IReadOnlyCollection<int>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Never_WritesNothing_AndSettlesTheImport()
    {
        Use(NfoAutoResolveMode.Never);
        var forgotten = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        nfo.ForgetImportsAsync(Arg.Is<IReadOnlyCollection<int>>(ids => ids.SequenceEqual(new[] { 1, 2, 3 })), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            forgotten.TrySetResult();
            return Task.CompletedTask;
        });
        // Together, not one by one.
        queue.Enqueue([1, 2, 3]);
        time.Advance(NfoAutoResolveQueue.QuietTime);

        await queue.StartAsync(CancellationToken.None);
        await forgotten.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await queue.StopAsync(CancellationToken.None);

        Assert.Empty(resolved);
    }

    [Fact]
    public async Task FilesThatCantBeWritten_AreReportedOnce()
    {
        Use(NfoAutoResolveMode.Always);
        queue.Enqueue([1, 2, 3, Last]);
        time.Advance(NfoAutoResolveQueue.QuietTime);

        await queue.StartAsync(CancellationToken.None);
        await lastResolved.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await queue.StopAsync(CancellationToken.None);

        Assert.Equal([1, 2, 3, Last], resolved);
        Assert.Single(logger.Entries, e => e.Level == LogLevel.Warning);
    }

    [Fact]
    public async Task AFailure_DoesNotStopTheNextMovie()
    {
        Use(NfoAutoResolveMode.Always);
        queue.Enqueue([13, Last]);
        time.Advance(NfoAutoResolveQueue.QuietTime);

        await queue.StartAsync(CancellationToken.None);
        await lastResolved.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await queue.StopAsync(CancellationToken.None);

        Assert.Equal([Last], resolved);
    }

    [Fact]
    public async Task ASeriesOfEdits_IsWrittenOnce_AfterTheLastOne()
    {
        Use(NfoAutoResolveMode.Always);
        var start = time.GetUtcNow();
        DateTimeOffset? writtenAt = null;
        nfo.When(n => n.ResolveOwnDriftAsync(Last, Arg.Any<bool>(), Arg.Any<CancellationToken>())).Do(_ => writtenAt = time.GetUtcNow());
        queue.Enqueue([Last]);
        time.Advance(NfoAutoResolveQueue.QuietTime - TimeSpan.FromSeconds(1));
        queue.Enqueue([Last]);
        await queue.StartAsync(CancellationToken.None);

        // The worker sets its timer on its own thread, so time goes on until it has.
        for (var i = 0; i < 500 && !lastResolved.Task.IsCompleted; i++)
        {
            time.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(10);
        }
        await queue.StopAsync(CancellationToken.None);

        Assert.Equal([Last], resolved);
        Assert.True(writtenAt >= start + NfoAutoResolveQueue.QuietTime * 2 - TimeSpan.FromSeconds(1), $"written at {writtenAt - start}");
    }
}
