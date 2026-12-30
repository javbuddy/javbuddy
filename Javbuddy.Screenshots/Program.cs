using System.Diagnostics;
using Javbuddy.E2ETests.Fixtures;
using Javbuddy.Services.Monitoring;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;

namespace Javbuddy.Screenshots;

// Takes the pictures in docs/assets. Usage, from the repo root:
//   dotnet run --project Javbuddy.Screenshots
//   dotnet run --project Javbuddy.Screenshots -- --only movies,statistics-library --output /tmp/pictures
// See README.md.
internal static class Entry
{
    private static async Task<int> Main(string[] args)
    {
        var options = ReadOptions(args);
        var work = Path.GetFullPath(options.GetValueOrDefault("work", Path.Combine(".scratch", "screenshots")));
        var output = Path.GetFullPath(options.GetValueOrDefault("output", Path.Combine("docs", "assets")));
        var only = options.GetValueOrDefault("only")?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet();
        // The app puts its database and caches into the temporary folder, which is often in memory.
        var temp = Directory.CreateDirectory(Path.Combine(work, "tmp")).FullName;
        Environment.SetEnvironmentVariable("TMPDIR", temp);
        Environment.SetEnvironmentVariable("Logging__LogLevel__Default", "Warning");
        Environment.SetEnvironmentVariable("Logging__LogLevel__Microsoft.Hosting.Lifetime", "Warning");
        Directory.CreateDirectory(output);

        var watch = Stopwatch.StartNew();
        var library = new DemoLibrary(work);
        Console.WriteLine($"Writing the demo library to {work}");
        await library.WriteAsync();
        Console.WriteLine($"  after {watch.Elapsed:mm\\:ss}");

        await using var services = new DemoServices(work);
        await services.StartAsync();
        await using var app = new JavbuddyAppFactory
        {
            IntegrationSettings = new Dictionary<string, string>
            {
                ["Javinizer:DestinationAliases:0:Name"] = "Library",
                ["Javinizer:DestinationAliases:0:Path"] = DemoServices.Destination,
                // For System > Status.
                ["Api:Key"] = "demo-api-key-of-32-characters-xx",
                ["Mcp:Key"] = "demo-mcp-key-of-32-characters-xx",
            },
            ConfigureServices = services => services.AddSingleton<IDiskSpaceService, DemoDiskSpace>(),
        };
        app.StartServer();
        var seeder = new DemoSeeder(app, library, services);
        await seeder.SeedAsync();
        Console.WriteLine($"Ready after {watch.Elapsed:mm\\:ss}. Taking the pictures into {output}");

        if (Microsoft.Playwright.Program.Main(["install", "chromium"]) != 0) throw new InvalidOperationException("Playwright could not install its browser.");
        using var playwright = await Playwright.CreateAsync();
        await using var chromium = await playwright.Chromium.LaunchAsync();
        var browser = new ScreenshotBrowser(chromium, app.ServerAddress, output, name => only is null || only.Contains(name));
        await new Shots(browser, seeder, services, app.ServerAddress, work).TakeAsync();

        await LightPage.WriteAsync();
        Console.WriteLine($"Done after {watch.Elapsed:mm\\:ss}.");
        if (browser.Failed.Count == 0) return 0;
        Console.WriteLine($"Failed: {string.Join(", ", browser.Failed)}. What they looked like is in {temp}.");
        return 1;
    }

    private static Dictionary<string, string> ReadOptions(string[] args)
    {
        var options = new Dictionary<string, string>();
        for (var i = 0; i < args.Length; i += 2)
        {
            if (args[i] is not ("--only" or "--output" or "--work") || i + 1 == args.Length) throw new ArgumentException($"Unknown or incomplete option {args[i]}. There are --only, --output and --work.");
            options[args[i][2..]] = args[i + 1];
        }
        return options;
    }
}
