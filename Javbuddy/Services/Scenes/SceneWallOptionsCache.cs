using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Movies;

namespace Javbuddy.Services.Scenes;

/// <summary>Keeps the last <see cref="SceneWallOptions"/> of each of the Scenes page's views (about ten aggregate queries
/// each), so a page visit, a view switch and an API call don't each compute them. Dropped like
/// <see cref="MovieLibraryOptionsCache"/>: by <see cref="MovieChangeNotifier"/>, and by
/// <see cref="LibraryFacetsInvalidationInterceptor"/> after a write to a row the options read. The short lifetime covers
/// what neither sees: the actor ages, which move with the date, raw SQL, and the plays behind the Watched bounds. Singleton.</summary>
public sealed class SceneWallOptionsCache : IDisposable
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(30);

    private readonly MovieChangeNotifier changeNotifier;

    public SceneWallOptionsCache(TimeProvider timeProvider, MovieChangeNotifier changeNotifier)
    {
        this.changeNotifier = changeNotifier;
        Scenes = new SharedLoadCache<SceneWallOptions>(timeProvider, Lifetime);
        ScenesWithHidden = new SharedLoadCache<SceneWallOptions>(timeProvider, Lifetime);
        Highlights = new SharedLoadCache<SceneWallOptions>(timeProvider, Lifetime);
        Apexes = new SharedLoadCache<SceneWallOptions>(timeProvider, Lifetime);
        changeNotifier.Changed += Invalidate;
    }

    public SharedLoadCache<SceneWallOptions> Scenes { get; }

    /// <summary>What the scene view offers with "Show hidden scenes" on.</summary>
    public SharedLoadCache<SceneWallOptions> ScenesWithHidden { get; }

    public SharedLoadCache<SceneWallOptions> Highlights { get; }

    public SharedLoadCache<SceneWallOptions> Apexes { get; }

    /// <summary>Drops the options of every view: most writes change more than one.</summary>
    public void Invalidate()
    {
        Scenes.Invalidate();
        ScenesWithHidden.Invalidate();
        Highlights.Invalidate();
        Apexes.Invalidate();
    }

    public void Dispose() => changeNotifier.Changed -= Invalidate;
}
