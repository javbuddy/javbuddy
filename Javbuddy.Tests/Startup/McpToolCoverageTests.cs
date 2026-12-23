using System.Text.Json;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Prowlarr;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.R18Dev;
using Javbuddy.Services.Scenes;
using Javbuddy.Startup;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using NSubstitute;

namespace Javbuddy.Tests.Startup;

/// <summary>Calls every MCP tool that is on by default over the real app: each read tool once, its structured content
/// checked against its own output schema, and each write tool once that works and once that is refused. A tool added
/// without a case here fails <see cref="ReadTools_AnswerWhatTheirOutputSchemaDescribes"/> or
/// <see cref="WriteTools_WorkAndRefuse"/>. (The destructive tools are covered by
/// <see cref="McpEndpointsTests"/>.)</summary>
public sealed class McpToolCoverageTests(McpToolsAppFactory factory) : IClassFixture<McpToolsAppFactory>
{
    public static TheoryData<string> ReadTools => new(McpEndpointsTests.ExpectedTools.Where(t => t.Value.ReadOnly).Select(t => t.Key));

    public static TheoryData<string> WriteTools => new(McpEndpointsTests.ExpectedTools.Where(t => !t.Value.ReadOnly).Select(t => t.Key));

    private static int sequence;

    /// <summary>A code no other test uses; the class shares one app and database.</summary>
    private static string NextCode() => $"MCPC-{Interlocked.Increment(ref sequence) + 100}";

    private sealed record Library(
        int MovieId, string Code, int FileId, int ActorId, string ActorName, int TagId, int CandidateId, int PhotoId, int AlbumId);

    // ---- reads ----

    [Theory]
    [MemberData(nameof(ReadTools))]
    public async Task ReadTools_AnswerWhatTheirOutputSchemaDescribes(string tool)
    {
        var library = await SeedLibraryAsync();
        ArrangeIntegrations(library.Code);
        await using var client = await ConnectAsync();
        var args = ReadArguments(library)[tool];

        var schema = (await client.ListToolsAsync(cancellationToken: CancellationToken.None))
            .Single(t => t.Name == tool).ProtocolTool.OutputSchema!.Value;
        var content = Structured(await CallAsync(client, tool, args));

        AssertMatchesSchema(schema, schema, content, tool);
    }

    private static Dictionary<string, Dictionary<string, object?>> ReadArguments(Library l) => new()
    {
        ["search_library"] = new() { ["query"] = l.Code },
        ["check_codes"] = new() { ["codes"] = new[] { l.Code, "MCPNONE-1" } },
        ["parse_release_title"] = new() { ["title"] = $"[Grp] {l.Code} 1080p.mp4" },
        ["lookup_movie"] = new() { ["code"] = l.Code },
        ["get_movie_nfo_status"] = new() { ["movieId"] = l.MovieId },
        ["get_disk_space"] = [],
        ["list_movies"] = new() { ["text"] = l.Code },
        ["get_movie"] = new() { ["movieId"] = l.MovieId },
        ["get_movie_clips"] = new() { ["movieId"] = l.MovieId },
        ["find_clips"] = new() { ["kind"] = "scene", ["movieId"] = l.MovieId },
        ["list_missing_movies"] = [],
        ["list_actors"] = new() { ["query"] = l.ActorName },
        ["get_actor"] = new() { ["actorId"] = l.ActorId },
        ["get_actor_missing_releases"] = new() { ["actorId"] = l.ActorId },
        ["get_actor_photos"] = new() { ["actorId"] = l.ActorId },
        ["list_tags"] = [],
        ["browse_catalog"] = [],
        ["get_catalog_release"] = new() { ["code"] = l.Code },
        ["list_discovery_candidates"] = [],
        ["get_discovery_candidate"] = new() { ["candidateId"] = l.CandidateId },
        ["get_system_status"] = [],
        ["list_tasks"] = [],
        ["fetch_movie_metadata"] = new() { ["movieId"] = l.MovieId },
        ["search_releases"] = new() { ["movieId"] = l.MovieId },
        ["get_download_queue"] = [],
        ["get_queue_status"] = [],
        ["get_download_history"] = [],
        ["get_deleted_movies"] = [],
        ["list_client_torrents"] = [],
    };

