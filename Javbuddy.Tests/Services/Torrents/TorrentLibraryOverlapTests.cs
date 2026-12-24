using Javbuddy.Services.Torrents;

namespace Javbuddy.Tests.Services.Torrents;

public class TorrentLibraryOverlapTests
{
    /// <summary>One folder reached through two mounts (which a test can't create) has one modification time, and that is
    /// what gives it away.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FindProblem_SameFolderThroughAnotherMount_IsRecognizedByItsModificationTime(bool sameTime)
    {
        var temp = Directory.CreateTempSubdirectory("javbuddy-overlap-");
        try
        {
            var time = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
            var library = CreateMovieFolder(temp.FullName, "library", time);
            CreateMovieFolder(temp.FullName, "mount", sameTime ? time : time.AddMilliseconds(5));

            var problem = TorrentLibraryOverlap.FindProblem(
                new TorrentFileLocation(Path.Combine(temp.FullName, "mount"), null, ["ABC-123/ABC-123.mp4"]),
                [Path.Combine(temp.FullName, "library")], library, ["ABC-123.mp4"]);

            Assert.Equal(sameTime, problem is not null);
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    [Fact]
    public void FindProblem_ContentOutsideTheSavePathButInTheLibrary_IsAProblem()
    {
        var problem = TorrentLibraryOverlap.FindProblem(
            new TorrentFileLocation("/downloads", "/library/tmp/x.mp4", ["x.mp4"]), ["/library"], "/library/ABC-123", ["ABC-123.mp4"]);

        Assert.Contains("inside your library (/library/tmp)", problem);
    }

    private static string CreateMovieFolder(string temp, string parent, DateTime time)
    {
        var folder = Directory.CreateDirectory(Path.Combine(temp, parent, "ABC-123")).FullName;
        File.WriteAllBytes(Path.Combine(folder, "ABC-123.mp4"), new byte[10]);
        Directory.SetLastWriteTimeUtc(folder, time);
        return folder;
    }
}
