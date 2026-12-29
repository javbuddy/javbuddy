using System.Text.RegularExpressions;
using Javbuddy.Tests.TestSupport;

namespace Javbuddy.Tests.Components;

/// <summary>
/// A text field with <c>value="@x"</c> and its own <c>@oninput</c> or <c>@onchange</c> is sent the text of each render, which
/// on a slow connection replaces the letters typed since (#725). <c>@bind</c>, or <c>@bind:get</c> with <c>@bind:set</c>, isn't:
/// Blazor then knows what the field holds, and only sends a text the server changed.
/// </summary>
public sealed partial class TextInputBindingTests
{
    [Fact]
    public void TextFields_AreBound_NotGivenAValueAndAnInputHandler()
    {
        var root = Path.Combine(RepositoryRoot.Find(), "Javbuddy");
        var files = Directory.GetFiles(Path.Combine(root, "Components"), "*.razor", SearchOption.AllDirectories);

        var wrong = files
            .SelectMany(file => Unbound(File.ReadAllText(file)).Select(line => $"{Path.GetRelativePath(root, file)}:{line}"))
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.True(wrong.Count == 0, "Bind these text fields (@bind:get, @bind:set and @bind:event=\"oninput\") instead of setting value:\n" + string.Join('\n', wrong));
    }

    [Theory]
    [InlineData("<input value=\"@text\" @oninput=\"OnInput\" />", true)]
    [InlineData("<input type=\"search\"\n  value=\"@text\"\n  @oninput=\"e => text = e.Value?.ToString()\" />", true)]
    [InlineData("<input @onchange=\"e => days = Parse(e.Value)\" type=\"number\" value=\"@days\" />", true)]
    [InlineData("<input placeholder=\"@($\"Search {name}\")\" value=\"@text\" @oninput=\"OnInput\" />", true)]
    [InlineData("<textarea value=\"@text\" @oninput=\"OnInput\"></textarea>", true)]
    [InlineData("<input @bind:get=\"text\" @bind:set=\"OnInput\" @bind:event=\"oninput\" />", false)]
    [InlineData("<input value=\"@text\" readonly />", false)]
    [InlineData("<input type=\"checkbox\" value=\"1\" @onchange=\"Toggle\" />", false)]
    [InlineData("<input type=\"range\" value=\"@size\" @oninput=\"OnSize\" />", false)]
    public void Unbound_FindsAValueWithAHandler(string markup, bool found) => Assert.Equal(found, Unbound(markup).Any());

    /// <summary>The lines on which such a field starts.</summary>
    private static IEnumerable<int> Unbound(string markup) => TextField().Matches(markup)
        .Where(tag => !NotText().IsMatch(tag.Value) && Value().IsMatch(tag.Value) && Handler().IsMatch(tag.Value))
        .Select(tag => markup.AsSpan(0, tag.Index).Count('\n') + 1);

    // Up to the > outside quotes, as lambdas have one of their own.
    [GeneratedRegex("""<(input|textarea)\b("[^"]*"|[^">])*>""")]
    private static partial Regex TextField();

    [GeneratedRegex("""\stype="(checkbox|radio|range|file|color|hidden)["]""")]
    private static partial Regex NotText();

    [GeneratedRegex("""\svalue="@""")]
    private static partial Regex Value();

    [GeneratedRegex("""\s@on(input|change)=""")]
    private static partial Regex Handler();
}