    // ---- writes ----

    /// <param name="Arguments">A call that works.</param>
    /// <param name="Refused">A call that is refused, and how its message starts.</param>
    private sealed record WriteCase(Dictionary<string, object?> Arguments, Dictionary<string, object?> Refused, string Message = "Not found:");

    [Theory]
    [MemberData(nameof(WriteTools))]
    public async Task WriteTools_WorkAndRefuse(string tool)
    {
        var library = await SeedLibraryAsync();
        ArrangeIntegrations(library.Code);
        await using var client = await ConnectAsync();
        var test = await WriteCaseAsync(tool, library, client);

        var schema = (await client.ListToolsAsync(cancellationToken: CancellationToken.None))
            .Single(t => t.Name == tool).ProtocolTool.OutputSchema!.Value;
        var content = Structured(await CallAsync(client, tool, test.Arguments));
        var refused = await CallAsync(client, tool, test.Refused);

        AssertMatchesSchema(schema, schema, content, tool);
        Assert.True(refused.IsError, $"{tool} wasn't refused: {Text(refused)}");
        Assert.StartsWith(test.Message, Text(refused));
    }

    private async Task<WriteCase> WriteCaseAsync(string tool, Library l, McpClient client)
    {
        const int Unknown = 987654;
        Dictionary<string, object?> Movie(string key, object? value) => new() { ["movieId"] = l.MovieId, [key] = value };
        Dictionary<string, object?> NoMovie(string key, object? value) => new() { ["movieId"] = Unknown, [key] = value };

        switch (tool)
        {
            case "add_movie":
                return new(new() { ["code"] = NextCode() }, new() { ["code"] = " " }, "Invalid arguments:");
            case "set_movie_status":
                return new(Movie("status", "got"), NoMovie("status", "got"));
            case "set_movie_favorite":
                return new(Movie("isFavorite", true), NoMovie("isFavorite", true));
            case "set_actor_favorite":
                return new(new() { ["actorId"] = l.ActorId, ["isFavorite"] = true }, new() { ["actorId"] = Unknown, ["isFavorite"] = true });
            case "tag_movie":
                return new(Movie("tagId", l.TagId), NoMovie("tagId", l.TagId));
            case "untag_movie":
                return new(Movie("tagId", l.TagId), Movie("tagId", Unknown));
            case "link_actor":
                var other = await SeedAsync(new Actor { FirstName = NextCode() });
                return new(new() { ["movieId"] = l.MovieId, ["actorId"] = other.Id }, new() { ["movieId"] = l.MovieId, ["actorId"] = Unknown });
            case "unlink_actor":
                return new(new() { ["movieId"] = l.MovieId, ["actorId"] = l.ActorId }, new() { ["movieId"] = Unknown, ["actorId"] = l.ActorId });
            case "update_movie_metadata":
                return new(Movie("studio", "Edited"), NoMovie("studio", "Edited"));
            case "apply_movie_metadata":
                var fetch = Structured(await CallAsync(client, "fetch_movie_metadata", new() { ["movieId"] = l.MovieId }));
                return new(
                    new() { ["fetchId"] = fetch.GetProperty("fetchId").GetString(), ["fields"] = new[] { "title" } },
                    new() { ["fetchId"] = "0123456789abcdef", ["fields"] = new[] { "title" } },
                    "Expired:");
            case "rescan_movie":
                return new(new() { ["movieId"] = l.MovieId }, new() { ["movieId"] = Unknown });
            case "bulk_update_movies":
                return new(
                    new() { ["movieIds"] = new[] { l.MovieId }, ["isFavorite"] = true },
                    new() { ["movieIds"] = Array.Empty<int>(), ["isFavorite"] = true },
                    "Invalid arguments:");
            case "set_movie_version":
                return new(
                    new() { ["movieId"] = l.MovieId, ["fileId"] = l.FileId, ["isPrimary"] = true },
                    new() { ["movieId"] = l.MovieId, ["fileId"] = Unknown, ["isPrimary"] = true });
            case "review_movie":
                return new(Movie("action", "reviewed"), NoMovie("action", "reviewed"));
            case "set_broken_bframes":
                return new(Movie("value", true), NoMovie("value", true));
            case "approve_tags":
                return new(new() { ["tagIds"] = new[] { l.TagId } }, new() { ["tagIds"] = Array.Empty<int>() }, "Invalid arguments:");
            case "update_actor":
                return new(new() { ["actorId"] = l.ActorId, ["bustCm"] = 85 }, new() { ["actorId"] = Unknown, ["bustCm"] = 85 });
            case "add_actor_alias":
                return new(new() { ["actorId"] = l.ActorId, ["name"] = NextCode() }, new() { ["actorId"] = Unknown, ["name"] = "Nobody" });
            case "remove_actor_alias":
                var added = Structured(await CallAsync(client, "add_actor_alias", new() { ["actorId"] = l.ActorId, ["name"] = NextCode() }));
                var aliasId = added.GetProperty("aliases")[0].GetProperty("id").GetInt32();
                return new(new() { ["actorId"] = l.ActorId, ["aliasId"] = aliasId }, new() { ["actorId"] = Unknown, ["aliasId"] = aliasId });
            case "create_tag":
                return new(new() { ["name"] = NextCode() }, new() { ["name"] = " " }, "Invalid arguments:");
            case "update_tag":
                return new(new() { ["tagId"] = l.TagId, ["name"] = NextCode() }, new() { ["tagId"] = Unknown, ["name"] = "Nothing" });
            case "add_actor_photo":
                return new(
                    new() { ["actorId"] = l.ActorId, ["url"] = "https://pics.example/a.png" },
                    new() { ["actorId"] = Unknown, ["url"] = "https://pics.example/a.png" });
            case "set_actor_portrait":
                return new(
                    new() { ["actorId"] = l.ActorId, ["photoId"] = l.PhotoId },
                    new() { ["actorId"] = Unknown, ["photoId"] = l.PhotoId });
            case "create_actor_album":
                return new(new() { ["actorId"] = l.ActorId, ["name"] = NextCode() }, new() { ["actorId"] = Unknown, ["name"] = "Nothing" });
            case "rename_actor_album":
                return new(
                    new() { ["actorId"] = l.ActorId, ["albumId"] = l.AlbumId, ["name"] = NextCode() },
                    new() { ["actorId"] = l.ActorId, ["albumId"] = Unknown, ["name"] = "Nothing" });
            case "move_actor_photo":
                return new(
                    new() { ["actorId"] = l.ActorId, ["photoId"] = l.PhotoId, ["albumId"] = l.AlbumId },
                    new() { ["actorId"] = l.ActorId, ["photoId"] = Unknown, ["albumId"] = l.AlbumId });
            case "run_task":
                return new(new() { ["slug"] = "database-backup" }, new() { ["slug"] = "no-such-task" });
            case "add_discovery_candidate":
            case "dismiss_discovery_candidate":
                return new(new() { ["candidateId"] = l.CandidateId }, new() { ["candidateId"] = Unknown });
            case "take_over_torrent":
                return new(new() { ["hash"] = Hash(l.Code), ["code"] = l.Code }, new() { ["hash"] = Hash(l.Code), ["code"] = " " }, "Invalid arguments:");
            default:
                throw new InvalidOperationException($"{tool} has no case in {nameof(McpToolCoverageTests)}; add one.");
        }
    }

