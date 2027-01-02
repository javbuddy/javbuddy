using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Jellyfin;
using Javbuddy.Services.MediaInfo;
using Javbuddy.Services.MediaServer;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Nfo;
using Javbuddy.Services.R18Dev;
using Javbuddy.Services.Tasks;
using Javbuddy.Services.Trickplay;
using Javbuddy.Tests.Services.Movies;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Javbuddy.Tests.Services.LocalLibrary;

/// <summary>The actor import refuses a name with a comma, but the movie crediting it is still added and rescanned: neither
/// creates actors.</summary>
public sealed class NfoActorNameWithACommaTests : IDisposable
{
    private readonly TestDbContextFactory factory = TestDbContextFactory.WithConnectionPerContext();
    private readonly string root = Directory.CreateTempSubdirectory("javbuddy-nfo-comma-").FullName;

    public void Dispose()
    {
        factory.Dispose();
        Directory.Delete(root, recursive: true);
    }

    [Fact]
    public async Task TheMovieIsStillAddedAndRescanned()
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, "ABC-123")).FullName;
        await File.WriteAllTextAsync(Path.Combine(folder, "ABC-123.mp4"), "video");
        await File.WriteAllTextAsync(Path.Combine(folder, "ABC-123.nfo"),
            "<movie><title>From the file</title><actor><name>Aoi Rin, Mei</name></actor><actor><name>葵；空</name></actor></movie>");
        var prober = Substitute.For<IMediaInfoProber>();
        prober.ProbeAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new MediaProbeResult { Success = true, DurationSeconds = 5400 });
        var library = TestLocalLibrary.Over(factory, root, prober);
        var nfoSync = new NfoSyncService(factory, library, NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());
        var javinizer = Substitute.For<IJavinizerClient>();
        var jellyfin = Substitute.For<IJellyfinClient>();
        jellyfin.LookupMovieAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new MediaServerLookupResult(true, [], null));
        var notifier = TestServices.MovieChangeNotifier();
        var matcher = new LibraryCodeMatcher(new R18DevLibrarySnapshotCache(factory, TimeProvider.System, notifier));

        var added = (await new MovieAddService(factory, jellyfin, library, library, library, nfoSync, javinizer, notifier, matcher, MovieAddServiceTests.NoDump(), new MovieAddLock(), new MovieAddLookups(), NullLogger<MovieAddService>.Instance, TimeProvider.System)
            .AddIfNotTrackedAsync("ABC-123")).Added!;
        Assert.True(added.MetadataFound, added.MetadataError);

        int id;
        await using (var db = await factory.CreateDbContextAsync()) id = (await db.Movies.SingleAsync()).Id;
        var rescanned = await new MovieRescanService(factory, library, library, library, library, javinizer, jellyfin, nfoSync, Substitute.For<ITrickplayTrigger>(),
            notifier, NullLogger<MovieRescanService>.Instance, TestServices.TaskActivityTracker(), TimeProvider.System).RescanAsync(id);
        Assert.True(rescanned.Success);
        await TestServices.LibraryRescanTask(factory, library, library, library, NullLogger<LibraryRescanTask>.Instance, nfoSync)
            .RunAsync(CancellationToken.None, new Progress<TaskProgress>());

        await using var verifyDb = await factory.CreateDbContextAsync();
        var movie = await verifyDb.Movies.SingleAsync();
        Assert.Equal((MovieStatus.Got, "From the file"), (movie.Status, movie.MetaTitle));
        Assert.False(await verifyDb.Actors.AnyAsync());
    }
}
