using System.Security.Cryptography;
using Javbuddy.Services.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;

namespace Javbuddy.Tests.Services.Infrastructure;

public class CompressedJsonTests
{
    private sealed record Screen(string Text);

    [Fact]
    public void AHandover_ReadsBackWhatWasWritten()
    {
        var bytes = CompressedJson.ToHandoverBytes(new Screen("三上悠亜"));

        Assert.Equal(new Screen("三上悠亜"), CompressedJson.FromHandoverBytes<Screen>(bytes, NullLogger.Instance));
    }

    [Fact]
    public void AHandoverOverTheBudget_IsLeftOut()
    {
        // Random, so it doesn't compress below its own size.
        var text = Convert.ToBase64String(RandomNumberGenerator.GetBytes(CompressedJson.HandoverBudgetBytes * 2));

        Assert.Null(CompressedJson.ToHandoverBytes(new Screen(text)));
    }

    public static TheoryData<byte[]?> UnreadableBytes => new()
    {
        null,
        Array.Empty<byte>(),
        new byte[] { 1, 2, 3 },
        "{\"text\":\"plain JSON\"}"u8.ToArray(),
        Enumerable.Repeat((byte)0xFF, 200).ToArray(),
        CompressedJson.ToBytes("not a screen"),
    };

    [Theory]
    [MemberData(nameof(UnreadableBytes))]
    public void AnUnreadableHandover_IsIgnored(byte[]? bytes) =>
        Assert.Null(CompressedJson.FromHandoverBytes<Screen>(bytes, NullLogger.Instance));
}
