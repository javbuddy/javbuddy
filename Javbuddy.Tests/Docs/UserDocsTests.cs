using System.Text.RegularExpressions;
using Javbuddy.Tests.TestSupport;

namespace Javbuddy.Tests.Docs;

/// <summary>Checks that the setup instructions in README.md, docs/ and docker-compose.yml agree with each other.</summary>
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

    /// <summary>The files a user follows to set Javbuddy up, by their path in the repository, with <c>\n</c> line ends.</summary>
    private static Dictionary<string, string> ReadDocs()
    {
        var root = RepositoryRoot.Find();
        return Directory.GetFiles(Path.Combine(root, "docs"), "*.md")
            .Select(file => $"docs/{Path.GetFileName(file)}")
            .Concat(["README.md", "docker-compose.yml"])
            .ToDictionary(name => name, name => File.ReadAllText(Path.Combine(root, name)).ReplaceLineEndings("\n"));
    }
}
