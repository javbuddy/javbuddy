using Javbuddy.Data;
using Javbuddy.Services.Common;
using Javbuddy.Services.LocalLibrary;
using Javbuddy.Services.MediaInfo;
using Javbuddy.Services.SceneMedia;
using Javbuddy.Services.Trickplay;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Javbuddy.Tests.TestSupport;

/// <summary>The local library's services in one, so a test sets up and checks a single library wherever the code under
/// test takes one or more of them: a substitute, or the real <see cref="TestLocalLibrary"/> over a temp folder.</summary>
public interface ITestLocalLibrary : ILibraryFolderResolver, ILocalNfoStore, ILocalLibraryClient, IMovieLocalRefreshService;

public static class TestLocalLibraryRegistration
{
    /// <summary>Makes a substitute report these folders as unreachable, whichever movies it is asked for, and none that can't be
    /// read.</summary>
    public static void SetUnreachableFolders(this ILibraryFolderResolver library, params List<string> folders)
    {
        library.GetUnreachableFoldersAsync(Arg.Any<CancellationToken>()).Returns(folders);
        library.GetUnreachableFoldersAsync(Arg.Any<IReadOnlyCollection<MovieLocation>>(), Arg.Any<CancellationToken>()).Returns(folders);
        library.ListUnreadableFoldersAsync(Arg.Any<CancellationToken>()).Returns([]);
    }

    public static IServiceCollection AddLocalLibrary(this IServiceCollection services, ITestLocalLibrary library) => services
        .AddSingleton<ILibraryFolderResolver>(library)
        .AddSingleton<ILocalNfoStore>(library)
        .AddSingleton<ILocalLibraryClient>(library)
        .AddSingleton<IMovieLocalRefreshService>(library);
}

/// <summary>The real services, wired to each other as <c>ServiceRegistration</c> does.</summary>
public sealed class TestLocalLibrary : ITestLocalLibrary
{
    private readonly LibraryFolderResolver folders;
    private readonly LocalNfoStore nfo;
    private readonly LocalLibraryClient client;
    private readonly MovieLocalRefreshService refresh;

    public TestLocalLibrary(
        IDbContextFactory<AppDbContext> dbFactory,
        IConfiguration configuration,
        LibraryFolderIndexCache folderIndexes,
        IMediaInfoProber mediaInfoProber,
        ITrickplayTrigger? trickplayTrigger = null,
        IMainVideoChangeHandler? mainVideoChanged = null,
        LocalLibraryRootPathsCache? rootPathsCache = null)
    {
        folders = new LibraryFolderResolver(dbFactory, configuration, folderIndexes, rootPathsCache ?? new LocalLibraryRootPathsCache());
        nfo = new LocalNfoStore(folders, NullLogger<LocalNfoStore>.Instance);
        client = new LocalLibraryClient(folders, nfo, mediaInfoProber, NullLogger<LocalLibraryClient>.Instance);
        refresh = new MovieLocalRefreshService(
            dbFactory, folders, client, mediaInfoProber, NullLogger<MovieLocalRefreshService>.Instance,
            trickplayTrigger ?? Substitute.For<ITrickplayTrigger>(), mainVideoChanged ?? Substitute.For<IMainVideoChangeHandler>(),
            TimeProvider.System);
    }

    /// <summary>The library in this root folder, set the way an environment variable sets it. The prober is a bare
    /// substitute unless the test brings one.</summary>
    public static TestLocalLibrary Over(
        IDbContextFactory<AppDbContext> dbFactory, string root, IMediaInfoProber? mediaInfoProber = null,
        ITrickplayTrigger? trickplayTrigger = null, IMainVideoChangeHandler? mainVideoChanged = null) =>
        Over(dbFactory, [root], mediaInfoProber, trickplayTrigger, mainVideoChanged);

    /// <summary>The library in several root folders, in this order.</summary>
    public static TestLocalLibrary Over(
        IDbContextFactory<AppDbContext> dbFactory, IReadOnlyList<string> roots, IMediaInfoProber? mediaInfoProber = null,
        ITrickplayTrigger? trickplayTrigger = null, IMainVideoChangeHandler? mainVideoChanged = null)
    {
        var configuration = TestConfig.Of(roots.Select((root, i) => KeyValuePair.Create($"LocalLibrary:RootPaths:{i}", (string?)root)));
        return new TestLocalLibrary(
            dbFactory, configuration, TestServices.LibraryFolderIndexCache(), mediaInfoProber ?? Substitute.For<IMediaInfoProber>(),
            trickplayTrigger, mainVideoChanged);
    }

