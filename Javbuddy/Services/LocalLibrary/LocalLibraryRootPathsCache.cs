namespace Javbuddy.Services.LocalLibrary;

/// <summary>The library roots saved on the Connections page, kept in memory: the media worker resolves every clip's
/// video file through them. Saving the Local Library settings invalidates it. Roots set in the environment are not
/// kept here.</summary>
public sealed class LocalLibraryRootPathsCache
{
    private readonly Lock gate = new();
    private IReadOnlyList<string>? paths;
    private int version;

    public async Task<List<string>> GetAsync(Func<Task<List<string>>> load)
    {
        int loadingVersion;
        lock (gate)
        {
            if (paths is not null) return [.. paths];
            loadingVersion = version;
        }

        var loaded = await load();
        lock (gate)
        {
            // A read that a save overtook may hold the old roots, so it isn't kept.
            if (version == loadingVersion) paths = [.. loaded];
        }
        return loaded;
    }

    public void Invalidate()
    {
        lock (gate)
        {
            paths = null;
            version++;
        }
    }
}
