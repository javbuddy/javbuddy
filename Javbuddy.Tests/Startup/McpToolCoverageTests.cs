using System.Text.Json;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Common;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Mcp;
using Javbuddy.Services.Prowlarr;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.R18Dev;
using Javbuddy.Services.Scenes;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using NSubstitute;

namespace Javbuddy.Tests.Startup;

/// <summary>Calls every MCP tool there is over the real app: each read tool once, and each write tool once that works and
/// once that is refused. Whatever a tool answers is checked against its own output schema. A tool added
/// without a case here fails <see cref="ReadTools_AnswerWhatTheirOutputSchemaDescribes"/> or
/// <see cref="WriteTools_WorkAndRefuse"/>, and <see cref="EverySummary_IsOneLine_WithItsNamesCut"/>.</summary>
public sealed class McpToolCoverageTests(McpAllToolsAppFactory factory) : IClassFixture<McpAllToolsAppFactory>
{
    public static TheoryData<string> ReadTools => new(McpEndpointsTests.ExpectedTools.Concat(McpEndpointsTests.ExpectedWatchHistoryTools).Where(t => t.Value.ReadOnly).Select(t => t.Key));

    public static TheoryData<string> WriteTools => new(McpEndpointsTests.ExpectedTools.Concat(McpEndpointsTests.ExpectedDestructiveTools).Where(t => !t.Value.ReadOnly).Select(t => t.Key));

    /// <summary>Every tool there is: the tool list tests hold these three against what the server offers.</summary>
    public static TheoryData<string> AllTools => new(McpEndpointsTests.ExpectedTools.Concat(McpEndpointsTests.ExpectedDestructiveTools).Concat(McpEndpointsTests.ExpectedWatchHistoryTools).Select(t => t.Key));

    private static int sequence;

    /// <summary>A code no other test uses; the class shares one app and database.</summary>
    private static string NextCode() => $"MCPC-{Interlocked.Increment(ref sequence) + 100}";

    private sealed record Library(
        int MovieId, string Code, int FileId, int ActorId, string ActorName, int TagId, int CandidateId, int PhotoId, int AlbumId, int DownloadId, int IgnoredRuleId);

    // ---- reads ----

    [Theory]
    [MemberData(nameof(ReadTools))]
    public async Task ReadTools_AnswerWhatTheirOutputSchemaDescribes(string tool)
    {
        var library = await SeedLibraryAsync();
        ArrangeIntegrations(library.Code);
        await using var client = await ConnectAsync();
        var args = ReadArguments(library)[tool];

        Structured(await CallAsync(client, tool, args));
    }

    private static Dictionary<string, Dictionary<string, object?>> ReadArguments(Library l) => new()
    {
        ["search_library"] = new() { ["query"] = l.Code },
        ["check_codes"] = new() { ["codes"] = new[] { l.Code, "MCPNONE-1" } },
        ["parse_release_title"] = new() { ["title"] = $"[Grp] {l.Code} 1080p.mp4" },
        ["lookup_movie"] = new() { ["code"] = l.Code },
        ["get_movie_nfo_status"] = new() { ["movieId"] = l.MovieId },
        ["get_disk_space"] = [],
        ["get_library_statistics"] = new() { ["area"] = "overview" },
        ["list_movies"] = new() { ["query"] = l.Code },
        ["list_filter_options"] = new() { ["kind"] = "genre" },
        ["list_cleanup_queue"] = new() { ["actorId"] = l.ActorId },
        ["get_movie"] = new() { ["movieId"] = l.MovieId },
        ["get_movie_clips"] = new() { ["movieId"] = l.MovieId },
        ["find_clips"] = new() { ["kind"] = "scene", ["movieId"] = l.MovieId },
        ["list_actors"] = new() { ["query"] = l.ActorName },
        ["get_actor"] = new() { ["actorId"] = l.ActorId },
        ["get_actor_missing_releases"] = new() { ["actorId"] = l.ActorId },
        ["get_actor_photos"] = new() { ["actorId"] = l.ActorId },
        ["list_tags"] = [],
        ["list_actor_tags"] = [],
        ["list_tag_rules"] = [],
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
        ["get_watch_history"] = new() { ["movieId"] = l.MovieId },
    };

    /// <summary>The same for the arguments about what was watched, whose answers have fields of their own.</summary>
    [Theory]
    [InlineData("list_movies", "watched", true)]
    [InlineData("get_library_statistics", "area", "watched")]
    public async Task WatchedArguments_AnswerWhatTheOutputSchemaDescribes(string tool, string argument, object value)
    {
        await SeedLibraryAsync();
        await using var client = await ConnectAsync();

        Structured(await CallAsync(client, tool, new() { [argument] = value }));
    }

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

        Structured(await CallAsync(client, tool, test.Arguments));
        var refused = await CallAsync(client, tool, test.Refused);

