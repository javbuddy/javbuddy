using Javbuddy.Services.Torrents;

namespace Javbuddy.Tests.Services.Torrents;

public class TorrentSourcePathTests
{
    [Theory]
    // A single video inside the torrent's own folder: qBittorrent's content_path is the file, the folder is what to scan.
    [InlineData("/downloads/tv/SNOS-509/SNOS-509.mp4", "/downloads/tv", "/downloads/tv/SNOS-509")]
    [InlineData("/downloads/tv/SNOS-509/SNOS-509.mp4", "/downloads/tv/", "/downloads/tv/SNOS-509")]
    // A single video straight in the save path (shared with other torrents) stays the file.
    [InlineData("/downloads/tv/SNOS-509.mp4", "/downloads/tv", "/downloads/tv/SNOS-509.mp4")]
    [InlineData("/downloads/tv/SNOS-509.mp4", "/downloads/tv/", "/downloads/tv/SNOS-509.mp4")]
    // A multi-file torrent's content_path is already its folder.
    [InlineData("/downloads/javbuddy/SNOS-509", "/downloads/javbuddy", "/downloads/javbuddy/SNOS-509")]
    // A save path that isn't known can't tell the two apart: keep the file.
    [InlineData("/downloads/tv/SNOS-509/SNOS-509.mp4", null, "/downloads/tv/SNOS-509/SNOS-509.mp4")]
    [InlineData(@"D:\tv\SNOS-509\SNOS-509.mkv", @"D:\tv", @"D:\tv\SNOS-509")]
    // Content outside the save path (a stale row still in the incomplete folder): its folder may be shared, keep the file.
    [InlineData("/incomplete/SNOS-509.mp4", "/downloads/tv", "/incomplete/SNOS-509.mp4")]
    [InlineData("/downloads/tv2/SNOS-509.mp4", "/downloads/tv", "/downloads/tv2/SNOS-509.mp4")]
    // A single non-video file isn't a release to scan a folder for.
    [InlineData("/downloads/tv/SNOS-509/SNOS-509.rar", "/downloads/tv", "/downloads/tv/SNOS-509/SNOS-509.rar")]
    // No folder part at all.
    [InlineData("SNOS-509.mp4", "/downloads/tv", "SNOS-509.mp4")]
    public void Resolve_PrefersTheTorrentsOwnFolder(string contentPath, string? savePath, string expected) =>
        Assert.Equal(expected, TorrentSourcePath.Resolve(contentPath, savePath));

    [Theory]
    [InlineData(null, "/downloads/javbuddy", "/downloads/javbuddy")]
    [InlineData("  ", "/downloads/javbuddy", "/downloads/javbuddy")]
    [InlineData(null, null, "")]
    public void Resolve_NoContentPath_FallsBackToSavePath(string? contentPath, string? savePath, string expected) =>
        Assert.Equal(expected, TorrentSourcePath.Resolve(contentPath, savePath));
}
