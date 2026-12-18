using Javbuddy.Services.DeoVr;

namespace Javbuddy.Tests.Services.DeoVr;

public class DeoVrUrlsTests
{
    [Fact]
    public void Stream_EndsInTheEscapedFileName() =>
        Assert.Equal("https://x/deovr/stream/4/9/MIDE-400%20RIFE.mkv", DeoVrUrls.Stream("https://x", 4, 9, "MIDE-400 RIFE.mkv"));
}
