using Javbuddy.Models;
using Javbuddy.Services.Jellyfin;
using Javbuddy.Services.MediaServer;

namespace Javbuddy.Tests.Services.Jellyfin;

public class JellyfinMetadataMapperTests
{
    [Fact]
    public void ApplyMatch_SetsItemIdServerIdAndCheckedAt()
    {
        var movie = new Movie { Code = "ABC-123" };
        var item = new JellyfinItemDto { Id = "item-1", ServerId = "server-1" };

        JellyfinMetadataMapper.ApplyMatch(movie, item, DateTime.UtcNow);

        Assert.Equal("item-1", movie.JellyfinItemId);
        Assert.Equal("server-1", movie.JellyfinServerId);
        Assert.NotNull(movie.JellyfinCheckedAt);
    }

    [Theory]
    [InlineData("ABP-123", "ABP-123 Some title", true)]
    [InlineData("ABP-123", "[abp123] Some title", true)]
    [InlineData("ABP123", "ABP-123", true)]
    [InlineData("ABP-123", "ABP_123_4K", true)]
    [InlineData("ABP-123", "ABP-123美少女", true)]
    [InlineData("T28-585", "T28-585 Title", true)]
    [InlineData("1pondo-010120_001", "1pondo-010120-001", true)]
    [InlineData("ABP-123", "ABP-1234 Some title", false)]
    [InlineData("ABP-123", "XABP-123 Some title", false)]
    [InlineData("ABP-123", "ABP-0123", false)]
    [InlineData("ABP-123", "Some title", false)]
    [InlineData("", "Some title", false)]
    [InlineData("-", "Some - title", false)]
    public void FindMatch_NeedsTheCodeAsAWholeToken(string code, string text, bool expected)
    {
        Assert.Equal(expected, JellyfinMetadataMapper.FindMatch([new() { Id = "1", Name = text }], code) is not null);
        Assert.Equal(expected, JellyfinMetadataMapper.FindMatch([new() { Id = "1", Name = "x", OriginalTitle = text }], code) is not null);
        Assert.Equal(expected, JellyfinMetadataMapper.FindMatch([new() { Id = "1", Name = "x", Path = $"/media/{text}/movie.mkv" }], code) is not null);
    }

    [Fact]
    public void FindMatch_PrefersTheItemWhosePathHasTheCode_AndSkipsOneWithoutAnId()
    {
        List<MediaServerItemDto> items =
        [
            new() { Name = "ABP-123", Path = "/media/ABP-123/ABP-123.mkv" },
            new() { Id = "mentions-it", Name = "Best of ABP-123", Path = "/media/XYZ-9/XYZ-9.mkv" },
            new() { Id = "is-it", Name = "Title ABP-123", Path = "/media/ABP-123/ABP-123.mkv" },
        ];

        Assert.Equal("is-it", JellyfinMetadataMapper.FindMatch(items, "ABP-123")?.Id);
        Assert.Null(JellyfinMetadataMapper.FindMatch(null, "ABP-123"));
    }

    [Theory]
    [InlineData("ABP-123", "/media/ABP-1234/ABP-1234.mkv", true)]
    [InlineData("ABP-123", "/media/abp01234.mp4", true)]
    [InlineData("ABP-012", "/media/ABP-0123.mkv", true)]
    [InlineData("ABP-123", "/media/siteABP-1234.mkv", true)]
    [InlineData("FC2-PPV-123456", "/media/FC2-PPV-1234567.mp4", true)]
    [InlineData("1pondo-010120_001", "/media/1pondo-010120_0012.mkv", true)]
    // The right movie, in this spelling or another.
    [InlineData("1pondo-010120_001", "/media/1pondo-010120-001.mkv", false)]
    [InlineData("ABP-123", "/media/ABP-123.mkv", false)]
    [InlineData("ABP-123", "/media/118abp00123.mp4", false)]
    [InlineData("ABP-123", "/media/h_068abp00123.mp4", false)]
    [InlineData("ABP-123", "/media/ABP-0123.mkv", false)]
    [InlineData("ABP-123", "/media/ABP-123A.mkv", false)]
    [InlineData("ABP-123", "/media/ABP.123.mkv", false)]
    [InlineData("ABP-123", "/media/TKABP-123.mkv", false)]
    [InlineData("ATI-420", "/media/ATID-420.mkv", false)]
    [InlineData("ABP-123", "/media/ABP-123B.mkv", false)]
    [InlineData("ABP-123", "/media/abp-123cd2.mkv", false)]
    [InlineData("ABP-123", "/media/ABP-1231080p.mkv", false)]
    [InlineData("abp-123", "/media/ＡＢＰ－１２３.mkv", false)]
    [InlineData("ABP-123", "/media/ABP－123.mkv", false)]
    [InlineData("300MIUM-123", "/media/MIUM-123.mkv", false)]
    [InlineData("ABP-123", "/media/siteABP-123.mkv", false)] // a site's name, or another series
    [InlineData("ABP-123", "/media/ABP-1234K.mkv", false)] // ABP-123 in 4K, or ABP-1234
    [InlineData("ABP-123", "/media/ABP-1234 collection/ABP-123.mkv", false)]
    // Nothing to go by.
    [InlineData("ABP-123", "/media/Some title (2023-05-01) [1080p].mkv", false)]
    [InlineData("ABP-123", "/media/XYZ-009.mkv", false)]
    [InlineData("ABP-123", null, false)]
    [InlineData("ABP", "/media/ABPX.mkv", false)]
    [InlineData("", "/media/ABP-1234.mkv", false)]
    public void IsAnotherMovie_NeedsALongerCode_AndNoSpellingOfTheRightOne(string code, string? path, bool expected) =>
        Assert.Equal(expected, JellyfinMetadataMapper.IsAnotherMovie(new() { Id = "1", Name = "Some title", Path = path }, code, []));

    [Fact]
    public void IsAnotherMovie_ReadsTheTitlesToo()
    {
        Assert.True(JellyfinMetadataMapper.IsAnotherMovie(new() { Name = "ABP-1234 Some title", Path = "/media/7.mkv" }, "ABP-123", []));
        Assert.False(JellyfinMetadataMapper.IsAnotherMovie(new() { Name = "x", OriginalTitle = "abp00123", Path = "/media/ABP-1234.mkv" }, "ABP-123", []));
        Assert.False(JellyfinMetadataMapper.IsAnotherMovie(new() { Name = "ABP-1234 Some title" }, "ABP-123", []));
    }

    [Theory]
    [InlineData("/media/XABP-123.mkv", true)]
    [InlineData("/media/xabp00123.mkv", true)]
    [InlineData("/media/siteABP-123.mkv", false)]
    [InlineData("/media/XABP-123/siteABP-123.mkv", false)]
    [InlineData("/media/XABP-123/ABP-123.mkv", false)]
    public void IsAnotherMovie_WithLettersInFront_OnlyWhenThatCodeIsKnown(string path, bool expected) =>
        Assert.Equal(expected, JellyfinMetadataMapper.IsAnotherMovie(new() { Name = "Some title", Path = path }, "ABP-123", ["XABP-123"]));
}
