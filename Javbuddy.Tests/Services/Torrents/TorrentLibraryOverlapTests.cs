using Javbuddy.Services.Torrents;

namespace Javbuddy.Tests.Services.Torrents;

public class TorrentLibraryOverlapTests
{
    [Theory]
    [InlineData("/dl", "/dl/x.mp4", "x.mp4", "/dl")]
    [InlineData("/dl/", "/dl/A", "A/x.mp4", "/dl/|/dl|/dl/A")]
    [InlineData("/dl", "/dl/A", "A/B/x.mp4", "/dl|/dl/A/B")]
    [InlineData(@"D:\jav", @"D:\jav\A", "A/x.mp4", @"D:\jav|D:\jav/A")]
    [InlineData("/dl", "/incomplete/x.mp4", "x.mp4", "/dl|/incomplete")]
    [InlineData("/dl", null, "x.mp4", "/dl")]
    [InlineData("/", "/x.mp4", "A/x.mp4", "/|/A")]
    public void Folders_AreTheSavePathAndEveryFilesFolder(string savePath, string? contentPath, string fileName, string expected) =>
        Assert.Equal(expected.Split('|'), TorrentLibraryOverlap.Folders(savePath, contentPath, [fileName]));

    [Theory]
    [InlineData("ABC-123.mp4|ABC-123.nfo|が.jpg", true)]
    [InlineData("abc-123.MP4|ABC-123.nfo|か\u3099.jpg|link.jpg", true)]
    [InlineData("ABC-123.mp4", false)]
    [InlineData("", false)]
    public void CanBeMovieFolder_NeedsAllOfTheMoviesFiles(string folderFiles, bool expected)
    {
        var temp = Directory.CreateTempSubdirectory("javbuddy-overlap-");
        try
        {
            foreach (var name in new[] { "ABC-123.mp4", "ABC-123.nfo", "が.jpg", ".hidden" }) File.WriteAllText(Path.Combine(temp.FullName, name), "x");
            // qBittorrent doesn't list a link that leads nowhere in its container.
            File.CreateSymbolicLink(Path.Combine(temp.FullName, "link.jpg"), "/nowhere/link.jpg");

            Assert.Equal(expected, TorrentLibraryOverlap.CanBeMovieFolder(folderFiles.Split('|'), TorrentLibraryOverlap.ListMovieFiles(temp.FullName)));
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }
}
