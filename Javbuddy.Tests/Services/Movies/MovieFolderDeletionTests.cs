using Javbuddy.Models;
using Javbuddy.Services.Movies;
using Javbuddy.Tests.TestSupport;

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
    [InlineData("ABC-123-C", "ABC-123", true)]
    [InlineData("ABC-123-UC", "ABC-123", true)]
    [InlineData("ABC-123-cd1", "ABC-123", true)]
    [InlineData("FHD-1080 ABC-123", "ABC-123", true)]
    [InlineData("FHD-1080 ABC-123", "FHD-1080", false)]
    [InlineData("HD-720 [Studio] - Title", "HD-720", true)]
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

    [Theory]
    [InlineData("ABC-001", "ABC-001", true)]
    [InlineData("abc001 [1080p]", "ABC-001", true)]
    [InlineData("ABC-001", "ABC-1", false)]
    [InlineData("SAVR-01195", "SAVR-1195", false)]
    [InlineData("HD-720 [Studio] - Title", "HD-720", true)]
    public void FolderNameIsExactly(string folderName, string code, bool expected) =>
        Assert.Equal(expected, MovieFolderDeletion.FolderNameIsExactly(folderName, code));

    // The leftover row's code is a longer folder name, which only counts as the folder's own code without the label.
    [Fact]
    public async Task ResolveAsync_ALeftoverRowWithALabelForACode_DoesNotGetTheRealMoviesFolder()
    {
        var (folder, error) = await ResolveAsync("HD-720 [Studio]", code: "HD-720 [Studio]", other: "HD-0720");

        Assert.Null(folder);
        Assert.Contains("also belongs to HD-0720", error);
    }

    [Theory]
    [InlineData("HD-720 [Studio] - ABCD-123 Title", "HD720")]
    [InlineData("HD-720 [Studio] - ABCD-123 Title", "HD-0720")]
    [InlineData("FHD-1080 HD-720 ABCD-123", "HD720")]
    public async Task ResolveAsync_AMovieWhoseCodeIsTheSkippedLabel_ClaimsTheFolder(string folderName, string other)
    {
        var (folder, error) = await ResolveAsync(folderName, code: "ABCD-123", other);

        Assert.Null(folder);
        Assert.Contains($"also belongs to {other},", error);
    }

    [Theory]
    [InlineData("HD-720 [Studio] - ABCD-123 Title", "ABCD-123", "HD-721")]
    [InlineData("HD-720 [Studio] - ABCD-123 Title", "ABCD-123", "ABCD-0123")]
    [InlineData("HD-720 [Studio]", "HD-720", "HD-0720")] // the label is the folder's code: the exact spelling wins, as for any code
    public async Task ResolveAsync_AnyOtherMovie_DoesNotClaimTheFolder(string folderName, string code, string other)
    {
        var (folder, error) = await ResolveAsync(folderName, code, other);

        Assert.Null(error);
        Assert.Equal(folderName, Path.GetFileName(folder));
    }

    /// <summary>What deleting <paramref name="code"/> would remove from a library with this one folder, with another movie
    /// tracked.</summary>
    private static async Task<(string? Folder, string? Error)> ResolveAsync(string folderName, string code, string other)
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(root.AddMovieFolder(folderName), "video.mp4"), "video");
        var movie = await factory.AddAsync(new Movie { Code = code });
        await factory.AddAsync(new Movie { Code = other });
        await using var db = await factory.CreateDbContextAsync();

        return await MovieFolderDeletion.ResolveAsync(TestLocalLibrary.Over(factory, root.Path), db, movie.Id, code);
    }
}
