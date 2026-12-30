namespace Javbuddy.Screenshots;

/// <summary>Writes docs/screenshots-light.md, which is docs/screenshots.md with the light pictures. GitHub shows no page that
/// could switch by itself, so the two link to each other.</summary>
internal static class LightPage
{
    private const string DarkSwitch = "**Dark** · [Light](screenshots-light.md)";
    private const string LightSwitch = "[Dark](screenshots.md) · **Light**\n\n<!-- Written by Javbuddy.Screenshots from screenshots.md: change that one. -->";

    public static async Task WriteAsync()
    {
        var folder = Path.GetFullPath("docs");
        var dark = await File.ReadAllTextAsync(Path.Combine(folder, "screenshots.md"));
        if (!dark.Contains(DarkSwitch, StringComparison.Ordinal)) throw new InvalidOperationException($"docs/screenshots.md has no line \"{DarkSwitch}\".");
        await File.WriteAllTextAsync(Path.Combine(folder, "screenshots-light.md"), dark.Replace(DarkSwitch, LightSwitch).Replace("-dark.png", ".png"));
    }
}