    // ---- the mapping the tools do themselves ----

    [Fact]
    public async Task SetMovieVersion_MapsFlatToNoVrFormat_DetectVr_AndContentType()
    {
        var library = await SeedLibraryAsync();
        await using var client = await ConnectAsync();
        Dictionary<string, object?> Args(params (string Key, object? Value)[] edits)
        {
            var args = new Dictionary<string, object?> { ["movieId"] = library.MovieId, ["fileId"] = library.FileId };
            foreach (var (key, value) in edits) args[key] = value;
            return args;
        }
        Task<MovieFile> FileAsync() => ReadAsync(db => db.MovieFiles.AsNoTracking().SingleAsync(f => f.Id == library.FileId));

        Structured(await CallAsync(client, "set_movie_version", Args(("vrType", "VR180 SBS"), ("contentType", "uncensored"))));
        var vr = await FileAsync();
        Structured(await CallAsync(client, "set_movie_version", Args(("vrType", " Flat "))));
        var flat = await FileAsync();
        var both = await CallAsync(client, "set_movie_version", Args(("vrType", "3D SBS"), ("detectVr", true)));
        Structured(await CallAsync(client, "set_movie_version", Args(("detectVr", true))));
        var detected = await FileAsync();

        Assert.Equal(("VR180 SBS", true, MovieContentType.Uncensored), (vr.VrType, vr.VrTypePinned, vr.ContentType));
        Assert.Equal((null, true, MovieContentType.Uncensored), (flat.VrType, flat.VrTypePinned, flat.ContentType));
        Assert.StartsWith("Invalid arguments:", Text(both));
        Assert.False(detected.VrTypePinned);
    }

