using Javbuddy.Services.Movies;

namespace Javbuddy.Tests.Services.Movies;

public class MovieFolderDeletionTests
{
    [Theory]
    [InlineData("ABC-123", "ABC-123", true)]
    [InlineData("abc123", "ABC-123", true)]
    [InlineData("ABC-123 [1080p]", "ABC-123", true)]
    [InlineData("SAVR-01195", "SAVR-1195", true)]
    [InlineData("ABC-124", "ABC-123", false)]
    [InlineData("Some Other Movie", "ABC-123", false)]
    [InlineData("ABC-1234", "ABC-123", false)]
    public void FolderNameMatchesCode(string folderName, string code, bool expected) =>
        Assert.Equal(expected, MovieFolderDeletion.FolderNameMatchesCode(folderName, code));

    [Theory]
    [InlineData("ABC-123 + ABC-124", "ABC-124", true)]
    [InlineData("ABC-123 + abc-124", "ABC-124", true)]
    [InlineData("ABC-123", "ABC-12", false)]
    [InlineData("XABC-123", "ABC-123", false)]
    [InlineData("ABC-123", "ABC-123", true)]
    [InlineData("ABC-123", "", false)]
    public void ContainsCodeToken(string folderName, string code, bool expected) =>
        Assert.Equal(expected, MovieFolderDeletion.ContainsCodeToken(folderName, code));
}
