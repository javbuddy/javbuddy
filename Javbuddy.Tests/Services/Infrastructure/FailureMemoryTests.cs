using Javbuddy.Services.Infrastructure;
using Microsoft.Extensions.Time.Testing;

namespace Javbuddy.Tests.Services.Infrastructure;

public class FailureMemoryTests
{
    private readonly FakeTimeProvider clock = new();

    [Fact]
    public void AFileNotFound_IsForgottenAfterTheExpiry_AnyOtherFailureIsNot()
    {
        var memory = new FailureMemory<int>(clock);
        memory.Remember(1, fileNotFound: true);
        memory.Remember(2, fileNotFound: false);

        clock.Advance(FailureMemory<int>.NotFoundExpiry - TimeSpan.FromSeconds(1));
        Assert.True(memory.Contains(1));

        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.False(memory.Contains(1));
        clock.Advance(TimeSpan.FromDays(30));
        Assert.True(memory.Contains(2));
    }

    [Fact]
    public void NotFoundAgain_StartsTheExpiryAgain()
    {
        var memory = new FailureMemory<int>(clock);
        memory.Remember(1, fileNotFound: true);
        clock.Advance(FailureMemory<int>.NotFoundExpiry);

        memory.Remember(1, fileNotFound: true);

        Assert.True(memory.Contains(1));
        memory.Forget(1);
        Assert.False(memory.Contains(1));
    }
}
