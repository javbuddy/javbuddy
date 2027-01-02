using Javbuddy.Services.Infrastructure;

namespace Javbuddy.Tests.Services.Infrastructure;

public class KeyedLockTests
{
    private readonly KeyedLock locks = new(StringComparer.OrdinalIgnoreCase);

    [Fact]
    public async Task TakeAsync_TheSameKey_TakesTurns_AndAnotherKeyDoesnt()
    {
        var first = await locks.TakeAsync("abc", CancellationToken.None);
        var second = locks.TakeAsync("ABC", CancellationToken.None);
        var other = locks.TakeAsync("def", CancellationToken.None);

        Assert.Equal((false, true), (second.IsCompleted, other.IsCompletedSuccessfully));
        Assert.Equal(2, locks.Count);

        first.Dispose();
        (await second.WaitAsync(TimeSpan.FromSeconds(30))).Dispose();
        (await other).Dispose();

        Assert.Equal(0, locks.Count);
    }

    [Fact]
    public async Task TakeAsync_CancelledWhileWaiting_KeepsTheHoldersTurnAndForgetsTheKeyAfterIt()
    {
        using var caller = new CancellationTokenSource();
        var first = await locks.TakeAsync("abc", CancellationToken.None);
        var dropped = locks.TakeAsync("abc", caller.Token);
        await caller.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => dropped);

        var next = locks.TakeAsync("abc", CancellationToken.None);

        Assert.Equal((false, 1), (next.IsCompleted, locks.Count));
        first.Dispose();
        (await next.WaitAsync(TimeSpan.FromSeconds(30))).Dispose();
        Assert.Equal(0, locks.Count);
    }

    [Fact]
    public async Task DisposingTwice_DoesntLetTwoIn()
    {
        var first = await locks.TakeAsync("abc", CancellationToken.None);
        var second = locks.TakeAsync("abc", CancellationToken.None);
        var third = locks.TakeAsync("abc", CancellationToken.None);

        first.Dispose();
        first.Dispose();
        using var held = await second.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.False(third.IsCompleted);
        held.Dispose();
        (await third.WaitAsync(TimeSpan.FromSeconds(30))).Dispose();
        Assert.Equal(0, locks.Count);
    }
}
