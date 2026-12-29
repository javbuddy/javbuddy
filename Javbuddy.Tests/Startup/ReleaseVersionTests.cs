using System.Text.RegularExpressions;
using System.Xml.Linq;
using Javbuddy.Tests.TestSupport;

namespace Javbuddy.Tests.Startup;

/// <summary>The release workflow only runs once a release is public, so a version bump without its changelog section has
/// to fail before that.</summary>
public class ReleaseVersionTests
{
    [Fact]
    public void TheChangelog_HasADatedSectionForTheCurrentVersion()
    {
        var root = RepositoryRoot.Find();
        var version = XDocument.Load(Path.Combine(root, "Directory.Build.props")).Descendants("Version").Single().Value;

        var headings = File.ReadLines(Path.Combine(root, "CHANGELOG.md")).Where(l => l.StartsWith("## [", StringComparison.Ordinal));

        // The same rule as "Check the version and the changelog" in .github/workflows/ci.yml.
        Assert.Contains(headings, h => Regex.IsMatch(h, $@"^## \[{Regex.Escape(version)}\] - \d{{4}}-\d{{2}}-\d{{2}}$"));
    }
}
