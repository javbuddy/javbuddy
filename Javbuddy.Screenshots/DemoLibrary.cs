using System.Xml.Linq;

namespace Javbuddy.Screenshots;

/// <summary>The demo library as folders on disk, which the app then scans like a real one.</summary>
internal sealed class DemoLibrary(string workFolder)
{
    public string MoviesRoot { get; } = Path.Combine(workFolder, "library", "jav");
    public string VrRoot { get; } = Path.Combine(workFolder, "library", "vr");

    public string FolderOf(DemoMovie movie) => Path.Combine(movie.IsVr ? VrRoot : MoviesRoot, movie.Code);
    public string NfoOf(DemoMovie movie) => Path.Combine(FolderOf(movie), movie.Code + ".nfo");

    /// <summary>Writes everything but the videos anew; those of an earlier run are used again, since they take minutes.</summary>
    public async Task WriteAsync()
    {
        foreach (var root in new[] { MoviesRoot, VrRoot })
        {
            Directory.CreateDirectory(root);
            foreach (var folder in Directory.GetDirectories(root).Where(f => DemoData.Owned.All(m => FolderOf(m) != f))) Directory.Delete(folder, recursive: true);
        }

        var done = 0;
        await Parallel.ForEachAsync(DemoData.Owned, new ParallelOptions { MaxDegreeOfParallelism = 3 }, async (movie, ct) =>
        {
            var folder = Directory.CreateDirectory(FolderOf(movie)).FullName;
            await File.WriteAllBytesAsync(Path.Combine(folder, "poster.jpg"), DemoArt.Poster(movie), ct);
            await File.WriteAllBytesAsync(Path.Combine(folder, "fanart.jpg"), DemoArt.Fanart(movie), ct);
            if (movie.Code is DemoData.Featured or DemoData.SceneRemoval or DemoData.NfoConflict)
            {
                var stills = Directory.CreateDirectory(Path.Combine(folder, "extrafanart")).FullName;
                for (var i = 1; i <= 8; i++) await File.WriteAllBytesAsync(Path.Combine(stills, $"fanart{i}.jpg"), DemoArt.Still(movie, i), ct);
            }
            Nfo(movie).Save(NfoOf(movie));
            await DemoVideos.CreateAsync(movie, Path.Combine(folder, movie.Code + ".webm"), workFolder);
            if (Interlocked.Increment(ref done) % 20 == 0) Console.WriteLine($"  {done} of {DemoData.Owned.Count} movies");
        });
    }

    public static XDocument Nfo(DemoMovie movie) => new(new XElement("movie",
        new XElement("title", movie.Title),
        new XElement("id", movie.Code),
        new XElement("plot", "A made-up movie for Javbuddy's documentation."),
        new XElement("runtime", movie.Minutes),
        new XElement("year", movie.Released.Year),
        new XElement("releasedate", movie.Released.ToString("yyyy-MM-dd")),
        new XElement("studio", movie.Studio.Name),
        new XElement("label", movie.Studio.Name),
        movie.Genres.Select(g => new XElement("genre", g)),
        movie.Cast.Select(a => new XElement("actor", new XElement("name", a.Name)))));
}