    public Task<List<string>> GetRootPathsAsync(CancellationToken ct = default) => folders.GetRootPathsAsync(ct);
    public Task<bool> AnyRootReachableAsync(CancellationToken ct = default) => folders.AnyRootReachableAsync(ct);
    public Task<List<string>> GetUnreachableFoldersAsync(CancellationToken ct = default) => folders.GetUnreachableFoldersAsync(ct);
    public Task<List<string>> GetUnreachableFoldersAsync(IReadOnlyCollection<MovieLocation> movies, CancellationToken ct = default) => folders.GetUnreachableFoldersAsync(movies, ct);
    public Task<List<LibraryMovieFolder>> ListMovieFoldersAsync(CancellationToken ct = default) => folders.ListMovieFoldersAsync(ct);
    public Task<List<string>> ListUnreadableFoldersAsync(CancellationToken ct = default) => folders.ListUnreadableFoldersAsync(ct);
    public Task<string?> ResolveRootForCodeAsync(string code, CancellationToken ct = default) => folders.ResolveRootForCodeAsync(code, ct);
    public Task<string?> ResolveMovieFolderPathAsync(string code, CancellationToken ct = default) => folders.ResolveMovieFolderPathAsync(code, ct);
    public Task<(string? Root, string? Folder)> ResolveMovieFolderWithRootAsync(string code, CancellationToken ct = default) => folders.ResolveMovieFolderWithRootAsync(code, ct);
    public IDisposable HoldFolderIndexes() => folders.HoldFolderIndexes();
    public void ForgetFolderIndexes() => folders.ForgetFolderIndexes();

    public Task<string?> GetRawNfoAsync(string code, CancellationToken ct = default) => nfo.GetRawNfoAsync(code, ct);
    public Task<bool> CreateNfoAsync(string code, string content, CancellationToken ct = default) => nfo.CreateNfoAsync(code, content, ct);
    public Task<ConditionalNfoSaveResult> SaveRawNfoIfUnchangedAsync(string code, string expectedContent, string content, CancellationToken ct = default) => nfo.SaveRawNfoIfUnchangedAsync(code, expectedContent, content, ct);
    public Task<List<LocalActorMetadata>> GetMovieActorsAsync(string code, CancellationToken ct = default) => nfo.GetMovieActorsAsync(code, ct);
    public Task<string?> ResolveNfoFilePathAsync(string code, CancellationToken ct = default) => nfo.ResolveNfoFilePathAsync(code, ct);
    public Task<bool> MayHaveUnseenNfoAsync(MovieLocation movie, Func<Task<UnreachableFolders>> unreachableFolders, CancellationToken ct = default) => nfo.MayHaveUnseenNfoAsync(movie, unreachableFolders, ct);
    public Task<UnreachableFolders> FindUnreachableFoldersAsync(MovieLocation? movie, CancellationToken ct = default) => nfo.FindUnreachableFoldersAsync(movie, ct);

    public Task<LocalLookupResult> TryGetMetadataAsync(string code, CancellationToken ct = default, bool includeMediaInfo = true) => client.TryGetMetadataAsync(code, ct, includeMediaInfo);
    public Task<string?> ResolveLiveLocalFilePathAsync(string code, string fileName, CancellationToken ct = default) => client.ResolveLiveLocalFilePathAsync(code, fileName, ct);
    public Task<string?> ResolveFirstExistingLocalFilePathAsync(string code, IReadOnlyList<string> fileNames, CancellationToken ct = default) => client.ResolveFirstExistingLocalFilePathAsync(code, fileNames, ct);
    public Task<List<string>> ListExtraFanartFileNamesAsync(string code, CancellationToken ct = default) => client.ListExtraFanartFileNamesAsync(code, ct);
    public Task<string?> ResolveLiveExtraFanartFilePathAsync(string code, string fileName, CancellationToken ct = default) => client.ResolveLiveExtraFanartFilePathAsync(code, fileName, ct);
    public Task<string?> ResolveExtraFanartFilePathAsync(string code, int index, CancellationToken ct = default) => client.ResolveExtraFanartFilePathAsync(code, index, ct);
    public Task<string?> ResolveActorImagePathAsync(string code, string actorName, CancellationToken ct = default) => client.ResolveActorImagePathAsync(code, actorName, ct);
    public Task<string?> ResolveActorImagePathAsync(string code, IReadOnlyList<string> candidateNames, CancellationToken ct = default) => client.ResolveActorImagePathAsync(code, candidateNames, ct);

    public Task<OperationResult> RefreshLocalMetadataAsync(int movieId, CancellationToken ct = default) => refresh.RefreshLocalMetadataAsync(movieId, ct);
    public Task<OperationResult> RefreshMediaInfoOnlyAsync(int movieId, CancellationToken ct = default) => refresh.RefreshMediaInfoOnlyAsync(movieId, ct);
    public Task<OperationResult> SyncImagesSignatureAsync(int movieId, CancellationToken ct = default) => refresh.SyncImagesSignatureAsync(movieId, ct);
    public Task<OperationResult> RefreshFolderStateAsync(int movieId, CancellationToken ct = default) => refresh.RefreshFolderStateAsync(movieId, ct);
}