    [Fact]
    public async Task ApplyMovieMetadata_NamesTheAppliedFieldsInCamelCase_WithTheirNewValues()
    {
        var library = await SeedLibraryAsync();
        ArrangeIntegrations(library.Code);
        await using var client = await ConnectAsync();

        var fetch = Structured(await CallAsync(client, "fetch_movie_metadata", new() { ["movieId"] = library.MovieId }));
        var applied = Structured(await CallAsync(client, "apply_movie_metadata", new()
        {
            ["fetchId"] = fetch.GetProperty("fetchId").GetString(),
            ["fields"] = new[] { "originalTitle", "releaseDate", "studio" },
        }));

        var fields = applied.GetProperty("fields");
        Assert.Equal(["originalTitle", "releaseDate", "studio"], fields.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal("取得した題名", fields.GetProperty("originalTitle").GetString());
        Assert.Equal("2024-05-01", fields.GetProperty("releaseDate").GetString());
        Assert.Equal("Scraped Studio", fields.GetProperty("studio").GetString());
        Assert.Equal(library.Code, applied.GetProperty("movie").GetProperty("code").GetString());
    }

    [Fact]
    public async Task LinkActor_ThenUnlinkActor_ChangesTheCast()
    {
        var library = await SeedLibraryAsync();
        var actor = await SeedAsync(new Actor { FirstName = "Linked", LastName = NextCode() });
        await using var client = await ConnectAsync();
        var args = new Dictionary<string, object?> { ["movieId"] = library.MovieId, ["actorId"] = actor.Id };
        static IEnumerable<int?> CastIds(JsonElement movie) =>
            movie.GetProperty("cast").EnumerateArray().Select(c => c.GetProperty("actorId") is { ValueKind: JsonValueKind.Number } id ? id.GetInt32() : (int?)null);

        var linked = Structured(await CallAsync(client, "link_actor", args));
        var unlinked = Structured(await CallAsync(client, "unlink_actor", args));

        Assert.Contains(actor.Id, CastIds(linked));
        Assert.DoesNotContain(actor.Id, CastIds(unlinked));
    }

    [Fact]
    public async Task CheckCodes_AnswersEachCodeInOrder_MatchingFuzzily()
    {
        var library = await SeedLibraryAsync();
        await using var client = await ConnectAsync();
        var fuzzy = library.Code.ToLowerInvariant().Replace("-", "00", StringComparison.Ordinal);

        var items = Structured(await CallAsync(client, "check_codes", new() { ["codes"] = new[] { "MCPNONE-9", fuzzy } }))
            .GetProperty("items").EnumerateArray().ToList();

        Assert.Equal(["untracked", "got"], items.Select(i => i.GetProperty("status").GetString()));
        Assert.Equal(library.Code, items[1].GetProperty("matchedCode").GetString());
    }

    [Fact]
    public async Task LookupMovie_FromTheCatalog_SaysTheLibraryDoesNotHaveIt_AndWritesNothing()
    {
        ArrangeIntegrations("MCPLOOK-1");
        await using var client = await ConnectAsync();

        var found = Structured(await CallAsync(client, "lookup_movie", new() { ["code"] = "MCPLOOK-1" }));

        Assert.Equal("Catalog title", found.GetProperty("title").GetString());
        Assert.False(found.GetProperty("tracked").GetBoolean());
        Assert.False(await ReadAsync(db => db.Movies.AnyAsync(m => m.Code == "MCPLOOK-1")));
    }

    [Fact]
    public async Task BrowseCatalog_PassesItsArgumentsToTheCatalog()
    {
        ArrangeIntegrations("MCPBRW-1");
        await using var client = await ConnectAsync();

        var page = Structured(await CallAsync(client, "browse_catalog", new()
        {
            ["query"] = "mcpbrw",
            ["codePrefix"] = "MCPBRW",
            ["studio"] = "Prestige",
            ["genre"] = "Drama",
            ["yearFrom"] = 2020,
            ["yearTo"] = 2021,
            ["status"] = "untracked",
            ["vr"] = "exclude",
            ["compilation"] = "only",
            ["includeDeleted"] = true,
            ["skip"] = 3,
            ["take"] = 2,
        }));

        Assert.Equal(3, page.GetProperty("skip").GetInt32());
        await factory.Browse.Received().BrowseRangeAsync(
            Arg.Is<R18DevCatalogFilter>(f => f.SearchText == "mcpbrw" && f.CodePrefix == "MCPBRW" && f.Studios.Single() == "Prestige"
                && f.Genres.Single() == "Drama" && f.YearFrom == 2020 && f.YearTo == 2021 && f.Status == R18DevCatalogStatus.Untracked
                && f.Vr == R18DevCatalogFlag.Exclude && f.Compilation == R18DevCatalogFlag.Only && !f.HidePreviouslyDeleted),
            3, 2, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task TakeOverTorrent_QueuesAFinishedTorrentForTheMovie()
    {
        var library = await SeedLibraryAsync();
        ArrangeIntegrations(library.Code);
        await using var client = await ConnectAsync();

        var item = Structured(await CallAsync(client, "take_over_torrent", new() { ["hash"] = Hash(library.Code), ["code"] = library.Code }));

        Assert.Equal(library.MovieId, item.GetProperty("movieId").GetInt32());
        Assert.True(item.GetProperty("addedOutsideJavbuddy").GetBoolean());
        await factory.QBittorrent.DidNotReceiveWithAnyArgs().DeleteTorrentAsync(default!, default, default);
    }

    [Fact]
    public async Task RescanMovie_AppliesWhatJavinizerFinds()
    {
        var movie = await SeedAsync(new Movie { Code = NextCode() });
        ArrangeIntegrations(movie.Code!);
        await using var client = await ConnectAsync();

        var rescan = Structured(await CallAsync(client, "rescan_movie", new() { ["movieId"] = movie.Id }));

        Assert.True(rescan.GetProperty("externalMetadataApplied").GetBoolean());
        Assert.Equal("Scraped Studio", await ReadAsync(db => db.Movies.Where(m => m.Id == movie.Id).Select(m => m.MetaStudio).SingleAsync()));
    }

    [Fact]
    public async Task ActorPictures_FromAUrl_JoinTheGalleryAndSetThePortrait()
    {
        var actor = await SeedAsync(new Actor { FirstName = "Url", LastName = NextCode() });
        await using var client = await ConnectAsync();

        var added = Structured(await CallAsync(client, "add_actor_photo", new() { ["actorId"] = actor.Id, ["url"] = "https://pics.example/a.png" }));
        var portrait = await CallAsync(client, "set_actor_portrait", new() { ["actorId"] = actor.Id, ["url"] = "https://pics.example/b.png" });
        var gallery = Structured(await CallAsync(client, "get_actor_photos", new() { ["actorId"] = actor.Id }));

        var photo = Assert.Single(added.GetProperty("photos").EnumerateArray());
        Assert.True(portrait.IsError is not true, Text(portrait));
        Assert.Equal(photo.GetProperty("id").GetInt32(), Assert.Single(gallery.GetProperty("photos").GetProperty("items").EnumerateArray()).GetProperty("id").GetInt32());
    }

    // ---- helpers ----

    // A torrent already taken over answers with its existing download, so each movie has its own.
    private static string Hash(string code) => $"hash-{code}";

    /// <summary>A movie with metadata, a video version, a tag, a cast member, a scene, highlight and apex; that actor's
    /// gallery photo and album; and a discovered release.</summary>
    private async Task<Library> SeedLibraryAsync()
    {
        var code = NextCode();
        var actor = new Actor { FirstName = "Cover", LastName = code };
        var tag = new Tag { Name = $"Tag {code}" };
        var movie = new Movie { Code = code, MetaTitle = $"Title {code}", Status = MovieStatus.Got, MediaDurationSeconds = 600 };
        movie.MovieFiles.Add(new MovieFile { FileName = $"{code}.mp4", IsPrimary = true });
        var candidate = new DiscoveredMovieCandidate { Code = NextCode(), Title = "Found", Studio = "Studio", SourceName = "Source" };
        await SeedAsync(actor);
        await SeedAsync(tag);
        await SeedAsync(movie);
        await SeedAsync(candidate);
        await SeedAsync(new MovieActor { MovieId = movie.Id, ActorId = actor.Id });
        // One wanted movie, one finished and one queued download, and one deletion, so no list read is empty.
        var wanted = await SeedAsync(new Movie { Code = NextCode(), Status = MovieStatus.Missing });
        await SeedAsync(new TorrentDownload { MovieId = wanted.Id, MovieCode = wanted.Code!, ReleaseTitle = "queued" });
        await SeedAsync(new TorrentDownload { MovieId = movie.Id, MovieCode = code, ReleaseTitle = "sorted", SortedAt = DateTime.UtcNow });
        await SeedAsync(new DeletedMovie { Code = NextCode(), NormalizedCode = NextCode() });

        using var scope = factory.Services.CreateScope();
        var scenes = scope.ServiceProvider.GetRequiredService<IMovieSceneService>();
        await scenes.AddSceneAsync(movie.Id, 0, 100, "Intro");
        await scope.ServiceProvider.GetRequiredService<IMovieHighlightService>().AddHighlightAsync(movie.Id, 10, 20, "Kiss");
        await scope.ServiceProvider.GetRequiredService<IMovieApexService>().AddApexAsync(movie.Id, 15, []);
        var photos = scope.ServiceProvider.GetRequiredService<IActorPhotoService>();
        Assert.True((await photos.UploadAsync(actor.Id, [ActorPhotoApiEndpointsTests.Png()], null)).Success);
        var photoId = (await photos.GetGalleryAsync(actor.Id)).Photos.Single().Id;
        await using var client = await ConnectAsync();
        var album = Structured(await CallAsync(client, "create_actor_album", new() { ["actorId"] = actor.Id, ["name"] = "Seeded" }));
        return new Library(
            movie.Id, code, movie.MovieFiles.Single().Id, actor.Id, actor.DisplayName, tag.Id, candidate.Id, photoId, album.GetProperty("id").GetInt32());
    }

    /// <summary>What javinizer-go, Prowlarr, qBittorrent and the r18.dev catalog answer about
    /// <paramref name="code"/>.</summary>
    private void ArrangeIntegrations(string code)
    {
        factory.Javinizer.GetBaseUrlAsync(Arg.Any<CancellationToken>()).Returns("http://javinizer.test");
        factory.Javinizer.ScrapeAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new JavinizerScrapeResult(true,
            new MovieViewDto { Id = code, Title = "Scraped Title", OriginalTitle = "取得した題名", Maker = "Scraped Studio", ReleaseDate = new DateTime(2024, 5, 1) }, null));

        factory.Prowlarr.GetBaseUrlAsync(Arg.Any<CancellationToken>()).Returns("http://prowlarr.test");
        factory.Prowlarr.GetDisabledIndexersAsync(Arg.Any<CancellationToken>()).Returns([new ProwlarrDisabledIndexer(9, "Off")]);
        factory.Prowlarr.SearchAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new ProwlarrSearchResult(true,
            [new ReleaseResourceDto { Title = $"{code} 1080p", Indexer = "Nyaa", Seeders = 9, MagnetUrl = "magnet:?xt=urn:btih:mcpcover" }], null));

        var torrents = new QBittorrentTorrentsResult(true,
            [new QBittorrentTorrentDto { Hash = Hash(code), Name = $"{code}.mp4", Progress = 1, State = "stalledUP", Size = 100, AddedOn = 1 }]);
        factory.QBittorrent.GetBaseUrlAsync(Arg.Any<CancellationToken>()).Returns("http://qbittorrent.test");
        factory.QBittorrent.GetTorrentsAsync(Arg.Any<CancellationToken>()).Returns(torrents);
        factory.QBittorrent.GetAllTorrentsAsync(Arg.Any<CancellationToken>()).Returns(torrents);
        factory.QBittorrent.GetTorrentsByHashAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>()).Returns(torrents);

        var row = new R18DevReleaseRow(
            new R18DevFilmographyEntry("MCPCAT-1", "Catalog row", null, new DateOnly(2021, 1, 2), "https://pics.example/x.jpg"),
            "missing", "Missing", "/movies/MCPCAT-1", "MCPCAT1");
        factory.Browse.GetStateAsync(Arg.Any<CancellationToken>()).Returns(new R18DevCatalogState(true, R18DevCatalogAvailability.Ready));
        factory.Browse.CountAsync(default!, default).ReturnsForAnyArgs(new R18DevCatalogCounts(10, 10, 0, 0));
        factory.Browse.BrowseRangeAsync(default!, default, default, default).ReturnsForAnyArgs(
            new R18DevReleaseBrowseResult(true, R18DevCatalogAvailability.Ready, [row]));
        factory.Browse.GetPreviewAsync(code, Arg.Any<CancellationToken>()).Returns(new R18DevMovieDetail(
            code, "Catalog title", null, null, null, 120, new DateOnly(2021, 5, 1), null, "Prestige", null, null, null, ["Actress One"], ["Genre"], null, []));
        factory.Filmography.GetFilmographyAsync(default, default!, default, default).ReturnsForAnyArgs(new ActorFilmographyResult(true, 1, [row]));
    }

