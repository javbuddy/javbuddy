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

        JellyfinMetadataMapper.ApplyMatch(movie, item);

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
}
