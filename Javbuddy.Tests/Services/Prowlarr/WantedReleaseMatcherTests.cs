using Javbuddy.Services.Prowlarr;

namespace Javbuddy.Tests.Services.Prowlarr;

public class WantedReleaseMatcherTests
{
    [Theory]
    [InlineData("ABC-123", "[FHD] ABC-123 Some title", 1, true)]
    [InlineData("ABC-123", "site.com@abc00123.mp4", 1, true)]
    [InlineData("ABC-123", "ABC-124 like ABC-123", 1, false)]
    [InlineData("ABC-123", "ABC-1234", 1, false)]
    [InlineData("ABC-123", "XABC-123", 1, false)]
    [InlineData("ABC-123", "ABC-123", 0, false)]
    [InlineData("ABC-123", "ABC-123", null, false)]
    [InlineData("ABC-123", null, 1, false)]
    [InlineData("AB-12", "uncut ab-12 1080p", 1, true)]
    [InlineData("AB-12", "AB-123", 1, false)]
    // Titles people write with a space in the code, or a quality tag that looks like one in front.
    [InlineData("FC2-PPV-1234567", "FC2-PPV 1234567 title", 1, true)]
    [InlineData("FC2-PPV-1234567", "FC2PPV 1234567 like ABC-123", 1, true)]
    [InlineData("FC2-PPV-1234567", "FC2 PPV 1234568", 1, false)]
    [InlineData("ABC-123", "ABC 123 title", 1, true)]
    [InlineData("ABC-123", "ABC 00123 [FHD-1080]", 1, true)]
    [InlineData("ABC-123", "ABC 1234", 1, false)]
    [InlineData("ABC-123", "ABC 123 people like XYZ-456", 1, false)]
    [InlineData("ABC-123", "[FHD1080] ABC-123", 1, true)]
    [InlineData("ABC-123", "[VR180] ABC-123 title", 1, true)]
    [InlineData("VR-180", "VR-180 title", 1, true)]
    public void For_NeedsTheMoviesCodeAndASeeder(string code, string? title, int? seeders, bool matches) =>
        Assert.Equal(matches ? 1 : 0, new WantedReleaseMatcher([new() { Title = title, Seeders = seeders }]).For(code).Count);
}