    private async Task<McpClient> ConnectAsync()
    {
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions
            {
                Endpoint = new Uri(factory.Server.BaseAddress, McpEndpoints.Route),
                TransportMode = HttpTransportMode.StreamableHttp,
                AdditionalHeaders = new Dictionary<string, string> { ["X-Api-Key"] = ApiAppFactory.Key },
            },
            factory.CreateClient(),
            loggerFactory: null,
            ownsHttpClient: true);
        return await McpClient.CreateAsync(transport, cancellationToken: CancellationToken.None);
    }

    private async Task<T> SeedAsync<T>(T entity) where T : class
    {
        var dbFactory = factory.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using (var db = await dbFactory.CreateDbContextAsync())
        {
            db.Add(entity);
            await db.SaveChangesAsync();
        }
        factory.Services.GetRequiredService<R18DevLibrarySnapshotCache>().Invalidate();
        return entity;
    }

    private async Task<T> ReadAsync<T>(Func<AppDbContext, Task<T>> read)
    {
        var dbFactory = factory.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var db = await dbFactory.CreateDbContextAsync();
        return await read(db);
    }

    private static async Task<CallToolResult> CallAsync(McpClient client, string tool, Dictionary<string, object?> args) =>
        await client.CallToolAsync(tool, args, cancellationToken: CancellationToken.None);

    private static string Text(CallToolResult result) => Assert.IsType<TextContentBlock>(result.Content[0]).Text;

    private static JsonElement Structured(CallToolResult result)
    {
        Assert.True(result.IsError is not true, Text(result));
        return Assert.IsType<JsonElement>(result.StructuredContent);
    }

    /// <summary>The parts of JSON Schema the SDK writes: type, enum, properties, required, items and $ref. A
    /// property the schema doesn't name is a mismatch too, unless it has additionalProperties (a dictionary).</summary>
    private static void AssertMatchesSchema(JsonElement root, JsonElement schema, JsonElement value, string path)
    {
        if (schema.ValueKind != JsonValueKind.Object) return;
        if (schema.TryGetProperty("$ref", out var reference))
        {
            var target = reference.GetString()!.Split('/').Skip(1).Aggregate(root, (node, segment) =>
                node.ValueKind == JsonValueKind.Array ? node[int.Parse(segment, System.Globalization.CultureInfo.InvariantCulture)] : node.GetProperty(segment));
            AssertMatchesSchema(root, target, value, path);
            return;
        }

        if (schema.TryGetProperty("type", out var type))
        {
            var allowed = type.ValueKind == JsonValueKind.Array ? type.EnumerateArray().Select(t => t.GetString()) : [type.GetString()];
            var matches = allowed.Any(t => t switch
            {
                "object" => value.ValueKind == JsonValueKind.Object,
                "array" => value.ValueKind == JsonValueKind.Array,
                "string" => value.ValueKind == JsonValueKind.String,
                "integer" => value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out _),
                "number" => value.ValueKind == JsonValueKind.Number,
                "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                "null" => value.ValueKind == JsonValueKind.Null,
                _ => false,
            });
            Assert.True(matches, $"{path} is {value.ValueKind}, the schema says {type.GetRawText()}");
        }

        if (schema.TryGetProperty("enum", out var values))
        {
            Assert.Contains(value.GetRawText(), values.EnumerateArray().Select(v => v.GetRawText()));
        }

        if (value.ValueKind == JsonValueKind.Object && schema.TryGetProperty("properties", out var properties))
        {
            foreach (var property in value.EnumerateObject())
            {
                Assert.True(properties.TryGetProperty(property.Name, out var child), $"{path}.{property.Name} isn't in the output schema");
                AssertMatchesSchema(root, child, property.Value, $"{path}.{property.Name}");
            }
            if (schema.TryGetProperty("required", out var required))
            {
                foreach (var name in required.EnumerateArray())
                {
                    Assert.True(value.TryGetProperty(name.GetString()!, out _), $"{path}.{name.GetString()} is required but missing");
                }
            }
        }
        else if (value.ValueKind == JsonValueKind.Object && schema.TryGetProperty("additionalProperties", out var additional))
        {
            foreach (var property in value.EnumerateObject())
            {
                AssertMatchesSchema(root, additional, property.Value, $"{path}.{property.Name}");
            }
        }

        if (value.ValueKind == JsonValueKind.Array && schema.TryGetProperty("items", out var items))
        {
            var index = 0;
            foreach (var item in value.EnumerateArray())
            {
                AssertMatchesSchema(root, items, item, $"{path}[{index++}]");
            }
        }
    }
}