        Assert.True(refused.IsError, $"{tool} wasn't refused: {Text(refused)}");
        Assert.StartsWith(test.Message, Text(refused));
    }

    /// <param name="ending">Put at the end of the name of an actor made for the call.</param>
    private async Task<WriteCase> WriteCaseAsync(string tool, Library l, McpClient client, string ending = "")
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
                var other = await SeedAsync(new Actor { FirstName = $"{NextCode()}{ending}" });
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
            case "approve_tags":
                return new(new() { ["tagIds"] = new[] { l.TagId } }, new() { ["tagIds"] = Array.Empty<int>() }, "Invalid arguments:");
            case "add_actor":
                return new(new() { ["firstName"] = NextCode(), ["lastName"] = "Coverage" }, new() { ["firstName"] = " " }, "Invalid arguments:");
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
            case "remove_tag_rule":
                return new(new() { ["kind"] = "ignored", ["ruleId"] = l.IgnoredRuleId }, new() { ["kind"] = "replacement", ["ruleId"] = Unknown });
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
            case "grab_release":
                var search = Structured(await CallAsync(client, "search_releases", new() { ["movieId"] = l.MovieId }));
                return new(Movie("releaseId", search.GetProperty("releases")[0].GetProperty("releaseId").GetString()), Movie("releaseId", "0123456789abcdef"), "Expired:");
            case "look_up_download":
                var path = $"/nowhere/downloads/{l.DownloadId}";
                await ReadAsync(async db =>
                {
                    (await db.TorrentDownloads.SingleAsync(d => d.Id == l.DownloadId)).SavePath = path;
                    return await db.SaveChangesAsync();
                });
                factory.Javinizer.StartsLookup(path, $"job-{l.DownloadId}", l.Code);
                return new(new() { ["downloadId"] = l.DownloadId }, new() { ["downloadId"] = Unknown });
            case "sort_download":
                var jobId = $"job-{l.DownloadId}";
                var downloaded = await ReadAsync(async db =>
                {
                    var row = await db.TorrentDownloads.SingleAsync(d => d.Id == l.DownloadId);
                    row.JavinizerBatchJobId = jobId;
                    await db.SaveChangesAsync();
                    return row.MovieCode;
                });
                // No file is there to sort: the worker fails on it afterwards.
                factory.Javinizer.HasLookup(jobId, JavinizerJobStatus.Completed, JavinizerJobFakes.CompleteMovie(downloaded));
                return new(new() { ["downloadId"] = l.DownloadId }, new() { ["downloadId"] = Unknown });
            case "remove_download":
                return new(new() { ["downloadIds"] = new[] { l.DownloadId } }, new() { ["downloadIds"] = new[] { Unknown } });
            case "delete_movie":
                return new(new() { ["movieId"] = l.MovieId }, new() { ["movieId"] = Unknown });
            case "delete_actor":
                return new(new() { ["actorId"] = l.ActorId }, new() { ["actorId"] = Unknown });
            case "delete_tag":
                return new(new() { ["tagId"] = l.TagId }, new() { ["tagId"] = Unknown });
            case "ignore_tags":
                return new(new() { ["tagIds"] = new[] { l.TagId } }, new() { ["tagIds"] = new[] { Unknown } });
            case "merge_actors":
                var twin = await SeedAsync(new Actor { FirstName = NextCode() });
                return new(new() { ["sourceActorId"] = twin.Id, ["targetActorId"] = l.ActorId }, new() { ["sourceActorId"] = Unknown, ["targetActorId"] = l.ActorId });
            case "merge_tags":
                var source = await SeedAsync(new Tag { Name = NextCode() });
                return new(new() { ["sourceTagIds"] = new[] { source.Id }, ["targetTagId"] = l.TagId }, new() { ["sourceTagIds"] = new[] { Unknown }, ["targetTagId"] = l.TagId });
            case "delete_actor_photo":
                return new(new() { ["actorId"] = l.ActorId, ["photoId"] = l.PhotoId }, new() { ["actorId"] = l.ActorId, ["photoId"] = Unknown });
            case "delete_actor_album":
                return new(new() { ["actorId"] = l.ActorId, ["albumId"] = l.AlbumId }, new() { ["actorId"] = l.ActorId, ["albumId"] = Unknown });
            case "reset_actor_portrait":
                return new(new() { ["actorId"] = l.ActorId }, new() { ["actorId"] = Unknown });
            default:
                throw new InvalidOperationException($"{tool} has no case in {nameof(McpToolCoverageTests)}; add one.");
        }
    }

    // ---- summaries ----

    /// <summary>Added to every name <see cref="SeedLibraryAsync"/> and <see cref="ArrangeIntegrations"/> make up: line breaks,
    /// a control character, one that turns the text around, and more than a summary shows.</summary>
    private static readonly string Hostile = $" two\r\nlines\u2028and\u202Emore\u0007 {new string('x', 2 * McpSummary.MaxNameLength)}";

    /// <summary>The tools whose summary shows no name, code or title: only counts, ids and Javbuddy's own words.</summary>
    private static readonly HashSet<string> NamesNothing =
    [
        "check_codes", "list_movies", "list_filter_options", "list_cleanup_queue", "find_clips", "list_actors", "get_actor_missing_releases", "get_actor_photos", "list_tags", "list_actor_tags", "list_tag_rules",
        "browse_catalog", "list_discovery_candidates", "get_system_status", "list_tasks", "get_disk_space", "get_library_statistics", "fetch_movie_metadata",
        "get_download_queue", "get_queue_status", "get_download_history", "get_deleted_movies", "list_client_torrents", "get_watch_history",
        "rescan_movie", "bulk_update_movies", "approve_tags", "ignore_tags", "merge_tags", "add_actor_photo", "move_actor_photo", "run_task",
        "dismiss_discovery_candidate", "remove_download",
    ];

    /// <summary>For each tool there is, its usual call over codes, titles and names with <see cref="Hostile"/> in them, and the
    /// names it takes itself as hostile as it accepts them. The summary has to show one of them, or the tool is in
    /// <see cref="NamesNothing"/>. A tool added later fails here until it has a case above.</summary>
    [Theory]
    [MemberData(nameof(AllTools))]
    public async Task EverySummary_IsOneLine_WithItsNamesCut(string tool)
    {
        var library = await SeedLibraryAsync(Hostile);
        ArrangeIntegrations(library.Code, Hostile);
        await using var client = await ConnectAsync();
        var args = ReadArguments(library).GetValueOrDefault(tool) ?? (await WriteCaseAsync(tool, library, client, Hostile)).Arguments;
        switch (tool)
        {
            // These take a code only as it's usually written; a movie whose own code has a line break is found by it.
            case "add_movie": args["code"] = await SeedCodeWithLineBreakAsync(); break;
            case "parse_release_title": args["title"] = $"[Grp] {await SeedCodeWithLineBreakAsync()} 1080p.mp4"; break;
            // Taken over before, for the movie with the hostile code.
            case "take_over_torrent":
                await SeedAsync(new TorrentDownload { MovieId = library.MovieId, MovieCode = $"{library.Code}{Hostile}", ReleaseTitle = "taken over", Hash = Hash(library.Code), Status = TorrentDownloadStatus.Seeding });
                break;
            case "create_actor_album":
            // Without line breaks and control characters, which they refuse: this one becomes a second blank.
            case "rename_actor_album": args["name"] = $"Album \u202E{new string('x', 93)}"; break;
            case "search_library": args["query"] = Hostile; break;
            case "check_codes": args["codes"] = new[] { library.Code, Hostile }; break;
            case "add_actor": args["lastName"] = $"{args["firstName"]}{Hostile}"[..200]; break;
            case "create_tag": args["parentTagId"] = library.TagId; break;
            case "update_tag": args.Remove("name"); args["topLevel"] = true; break;
        }

        var result = await CallAsync(client, tool, args);

        Structured(result);
        var summary = Text(result);
        Assert.DoesNotMatch(@"[\p{Cc}\u2028\u2029\u061C\u200E\u200F\u202A-\u202E\u2066-\u2069]", summary);
        Assert.DoesNotContain(new string('x', McpSummary.MaxNameLength), summary, StringComparison.OrdinalIgnoreCase);
        // Two blanks in a row are what's left of a line break: nothing else in a summary has them.
        var showsAName = summary.Contains("  ", StringComparison.Ordinal);
        Assert.True(showsAName != NamesNothing.Contains(tool), $"{tool} shows {(showsAName ? "a" : "no")} hostile name: {summary}");
    }

    /// <summary>A movie whose code has a line break in it: the code without it, which matches that movie.</summary>
    private async Task<string> SeedCodeWithLineBreakAsync()
    {
        var code = NextCode();
        await SeedAsync(new Movie { Code = code.Replace("-", "-\r\n\u2028", StringComparison.Ordinal) });
        return code;
    }

    public static TheoryData<string, string, object?, string> Settings => new()
    {
        { "set_movie_status", "status", "wanted", "{movie} is wanted." },
        { "set_movie_favorite", "isFavorite", true, "{movie} is marked as a favorite." },
        { "set_movie_favorite", "isFavorite", false, "{movie} isn't marked as a favorite." },
        { "set_actor_favorite", "isFavorite", true, "{actor} is marked as a favorite." },
        { "set_actor_favorite", "isFavorite", false, "{actor} isn't marked as a favorite." },
        { "review_movie", "action", "snooze", "{movie} is snoozed: it's left out of the Cleanup queue for 90 days." },
        { "review_movie", "action", "unsnooze", "{movie} isn't snoozed." },
        { "review_movie", "action", "blacklist", "{movie} is on the Cleanup blacklist: it's left out of the Cleanup queue for good." },
        { "review_movie", "action", "unblacklist", "{movie} isn't on the Cleanup blacklist." },
        { "update_movie_metadata", "studio", "Edited", "Saved {code}'s metadata; fields has the values now." },
        { "set_movie_version", "isPrimary", true, "Saved version {file} of {code}; the result has its settings now." },
        { "update_actor", "bustCm", 85, "Saved the profile of {actor}; fields has the values now." },
        { "update_tag", "topLevel", true, "The tag is now {tag}." },
        { "rename_actor_album", "name", "Mine", "Album {album} is named Mine." },
        { "move_actor_photo", "removeFromAlbum", true, "Photo {photo} isn't in an album." },
        { "dismiss_discovery_candidate", "", null, "Release {candidate} is dismissed." },
    };

    /// <summary>A tool that doesn't know whether its call changed something says what now holds, which is as true the second
    /// time.</summary>
    [Theory]
    [MemberData(nameof(Settings))]
    public async Task ASummaryOfASetting_IsTrueToo_WhenNothingChanged(string tool, string argument, object? value, string expected)
    {
        var l = await SeedLibraryAsync();
        await using var client = await ConnectAsync();
        var args = tool switch
        {
            "set_actor_favorite" or "update_actor" => new Dictionary<string, object?> { ["actorId"] = l.ActorId },
            "update_tag" => new() { ["tagId"] = l.TagId },
            "rename_actor_album" => new() { ["actorId"] = l.ActorId, ["albumId"] = l.AlbumId },
            "move_actor_photo" => new() { ["actorId"] = l.ActorId, ["photoId"] = l.PhotoId },
            "dismiss_discovery_candidate" => new() { ["candidateId"] = l.CandidateId },
            "set_movie_version" => new() { ["movieId"] = l.MovieId, ["fileId"] = l.FileId },
            _ => new() { ["movieId"] = l.MovieId },
        };
        if (argument.Length > 0) args[argument] = value;
        var text = expected
            .Replace("{movie}", $"{l.Code} (id {l.MovieId})", StringComparison.Ordinal).Replace("{code}", l.Code, StringComparison.Ordinal)
            .Replace("{file}", $"{l.FileId}", StringComparison.Ordinal).Replace("{actor}", $"{l.ActorName} (id {l.ActorId})", StringComparison.Ordinal)
            .Replace("{tag}", $"Tag {l.Code} (id {l.TagId})", StringComparison.Ordinal).Replace("{album}", $"{l.AlbumId}", StringComparison.Ordinal)
            .Replace("{photo}", $"{l.PhotoId}", StringComparison.Ordinal).Replace("{candidate}", $"{l.CandidateId}", StringComparison.Ordinal);

        var first = await CallAsync(client, tool, args);
        var second = await CallAsync(client, tool, args);

        Assert.Equal([text, text], [Text(first), Text(second)]);
    }

    [Fact]
    public async Task UpdateActor_OfAnUnidentifiedPerformer_SaysThatTheLastNameStays()
    {
        var library = await SeedLibraryAsync();
        var performer = await SeedAsync(new Actor { FirstName = "Redhead", LastName = library.Code, PlaceholderMovieId = library.MovieId });
        await using var client = await ConnectAsync();

        var named = await CallAsync(client, "update_actor", new() { ["actorId"] = performer.Id, ["firstName"] = "Blonde", ["lastName"] = "Other" });
        var labeled = await CallAsync(client, "update_actor", new() { ["actorId"] = performer.Id, ["firstName"] = "Brunette" });

        Assert.Equal(
            $"Saved the profile of {ActorDisplayName.Placeholder("Blonde", library.Code)} (id {performer.Id}); fields has the values now. An unidentified performer's last name stays their movie's code.",
            Text(named));
        Assert.Equal($"Saved the profile of {ActorDisplayName.Placeholder("Brunette", library.Code)} (id {performer.Id}); fields has the values now.", Text(labeled));
        Assert.Equal(library.Code, await ReadAsync(db => db.Actors.Where(a => a.Id == performer.Id).Select(a => a.LastName).SingleAsync()));
    }

    [Fact]
    public async Task ASummaryCutsANameToOneLine_AndTheJsonKeepsIt()
    {
        var library = await SeedLibraryAsync(Hostile);
        await using var client = await ConnectAsync();

        var movie = await CallAsync(client, "get_movie", new() { ["movieId"] = library.MovieId });
        var tagged = await CallAsync(client, "tag_movie", new() { ["movieId"] = library.MovieId, ["tagId"] = library.TagId });
        var actor = await CallAsync(client, "get_actor", new() { ["actorId"] = library.ActorId });

        Assert.All([movie, tagged, actor], r => Assert.Contains(" two  lines and more  xxx", Text(r)));
        Assert.All([movie, tagged, actor], r => Assert.Contains("x…", Text(r)));
        Assert.Equal($"Title {library.Code}{Hostile}", Structured(movie).GetProperty("title").GetString());
        Assert.EndsWith(Hostile, Structured(actor).GetProperty("name").GetString());
        Assert.EndsWith(Hostile, Structured(tagged).GetProperty("tags").EnumerateArray().Single(t => t.GetProperty("id").GetInt32() == library.TagId).GetProperty("label").GetString());
    }

    // ---- the output schemas ----

    /// <summary>The tools whose output schema has each field that only some tools of its kind fill: a schema has no field its
    /// tool never fills.</summary>
    private static readonly Dictionary<string, string[]> FieldOwners = new()
    {
        ["stillFromClips"] = ["untag_movie"],
        // In get_system_status it counts the database migrations.
        ["applied"] = ["apply_movie_metadata", "get_system_status"],
        ["unchanged"] = ["apply_movie_metadata"],
        ["metadataFound"] = ["add_discovery_candidate", "add_movie"],
        ["metadataSource"] = ["add_discovery_candidate", "add_movie"],
        ["metadataError"] = ["add_discovery_candidate", "add_movie"],
        ["linkedMovies"] = ["add_actor", "add_actor_alias"],
        ["ignoreLifted"] = ["create_tag"],
        ["skipped"] = ["ignore_tags"],
        // In the other two it is the tag a replacement rule adds.
        ["targetTagId"] = ["list_tag_rules", "merge_tags", "remove_tag_rule"],
        ["movieIds"] = ["delete_tag", "ignore_tags"],
    };

    [Fact]
    public async Task ToolsList_AFieldOnlySomeToolsFill_IsOnlyInTheirSchemas()
    {
        await using var client = await ConnectAsync();
        var tools = await client.ListToolsAsync(cancellationToken: CancellationToken.None);
        var fields = tools.ToDictionary(t => t.Name, t => OutputFields(t.ProtocolTool.OutputSchema!.Value).ToHashSet());

        foreach (var (field, owners) in FieldOwners)
        {
            Assert.Equal((field, string.Join(", ", owners)), (field, string.Join(", ", fields.Where(t => t.Value.Contains(field)).Select(t => t.Key).Order())));
        }
        Assert.All(
            ["set_movie_favorite", "untag_movie", "tag_movie", "link_actor", "unlink_actor", "review_movie", "apply_movie_metadata", "list_tags", "update_tag"],
            tool => Assert.DoesNotContain("warning", fields[tool]));
        Assert.All(["get_movie", "get_actor"], tool => Assert.Empty(fields[tool].Intersect(["changed", "deletedAt", "warning"])));
    }

    [Theory]
    [InlineData("set_actor_favorite")]
    [InlineData("add_actor", "linkedMovies")]
    [InlineData("add_actor_alias", "aliases", "linkedMovies")]
    [InlineData("remove_actor_alias", "aliases")]
    [InlineData("update_actor", "aliases", "fields")]
    [InlineData("set_actor_portrait", "hasUploadedPortrait", "imageUrl")]
    [InlineData("reset_actor_portrait", "changed", "hasUploadedPortrait", "imageUrl")]
    [InlineData("merge_actors", "aliases", "fields", "movieCount")]
    public async Task ToolsList_AToolThatChangesAnActor_AnswersTheStateAndWhatItChanged_NotTheProfile(string tool, params string[] changes)
    {
        await using var client = await ConnectAsync();

        var schema = (await client.ListToolsAsync(cancellationToken: CancellationToken.None)).Single(t => t.Name == tool).ProtocolTool.OutputSchema!.Value;

        Assert.Equal(
            new[] { "id", "name", "isFavorite", "isRetired", "isTransgender", "isPlaceholder", "webUrl" }.Concat(changes).Order(),
            schema.GetProperty("properties").EnumerateObject().Select(p => p.Name).Order());
    }

    /// <summary>The names of all properties in <paramref name="schema"/>, nested ones too.</summary>
    private static IEnumerable<string> OutputFields(JsonElement schema) => schema.ValueKind switch
    {
        JsonValueKind.Object => schema.EnumerateObject().SelectMany(p => p is { Name: "properties", Value.ValueKind: JsonValueKind.Object }
            ? p.Value.EnumerateObject().SelectMany(field => OutputFields(field.Value).Prepend(field.Name))
            : OutputFields(p.Value)),
        JsonValueKind.Array => schema.EnumerateArray().SelectMany(OutputFields),
        _ => [],
    };

    // ---- the mapping the tools do themselves ----

    [Theory]
    [InlineData("add_movie")]
    [InlineData("add_discovery_candidate")]
    public async Task AnAdd_SaysWhereItsMetadataCameFrom_OrThatItFoundNone(string tool)
    {
        ArrangeIntegrations("MCPMETA-1");
        await using var client = await ConnectAsync();
        async Task<CallToolResult> AddAsync()
        {
            var code = NextCode();
            if (tool == "add_movie") return await CallAsync(client, tool, new() { ["code"] = code });
            var candidate = await SeedAsync(new DiscoveredMovieCandidate { Code = code, Title = "Found", Studio = "Studio", SourceName = "Source" });
            return await CallAsync(client, tool, new() { ["candidateId"] = candidate.Id });
        }

        var found = await AddAsync();
        factory.Javinizer.ScrapeAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new JavinizerScrapeResult(false, null, "Couldn't read /srv/cache/scrape.json", JavinizerScrapeFailure.NotFound));
        var none = await AddAsync();

        Assert.True(Structured(found).GetProperty("metadataFound").GetBoolean());
        Assert.Equal("javinizer", Structured(found).GetProperty("metadataSource").GetString());
        Assert.Equal(JsonValueKind.Null, Structured(found).GetProperty("metadataError").ValueKind);
        Assert.EndsWith(" as wanted. Its metadata came from javinizer-go.", Text(found));
        Assert.False(Structured(none).GetProperty("metadataFound").GetBoolean());
        Assert.Equal(JsonValueKind.Null, Structured(none).GetProperty("metadataSource").ValueKind);
        Assert.Equal("Couldn't read …", Structured(none).GetProperty("metadataError").GetString());
        Assert.EndsWith(
            $" as wanted. No metadata was found (see metadataError).{(tool == "add_movie" ? "" : " It has the studio site's details instead.")}",
            Text(none));
    }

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

        Structured(await CallAsync(client, "set_movie_version", Args(("vrType", " vr180 sbs"), ("contentType", "uncensored"))));
        var vr = await FileAsync();
        Structured(await CallAsync(client, "set_movie_version", Args(("vrType", " Flat "))));
        var flat = await FileAsync();
        var both = await CallAsync(client, "set_movie_version", Args(("vrType", "3D SBS"), ("detectVr", true)));
        // A blank vrType counts as not sent.
        Structured(await CallAsync(client, "set_movie_version", Args(("vrType", " "), ("detectVr", true))));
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
    public async Task ApplyMovieMetadata_SaysWhichFieldsChanged_AndThatAnEmptyOneKeepsItsValue()
    {
        var library = await SeedLibraryAsync();
        ArrangeIntegrations(library.Code);
        await using var client = await ConnectAsync();
        await CallAsync(client, "update_movie_metadata", new() { ["movieId"] = library.MovieId, ["label"] = "Kept" });
        var fetch = Structured(await CallAsync(client, "fetch_movie_metadata", new() { ["movieId"] = library.MovieId }));
        var args = new Dictionary<string, object?> { ["fetchId"] = fetch.GetProperty("fetchId").GetString(), ["fields"] = new[] { "studio", "label" } };
        static IEnumerable<string?> Names(CallToolResult result, string list) => Structured(result).GetProperty(list).EnumerateArray().Select(f => f.GetString());

        var first = await CallAsync(client, "apply_movie_metadata", args);
        var second = await CallAsync(client, "apply_movie_metadata", args);

        Assert.Equal(["studio"], Names(first, "applied"));
        Assert.Equal(["label"], Names(first, "unchanged"));
        Assert.Equal("Kept", Structured(first).GetProperty("fields").GetProperty("label").GetString());
        Assert.Equal($"Changed 1 field of {library.Code}, 1 unchanged.", Text(first));
        Assert.Empty(Names(second, "applied"));
        Assert.Equal(["studio", "label"], Names(second, "unchanged"));
        Assert.Equal($"Changed nothing: {library.Code} already has the fetched values, or the fetch has none.", Text(second));
    }

    /// <summary>The call itself checks the answer against the schema, which has to allow the null.</summary>
    [Theory]
    [InlineData("title")]
    [InlineData("manualTitle")]
    [InlineData("originalTitle")]
    [InlineData("releaseDate")]
    [InlineData("studio")]
    [InlineData("label")]
    [InlineData("series")]
    [InlineData("director")]
    [InlineData("description")]
    public async Task UpdateMovieMetadata_AnswersAClearedFieldWithNull_AsItsOutputSchemaAllows(string field)
    {
        var movie = await SeedAsync(new Movie { Code = NextCode() });
        await using var client = await ConnectAsync();
        async Task<JsonElement> SaveAsync(string value) =>
            Structured(await CallAsync(client, "update_movie_metadata", new() { ["movieId"] = movie.Id, [field] = value })).GetProperty("fields").GetProperty(field);
        var filled = field == "releaseDate" ? "2024-05-01" : "Filled";

        var before = await SaveAsync(filled);
        var cleared = await SaveAsync("");

        Assert.Equal(filled, before.GetString());
        Assert.Equal(JsonValueKind.Null, cleared.ValueKind);
    }

    [Fact]
    public async Task ApplyMovieMetadata_AnswersAnEmptyFieldWithNull_AsItsOutputSchemaAllows()
    {
        var library = await SeedLibraryAsync();
        ArrangeIntegrations(library.Code);
        await using var client = await ConnectAsync();
        Structured(await CallAsync(client, "update_movie_metadata", new() { ["movieId"] = library.MovieId, ["series"] = "Filled" }));
        Structured(await CallAsync(client, "update_movie_metadata", new() { ["movieId"] = library.MovieId, ["series"] = "" }));
        var fetch = Structured(await CallAsync(client, "fetch_movie_metadata", new() { ["movieId"] = library.MovieId }));

        // The fetch has no series either, so it stays cleared.
        var applied = Structured(await CallAsync(client, "apply_movie_metadata", new()
        {
            ["fetchId"] = fetch.GetProperty("fetchId").GetString(),
            ["fields"] = new[] { "studio", "series" },
        }));

        Assert.Equal("Scraped Studio", applied.GetProperty("fields").GetProperty("studio").GetString());
        Assert.Equal(JsonValueKind.Null, applied.GetProperty("fields").GetProperty("series").ValueKind);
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
        ArrangeIntegrations("MCPLOOK-101");
        await using var client = await ConnectAsync();

        var found = Structured(await CallAsync(client, "lookup_movie", new() { ["code"] = "MCPLOOK-101" }));

        Assert.Equal("Catalog title", found.GetProperty("title").GetString());
        Assert.False(found.GetProperty("tracked").GetBoolean());
        Assert.False(await ReadAsync(db => db.Movies.AnyAsync(m => m.Code == "MCPLOOK-101")));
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
        // remove_download's cases share the substitute.
        await factory.QBittorrent.DidNotReceive().DeleteTorrentAsync(Hash(library.Code), Arg.Any<bool>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RescanMovie_AppliesWhatJavinizerFinds()
    {
        var movie = await SeedAsync(new Movie { Code = NextCode() });
        ArrangeIntegrations(movie.Code);
        await using var client = await ConnectAsync();

        var rescan = Structured(await CallAsync(client, "rescan_movie", new() { ["movieId"] = movie.Id }));

        Assert.True(rescan.GetProperty("externalMetadataApplied").GetBoolean());
        Assert.Equal(JsonValueKind.Null, rescan.GetProperty("metadataSkipped").ValueKind);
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
    /// <param name="ending">Put at the end of each name, title and movie code; <see cref="Library.Code"/> is without it.</param>
    private async Task<Library> SeedLibraryAsync(string ending = "")
    {
        var code = NextCode();
        var actor = new Actor { FirstName = $"{code}{ending}", LastName = "Cover" };
        var tag = new Tag { Name = $"Tag {code}{ending}" };
        var movie = new Movie { Code = $"{code}{ending}", MetaTitle = $"Title {code}{ending}", Status = MovieStatus.Got, MediaDurationSeconds = 600 };
        movie.MovieFiles.Add(new MovieFile { FileName = $"{code}.mp4", IsPrimary = true });
        var candidate = new DiscoveredMovieCandidate { Code = $"{NextCode()}{ending}", Title = $"Found{ending}", Studio = $"Studio{ending}", SourceName = "Source" };
        await SeedAsync(actor);
        await SeedAsync(tag);
        await SeedAsync(movie);
        await SeedAsync(candidate);
        await SeedAsync(new MovieActor { MovieId = movie.Id, ActorId = actor.Id });
        await SeedAsync(new MoviePlayback { MovieId = movie.Id, MovieCode = movie.Code, MovieSeconds = 600, StartedAt = DateTime.UtcNow, SecondsPlayed = 400 });
        await SeedAsync(new Tag { Name = $"Actor tag {code}{ending}", IsActorTag = true });
        var ignored = await SeedAsync(new IgnoredTag { Value = $"Ignored {code}{ending}" });
        await SeedAsync(new TagReplacementRule { SourceValue = $"Replaced {code}{ending}", TargetTagId = tag.Id });
        // One wanted movie, one finished and one queued download, and one deletion, so no list read is empty.
        var wantedCode = NextCode();
        var wanted = await SeedAsync(new Movie { Code = $"{wantedCode}{ending}", Status = MovieStatus.Missing });
        var queued = await SeedAsync(new TorrentDownload { MovieId = wanted.Id, MovieCode = wanted.Code, ReleaseTitle = $"queued{ending}", Hash = Hash(wantedCode), Status = TorrentDownloadStatus.Seeding });
        await SeedAsync(new TorrentDownload { MovieId = movie.Id, MovieCode = movie.Code, ReleaseTitle = $"sorted{ending}", SortedAt = DateTime.UtcNow });
        await SeedAsync(new DeletedMovie { Code = $"{NextCode()}{ending}", NormalizedCode = NextCode() });

        using var scope = factory.Services.CreateScope();
        var scenes = scope.ServiceProvider.GetRequiredService<IMovieSceneService>();
        await scenes.AddSceneAsync(movie.Id, 0, 100, "Intro");
        await scope.ServiceProvider.GetRequiredService<IMovieHighlightService>().AddHighlightAsync(movie.Id, 10, 20, "Kiss");
        await scope.ServiceProvider.GetRequiredService<IMovieApexService>().AddApexAsync(movie.Id, 15, []);
        var photos = scope.ServiceProvider.GetRequiredService<IActorPhotoService>();
        Assert.True((await photos.UploadAsync(actor.Id, [TestImages.Png()], null)).Success);
        var photoId = (await photos.GetGalleryAsync(actor.Id)).Photos.Single().Id;
        await using var client = await ConnectAsync();
        var album = await SeedAsync(new ActorAlbum { ActorId = actor.Id, Name = $"Seeded{ending}" });
        return new Library(
            movie.Id, code, movie.MovieFiles.Single().Id, actor.Id, actor.DisplayName, tag.Id, candidate.Id, photoId, album.Id, queued.Id, ignored.Id);
    }

    /// <summary>What javinizer-go, Prowlarr, qBittorrent and the r18.dev catalog answer about
    /// <paramref name="code"/>.</summary>
    private void ArrangeIntegrations(string code, string ending = "")
    {
        factory.Javinizer.GetBaseUrlAsync(Arg.Any<CancellationToken>()).Returns("http://javinizer.test");
        factory.Javinizer.ScrapeAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new JavinizerScrapeResult(true,
            new MovieViewDto { Id = code, Title = $"Scraped Title{ending}", OriginalTitle = "取得した題名", Maker = "Scraped Studio", ReleaseDate = new DateTime(2024, 5, 1) }, null));

        factory.Prowlarr.GetBaseUrlAsync(Arg.Any<CancellationToken>()).Returns("http://prowlarr.test");
        factory.Prowlarr.GetDisabledIndexersAsync(Arg.Any<CancellationToken>()).Returns([new ProwlarrDisabledIndexer(9, $"Off{ending}")]);
        factory.Prowlarr.SearchAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new ProwlarrSearchResult(true,
            [new ReleaseResourceDto { Title = $"{code} 1080p{ending}", Indexer = "Nyaa", Seeders = 9, MagnetUrl = "magnet:?xt=urn:btih:mcpcover" }], null));

        var torrents = new QBittorrentTorrentsResult(true,
            [new QBittorrentTorrentDto { Hash = Hash(code), Name = $"{code}.mp4{ending}", Progress = 1, State = "stalledUP", Size = 100, AddedOn = 1 }]);
        factory.QBittorrent.GetBaseUrlAsync(Arg.Any<CancellationToken>()).Returns("http://qbittorrent.test");
        factory.QBittorrent.GetTorrentsAsync(Arg.Any<CancellationToken>()).Returns(torrents);
        factory.QBittorrent.GetAllTorrentsAsync(Arg.Any<CancellationToken>()).Returns(torrents);
        factory.QBittorrent.GetTorrentsByHashAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>()).Returns(torrents);
        factory.QBittorrent.AddMagnetAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new OperationResult(true));
        factory.QBittorrent.DeleteTorrentAsync(Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(new QBittorrentDeleteResult(true));

        var row = new R18DevReleaseRow(
            new R18DevFilmographyEntry("MCPCAT-1", $"Catalog row{ending}", null, new DateOnly(2021, 1, 2), "https://pics.example/x.jpg"),
            "missing", "Missing", "/movies/MCPCAT-1", "MCPCAT1");
        factory.Browse.GetStateAsync(Arg.Any<CancellationToken>()).Returns(new R18DevCatalogState(true, R18DevCatalogAvailability.Ready));
        factory.Browse.CountAsync(default!, default).ReturnsForAnyArgs(new R18DevCatalogCounts(10, 10, 0, 0));
        factory.Browse.BrowseRangeAsync(default!, default, default, default).ReturnsForAnyArgs(
            new R18DevReleaseBrowseResult(true, R18DevCatalogAvailability.Ready, [row]));
        factory.Browse.GetPreviewAsync(code, Arg.Any<CancellationToken>()).Returns(new R18DevMovieDetail(
            code, $"Catalog title{ending}", null, null, null, 120, new DateOnly(2021, 5, 1), null, "Prestige", null, null, null, ["Actress One"], ["Genre"], null, []));
        factory.Browse.GetRelatedAsync(code, Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(new R18DevRelatedReleases(new R18DevCatalogRef(1, $"Series{ending}"), null, [row], 1));
        factory.Filmography.GetFilmographyAsync(default, default!, default, default).ReturnsForAnyArgs(new ActorFilmographyResult(true, 1, [row]));
    }

    private Task<McpClient> ConnectAsync() => factory.ConnectMcpAsync();

    private async Task<T> SeedAsync<T>(T entity) where T : class
    {
        var dbFactory = factory.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await dbFactory.AddAsync(entity);
        factory.Services.GetRequiredService<R18DevLibrarySnapshotCache>().Invalidate();
        return entity;
    }

    private async Task<T> ReadAsync<T>(Func<AppDbContext, Task<T>> read)
    {
        var dbFactory = factory.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var db = await dbFactory.CreateDbContextAsync();
        return await read(db);
    }

    /// <summary>Every call in this class that works has its structured content checked against the tool's output
    /// schema.</summary>
    private static Task<CallToolResult> CallAsync(McpClient client, string tool, Dictionary<string, object?> args) => client.CallCheckedAsync(tool, args);

    private static string Text(CallToolResult result) => Assert.IsType<TextContentBlock>(result.Content[0]).Text;

    private static JsonElement Structured(CallToolResult result)
    {
        Assert.True(result.IsError is not true, Text(result));
        return Assert.IsType<JsonElement>(result.StructuredContent);
    }
}
