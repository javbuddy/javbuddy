using Javbuddy.Services.Api;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Time.Testing;

namespace Javbuddy.Tests.Services.Api;

public sealed class ApiHandoffCacheTests : IDisposable
{
    private sealed record Payload(string Value);

    private sealed record OtherPayload(string Value);

    private readonly MemoryCache memory = new(new MemoryCacheOptions());
    private readonly FakeTimeProvider time = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));

    private ApiHandoffCache Cache() => new(memory, time);

    public void Dispose() => memory.Dispose();

    [Fact]
    public void Add_ThenFind_ForTheSameOwner_ReturnsTheValue_AndAnOpaqueIdWithItsExpiry()
    {
        var cache = Cache();
        var payload = new Payload("scrape");

        var handoff = cache.Add(42, payload);

        Assert.Matches("^[0-9a-f]{32}$", handoff.Id);
        Assert.Equal(time.GetUtcNow() + ApiHandoffCache.Lifetime, handoff.ExpiresAt);
        Assert.Same(payload, cache.Find<Payload>(handoff.Id, 42));
        Assert.Same(payload, cache.Find<Payload>($" {handoff.Id.ToUpperInvariant()} ", 42));
    }

    [Fact]
    public void Claim_GivesTheValueToOneCallerOnly_AndRestoreMakesItClaimableAgain()
    {
        var cache = Cache();
        var payload = new Payload("scrape");
        var id = cache.Add(42, payload).Id;

        var claim = cache.Claim<Payload>(id, 42);
        var second = cache.Claim<Payload>(id, 42);

        Assert.Same(payload, claim?.Value);
        Assert.Null(second);
        Assert.Null(cache.Find<Payload>(id, 42));

        claim!.Restore();

        Assert.Same(payload, cache.Claim<Payload>(id, 42)?.Value);
    }

    [Fact]
    public void Claim_OfAnotherOwnersOrExpiredEntry_FindsNothing_AndLeavesTheEntryAlone()
    {
        var cache = Cache();
        var id = cache.Add(42, new Payload("x")).Id;

        Assert.Null(cache.Claim<Payload>(id, 43));
        Assert.NotNull(cache.Find<Payload>(id, 42));

        time.Advance(ApiHandoffCache.Lifetime + TimeSpan.FromSeconds(1));
        Assert.Null(cache.Claim<Payload>(id, 42));
    }

    [Fact]
    public async Task Claim_UnderContention_GivesExactlyOneCallerTheValue()
    {
        var cache = Cache();
        var id = cache.Add(1, new Payload("x")).Id;

        var claims = await Task.WhenAll(Enumerable.Range(0, 32).Select(_ => Task.Run(() => cache.Claim<Payload>(id, 1))));

        Assert.Single(claims, c => c is not null);
    }

    [Fact]
    public void Add_GivesEachValueItsOwnId()
    {
        var cache = Cache();

        Assert.NotEqual(cache.Add(1, new Payload("a")).Id, cache.Add(1, new Payload("a")).Id);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0123456789abcdef0123456789abcdef")]
    public void Find_UnknownId_IsNull(string? id)
    {
        var cache = Cache();
        cache.Add(1, new Payload("a"));

        Assert.Null(cache.Find<Payload>(id, 1));
    }

    [Fact]
    public void Find_AnotherOwnersId_IsNull_AndLeavesItForItsOwner()
    {
        var cache = Cache();
        var handoff = cache.Add(1, new Payload("a"));

        Assert.Null(cache.Find<Payload>(handoff.Id, 2));
        Assert.NotNull(cache.Find<Payload>(handoff.Id, 1));
    }

    [Fact]
    public void Find_AsAnotherType_IsNull()
    {
        var cache = Cache();
        var handoff = cache.Add(1, new Payload("a"));

        Assert.Null(cache.Find<OtherPayload>(handoff.Id, 1));
    }

    [Fact]
    public void Find_AfterTheLifetime_IsNull()
    {
        var cache = Cache();
        var handoff = cache.Add(1, new Payload("a"));

        time.Advance(ApiHandoffCache.Lifetime - TimeSpan.FromSeconds(1));
        Assert.NotNull(cache.Find<Payload>(handoff.Id, 1));

        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Null(cache.Find<Payload>(handoff.Id, 1));
    }

    [Fact]
    public void FindOwner_GivesTheOwnerOfALiveEntryOfThatType_ElseNull()
    {
        var cache = Cache();
        var handoff = cache.Add(42, new Payload("scrape"));

        Assert.Equal(42, cache.FindOwner<Payload>(handoff.Id));
        Assert.Equal(42, cache.FindOwner<Payload>($" {handoff.Id.ToUpperInvariant()} "));
        Assert.Null(cache.FindOwner<OtherPayload>(handoff.Id));
        Assert.Null(cache.FindOwner<Payload>("0123456789abcdef0123456789abcdef"));
        Assert.Null(cache.FindOwner<Payload>(null));
        Assert.Null(cache.FindOwner<Payload>(" "));

        time.Advance(ApiHandoffCache.Lifetime);

        Assert.Null(cache.FindOwner<Payload>(handoff.Id));
    }

    [Fact]
    public void Remove_ForgetsTheEntry_OnlyForItsType()
    {
        var cache = Cache();
        var handoff = cache.Add(42, new Payload("release"));

        cache.Remove<OtherPayload>(handoff.Id);
        Assert.NotNull(cache.Find<Payload>(handoff.Id, 42));

        cache.Remove<Payload>($" {handoff.Id.ToUpperInvariant()} ");
        cache.Remove<Payload>(null);

        Assert.Null(cache.Find<Payload>(handoff.Id, 42));
    }
}
