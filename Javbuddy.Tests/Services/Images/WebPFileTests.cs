using Javbuddy.Services.Images;
using Javbuddy.Tests.TestSupport;

namespace Javbuddy.Tests.Services.Images;

public class WebPFileTests
{
    [Fact]
    public void IsTruncated_ComparesTheHeadersLengthWithTheFiles()
    {
        // Odd and even payloads: WebP pads each to an even length.
        for (var width = 1; width < 40; width++)
        {
            var (thumb, full) = ImageConverter.ConvertBytesToBothWebP(TestImages.Png(width, 7));
            foreach (var webp in new[] { thumb, full })
            {
                Assert.False(WebPFile.IsTruncated(webp, webp.Length));
                Assert.True(WebPFile.IsTruncated(webp, webp.Length - 1));
                Assert.True(WebPFile.IsTruncated(webp.AsSpan(0, 5), 5));
            }
        }
        Assert.True(WebPFile.IsTruncated([], 0));
    }

    [Fact]
    public void IsTruncated_LeavesOtherFormatsAndMissingFilesAlone()
    {
        var png = TestImages.Png(20, 20);

        Assert.False(WebPFile.IsTruncated(png, png.Length));
        Assert.False(WebPFile.IsTruncated(Path.Combine(Path.GetTempPath(), $"no-such-image-{Guid.NewGuid():N}.webp")));
    }
}
