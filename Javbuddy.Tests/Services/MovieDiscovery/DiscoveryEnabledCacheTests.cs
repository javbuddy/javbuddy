using Javbuddy.Services.MovieDiscovery;

namespace Javbuddy.Tests.Services.MovieDiscovery;

public class DiscoveryEnabledCacheTests
{
    [Fact]
    public async Task GetOrLoadAsync_LoadsOnce_UntilInvalidated()
    {
        var cache = new DiscoveryEnabledCache();
        var loads = 0;
        Task<bool> Load(CancellationToken _) { loads++; return Task.FromResult(true); }

        Assert.True(await cache.GetOrLoadAsync(Load));
        Assert.True(await cache.GetOrLoadAsync(Load));
        Assert.Equal(1, loads);

        cache.Invalidate();
        Assert.True(await cache.GetOrLoadAsync(Load));
        Assert.Equal(2, loads);
    }

    [Fact]
    public async Task AValueReadBeforeAnInvalidation_IsReturnedButNotKept()
    {
        var cache = new DiscoveryEnabledCache();
        var gate = new TaskCompletionSource<bool>();

        var stale = cache.GetOrLoadAsync(_ => gate.Task);
        cache.Invalidate();
        gate.SetResult(false);
        Assert.False(await stale);

        Assert.True(await cache.GetOrLoadAsync(_ => Task.FromResult(true)));
    }
}
