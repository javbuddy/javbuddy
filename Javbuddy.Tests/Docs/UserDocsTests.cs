using System.Text.RegularExpressions;
using Javbuddy.Tests.TestSupport;

namespace Javbuddy.Tests.Docs;

/// <summary>Checks that the setup instructions in README.md, docs/ and docker-compose.yml agree with each other and with the app.</summary>
public sealed class UserDocsTests
{
    [Fact]
    public void JavinizerAddresses_UseThePortOfTheComposeExample()
    {
        var docs = ReadDocs();
        // The container's side of the javinizer service's port mapping: other services reach it on that one.
        var example = Regex.Match(docs["docs/getting-started.md"],
            """^  javinizer:\n(?: {4}.*\n)*? {4}ports:\n {6}- "\d+:(?<port>\d+)"$""", RegexOptions.Multiline);
        Assert.True(example.Success, "docs/getting-started.md has no compose example with a port for the javinizer service.");
        var port = example.Groups["port"].Value;

        var addresses = docs
            .SelectMany(doc => Regex.Matches(doc.Value, @"http://javinizer:(?<port>\d+)")
                .Select(match => (File: doc.Key, Address: match.Value, Port: match.Groups["port"].Value)))
            .ToList();

        Assert.Contains(addresses, a => a.File == "docs/getting-started.md");
        Assert.Contains(addresses, a => a.File == "docs/configuration.md");
        var wrong = addresses.Where(a => a.Port != port).Select(a => $"{a.File}: {a.Address}").ToList();
        Assert.True(wrong.Count == 0, $"The javinizer service listens on port {port}, but the docs also say:\n{string.Join('\n', wrong)}");
    }

    [Fact]
    public void DockerCommands_NameAContainerTheComposeExamplesCreate()
    {
        var docs = ReadDocs();
        // Plain "docker" takes the container's name, which Compose makes up: <folder>-javbuddy-1, not javbuddy.
        var wrong = docs
            .SelectMany(doc => Regex.Matches(doc.Value,
                    @"docker (container )?(exec|logs|inspect|stop|start|restart|kill|rm|cp|top|stats|port|update)\b[^\n`|&;(]*?[ ""']javbuddy(?![\w./-])")
                .Select(match => $"{doc.Key}: {match.Value}"))
            .ToList();
        Assert.True(wrong.Count == 0,
            $"Compose doesn't name the container javbuddy, so these commands fail; use docker compose with the service's name:\n{string.Join('\n', wrong)}");

        // "docker compose" takes the service's name, which the examples do set.
        Assert.All(["README.md", "docker-compose.yml", "docs/getting-started.md"],
            file => Assert.Contains("services:\n  javbuddy:\n", docs[file]));
        Assert.All(["docs/getting-started.md", "docs/operations.md"],
            file => Assert.Matches(@"docker compose (exec|logs) ([^\n`]* )?javbuddy\b", docs[file]));
    }

    [Fact]
    public void LibraryRootsRow_NamesTheSettingsPageThatEditsThem()
    {
        // LocalLibrarySection holds the root paths field.
        var pages = Directory.GetFiles(Path.Combine(RepositoryRoot.Find(), "Javbuddy", "Components", "Pages"), "Settings*.razor")
            .Select(File.ReadAllText)
            .Where(page => page.Contains("<LocalLibrarySection", StringComparison.Ordinal))
            .ToList();
        Assert.True(pages.Count == 1, $"Expected exactly one Components/Pages/Settings*.razor page to show <LocalLibrarySection>, found {pages.Count}. "
            + "If the section moved, update this test and the LocalLibrary:RootPaths row in docs/configuration.md.");
        var title = Regex.Match(pages[0], "<PageTitle>(?<title>.+) · Javbuddy</PageTitle>");
        Assert.True(title.Success, "The settings page with the library roots has no title.");

        var row = Assert.Single(ReadDocs()["docs/configuration.md"].Split('\n'), line => line.StartsWith("| `LocalLibrary:RootPaths` |", StringComparison.Ordinal));
        var named = Assert.Single(Regex.Matches(row, @"\*\*Settings > (?<page>[^*]+)\*\*"));
        Assert.Equal(title.Groups["title"].Value, named.Groups["page"].Value);
    }

    /// <summary>The files a user follows to set Javbuddy up, by their path in the repository, with <c>\n</c> line ends.</summary>
    [Fact]
    public void LightScreenshotsPage_IsTheDarkOneWithTheLightPictures()
    {
        var docs = ReadDocs();
        // Without the line with the links to each other, and the note that the light one is generated.
        static string Body(string page) => Regex.Replace(page, @"^(.*\]\(screenshots(-light)?\.md\).*|<!--.*-->)\n\n", "", RegexOptions.Multiline);

        Assert.True(Body(docs["docs/screenshots.md"]).Replace("-dark.png", ".png") == Body(docs["docs/screenshots-light.md"]),
            "docs/screenshots-light.md differs from docs/screenshots.md. Change screenshots.md and run: dotnet run --project Javbuddy.Screenshots -- --only none");
    }

    private static Dictionary<string, string> ReadDocs()
    {
        var root = RepositoryRoot.Find();
        return Directory.GetFiles(Path.Combine(root, "docs"), "*.md")
            .Select(file => $"docs/{Path.GetFileName(file)}")
            .Concat(["README.md", "docker-compose.yml"])
            .ToDictionary(name => name, name => File.ReadAllText(Path.Combine(root, name)).ReplaceLineEndings("\n"));
    }
}
