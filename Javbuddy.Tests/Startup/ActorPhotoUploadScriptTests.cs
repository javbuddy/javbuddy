using System.Diagnostics;
using System.Text.RegularExpressions;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Tests.TestSupport;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;

namespace Javbuddy.Tests.Startup;

/// <summary>Runs the script of the <c>upload_actor_photos</c> prompt with bash and curl against the real app on a real
/// socket, filled in as its message says. The images are made up, in a temp folder.</summary>
public sealed partial class ActorPhotoUploadScriptTests(ActorPhotoUploadScriptTests.SmallLimitsKestrelAppFactory factory)
    : IClassFixture<ActorPhotoUploadScriptTests.SmallLimitsKestrelAppFactory>
{
    /// <summary>The app on a free port, with at most 3 files in a request and images of at most 1 MB.</summary>
    public sealed class SmallLimitsKestrelAppFactory : ApiAppFactory
    {
        public SmallLimitsKestrelAppFactory() => UseKestrel(0);

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("ImageUpload:MaxSizeMb", "1");
            builder.UseSetting("ImageUpload:MaxBatchFiles", "3");
        }
    }

    private async Task<(int ActorId, int AlbumId)> SeedActorAsync()
    {
        await using var db = await factory.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();
        var actor = new Actor { FirstName = "Sample", LastName = $"Actor{Guid.NewGuid():N}" };
        var album = new ActorAlbum { Actor = actor, Name = "Beach 2024" };
        db.Add(album);
        await db.SaveChangesAsync();
        return (actor.Id, album.Id);
    }

    /// <summary>The album of each of the actor's photos.</summary>
    private async Task<List<int?>> PhotoAlbumsAsync(int actorId)
    {
        await using var db = await factory.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();
        return await db.ActorPhotos.Where(p => p.ActorId == actorId).Select(p => p.AlbumId).ToListAsync();
    }

    [GeneratedRegex("```bash\n(.*?)\n```", RegexOptions.Singleline)]
    private static partial Regex ScriptBlock();

    /// <summary>The prompt's script with its three values replaced, and nothing else.</summary>
    private async Task<string> ScriptAsync(int actorId, int? albumId, string folder)
    {
        await using var client = await factory.ConnectMcpAsync();
        var prompt = await client.GetPromptAsync(
            "upload_actor_photos", new Dictionary<string, object?> { ["actor"] = "Sample Actor", ["folder"] = folder }, cancellationToken: CancellationToken.None);
        var script = ScriptBlock().Match(Assert.IsType<TextContentBlock>(prompt.Messages[0].Content).Text).Groups[1].Value;
        Assert.NotEmpty(script);
        return script
            .Replace("ACTOR_ID", $"{actorId}", StringComparison.Ordinal)
            .Replace("ALBUM_ID", $"{albumId}", StringComparison.Ordinal)
            .Replace("FOLDER", folder.Replace("'", @"'\''", StringComparison.Ordinal), StringComparison.Ordinal);
    }

    private static async Task<(int ExitCode, string Output, string Errors)> RunAsync(string script, TempDirectory workingFolder, string? key = ApiAppFactory.Key)
    {
        var file = Path.Combine(workingFolder.Path, "upload-photos.sh");
        await File.WriteAllTextAsync(file, script);
        var start = new ProcessStartInfo("bash")
        {
            ArgumentList = { file },
            WorkingDirectory = workingFolder.Path,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.Environment.Remove("JAVBUDDY_API_KEY");
        if (key is not null) start.Environment["JAVBUDDY_API_KEY"] = key;
        start.Environment["no_proxy"] = "*";
        using var process = Process.Start(start)!;
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var output = process.StandardOutput.ReadToEndAsync(limit.Token);
        var errors = process.StandardError.ReadToEndAsync(limit.Token);
        try
        {
            await process.WaitForExitAsync(limit.Token);
            return (process.ExitCode, await output, await errors);
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
    }

    private static void AddImages(string folder, params string[] names)
    {
        foreach (var name in names)
        {
            File.WriteAllBytes(Path.Combine(folder, name), TestImages.Png());
        }
    }

    private static int Requests(string output) => output.Split('\n').Count(line => line.StartsWith("Request ", StringComparison.Ordinal));

    [BashFact]
    public async Task Script_UploadsFilesWithAwkwardNames_InRequestsWithinTheLimit()
    {
        var (actorId, albumId) = await SeedActorAsync();
        using var temp = new TempDirectory();
        var folder = temp.AddMovieFolder("""it's a "beach", $(touch ran) 2024""");
        AddImages(folder, "beach day.png", "beach, day 1.png", "beach; day 2.PNG", "a \"quote\".png", "it's.png", "-dash.png", @"back\slash.png", "$(touch ran)`touch ran`.png", "two\nlines.png", "x;type=text.png");
        AddImages(temp.AddMovieFolder(Path.Combine(Path.GetFileName(folder), "sub.png")), "not this.png");
        File.WriteAllText(Path.Combine(folder, "notes.txt"), "no image");
        File.WriteAllBytes(Path.Combine(folder, "too, large.jpg"), new byte[(1024 * 1024) + 1]);
        File.WriteAllBytes(Path.Combine(folder, "empty.jpg"), []);

        var (exitCode, output, errors) = await RunAsync(await ScriptAsync(actorId, albumId, folder), temp);

        Assert.True(exitCode == 0, output + errors);
        // Ten files, three in a request.
        Assert.Equal(4, Requests(output));
        Assert.Contains("Uploaded 10 files, left out 2.", output, StringComparison.Ordinal);
        Assert.Contains("too, large.jpg", errors, StringComparison.Ordinal);
        Assert.Contains("empty.jpg", errors, StringComparison.Ordinal);
        Assert.Equal(Enumerable.Repeat<int?>(albumId, 10), await PhotoAlbumsAsync(actorId));
        Assert.False(File.Exists(Path.Combine(temp.Path, "ran")));
    }

    [BashFact]
    public async Task Script_WithoutAnAlbum_AndWithASmallRequestLimit_SplitsByBytes()
    {
        var (actorId, _) = await SeedActorAsync();
        using var temp = new TempDirectory();
        var folder = temp.AddMovieFolder("photos");
        AddImages(folder, "1.png", "2.png", "3.png");
        var size = new FileInfo(Path.Combine(folder, "1.png")).Length;
        var script = Regex.Replace(await ScriptAsync(actorId, null, folder), "max_request=[0-9]+", $"max_request={1024 + (2 * (size + 1024))}");

        var (exitCode, output, errors) = await RunAsync(script, temp);

        Assert.True(exitCode == 0, output + errors);
        Assert.Equal(2, Requests(output));
        Assert.Equal([null, null, null], await PhotoAlbumsAsync(actorId));
    }

    [BashFact]
    public async Task Script_StopsAtTheFirstRequestThatFails_AndNamesIt()
    {
        var (actorId, _) = await SeedActorAsync();
        using var temp = new TempDirectory();
        var folder = temp.AddMovieFolder("photos");
        AddImages(folder, "1.png", "2.png", "3.png", "4.png", "6.png", "7.png");
        File.WriteAllText(Path.Combine(folder, "5.png"), "no image");
        // Over the limit for an image, which a clip isn't held to. Its request is never sent.
        File.WriteAllBytes(Path.Combine(folder, "8.MP4"), new byte[(1024 * 1024) + 1]);

        var (exitCode, output, errors) = await RunAsync(await ScriptAsync(actorId, null, folder), temp);

        Assert.Equal(1, exitCode);
        Assert.Equal(2, Requests(output));
        Assert.Contains("Request 2: files 4 to 6 of 8", output, StringComparison.Ordinal);
        Assert.DoesNotContain("Left out", errors, StringComparison.Ordinal);
        Assert.Contains("HTTP status 422", errors, StringComparison.Ordinal);
        Assert.Contains($"Uploaded before it: 3 files, up to {folder}/3.png", errors, StringComparison.Ordinal);
        Assert.Contains($"Request 2 failed. Its files go from {folder}/4.png\nto {folder}/6.png\n", errors, StringComparison.Ordinal);
        Assert.Equal(3, (await PhotoAlbumsAsync(actorId)).Count);
    }

    [BashFact]
    public async Task Script_WithoutTheKeyOrWithAWrongOne_UploadsNothing()
    {
        var (actorId, _) = await SeedActorAsync();
        using var temp = new TempDirectory();
        var folder = temp.AddMovieFolder("photos");
        AddImages(folder, "1.png");
        var script = await ScriptAsync(actorId, null, folder);

        var none = await RunAsync(script, temp, key: null);
        var wrong = await RunAsync(script, temp, key: "wrong-key");

        Assert.Equal((1, 0), (none.ExitCode, Requests(none.Output)));
        Assert.Contains("JAVBUDDY_API_KEY is not set", none.Errors, StringComparison.Ordinal);
        Assert.Equal(1, wrong.ExitCode);
        Assert.Contains("HTTP status 401", wrong.Errors, StringComparison.Ordinal);
        Assert.Empty(await PhotoAlbumsAsync(actorId));
    }
}
