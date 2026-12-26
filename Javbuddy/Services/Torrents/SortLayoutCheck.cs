using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.LocalLibrary;
using Javbuddy.Services.Movies;

namespace Javbuddy.Services.Torrents;

/// <summary>One way the planned layout doesn't fit what Javbuddy reads from the library.</summary>
/// <param name="Setting">The javinizer-go setting under <c>output:</c> to change.</param>
/// <param name="Value">What to set it to.</param>
/// <param name="Planned">The planned folder or file name that causes it.</param>
/// <param name="Effect">What Javbuddy does with it, as a sentence following <paramref name="Planned"/>.</param>
public sealed record SortLayoutProblem(string Setting, string Value, string Planned, string Effect);

/// <summary>Checks a javinizer-go organize preview against the library scan's own rules
/// (<see cref="LibraryFolderRules"/>, <see cref="MovieFolderFiles"/>), taking the destination to be a library root. Judges
/// only what the preview contains: a path it leaves out (e.g. downloads turned off) is no problem, and it never lists
/// cast images.</summary>
public static class SortLayoutCheck
{
    /// <summary>The settings Javbuddy needs, in the docs.</summary>
    public const string DocsUrl = AppUserAgent.ProjectUrl + "/blob/main/docs/getting-started.md#javinizer-go-settings";

    /// <summary>The problems of all previews, one per setting: they apply to every movie sorted, and the parts of a
    /// multipart movie each have a preview of the same folder.</summary>
    public static List<SortLayoutProblem> Check(IEnumerable<(OrganizePreviewResponseDto Preview, string? Code)> previews) =>
        previews.SelectMany(p => Check(p.Preview, p.Code)).DistinctBy(p => p.Setting).ToList();

    /// <summary><paramref name="code"/> is the matched movie's; without it the folders aren't judged.</summary>
    public static List<SortLayoutProblem> Check(OrganizePreviewResponseDto preview, string? code)
    {
        var problems = new List<SortLayoutProblem>();

        if (!string.IsNullOrWhiteSpace(code) && !string.IsNullOrWhiteSpace(preview.FolderName))
        {
            string[] folders = [.. Segments(preview.SubfolderPath), preview.FolderName];
            var fileNames = TorrentSortPreviewHelper.BuildFileTree(preview).Where(e => !e.IsNested).Select(e => e.RelativePath).ToList();
            if (folders.Length > 1 && !LibraryFolderRules.IsFoundInLastFolder(folders, code, fileNames))
            {
                problems.Add(Problem("subfolder_format", string.Join('/', folders) + "/",
                    "is nested too deep: Javbuddy won't find the movie's files there."));
            }

            if (!LibraryFolderRules.IsFoundBy(preview.FolderName, code))
            {
                problems.Add(Problem("folder_format", preview.FolderName + "/",
                    $"isn't read as {code}: Javbuddy takes a movie's code from its folder name, so a library rescan can add it as a separate movie."));
            }
        }

        CheckFile(problems, preview.PosterPath, MovieFolderFiles.PosterFileNames, "poster_format", "poster");
        CheckFile(problems, preview.FanartPath, MovieFolderFiles.FanartFileNames, "fanart_format", "fanart");

        if (preview.Screenshots is { Count: > 0 } && Segments(preview.ExtraFanartPath).LastOrDefault() is { } screenshotFolder
            && screenshotFolder != MovieFolderFiles.ExtraFanartFolderName)
        {
            problems.Add(Problem("screenshot_folder", screenshotFolder + "/",
                "isn't where Javbuddy looks for screenshots."));
        }

        if (!string.IsNullOrWhiteSpace(preview.TrailerPath) && !MovieVersionParser.HasTrailerName(TorrentSortPreviewHelper.GetFileName(preview.TrailerPath)))
        {
            problems.Add(Problem("trailer_format", TorrentSortPreviewHelper.GetFileName(preview.TrailerPath),
                "isn't a name Javbuddy recognizes as a trailer."));
        }

        return problems;
    }

    private static void CheckFile(List<SortLayoutProblem> problems, string? path, string[] readableNames, string setting, string what)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        var name = TorrentSortPreviewHelper.GetFileName(path);
        if (readableNames.Contains(name)) return;
        problems.Add(Problem(setting, name, $"isn't a name Javbuddy reads as the {what}."));
    }

    private static SortLayoutProblem Problem(string setting, string planned, string effect) =>
        new(setting, JavinizerLayout.Describe(setting), planned, effect);

    private static string[] Segments(string? path) =>
        path?.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries) ?? [];
}
