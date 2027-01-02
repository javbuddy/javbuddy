using Javbuddy.Services.Actors;
using Javbuddy.Services.Api;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Tags;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Javbuddy.Services.Mcp;

/// <summary>Words the errors the shared operations give for REST so that they fit the tool that was called. The one place for
/// both: what a REST field is called in a tool (<see cref="ArgumentNames"/>), and the texts that name a REST route, a value
/// a tool can't send or a button of the web UI (<see cref="Texts"/>, <see cref="Endings"/>). REST keeps its own texts.
/// <see cref="McpToolResults.Error"/> applies it to every error, so a new tool needs nothing of its own unless it names an
/// argument differently from the shared operation; McpErrorWordingEndpointsTests finds one that does.</summary>
public static class McpErrorWording
{
    /// <summary>By tool, the argument that is sent as a shared operation's field of another name.</summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> ArgumentNames =
        new Dictionary<string, IReadOnlyDictionary<string, string>>
        {
            ["search_library"] = new Dictionary<string, string> { ["q"] = "query" },
            ["remove_download"] = new Dictionary<string, string> { ["ids"] = "downloadIds" },
            ["merge_tags"] = new Dictionary<string, string> { ["tagIds"] = "sourceTagIds" },
        };

    /// <summary>What a tool says instead of a shared text. The tools clear a field with an empty string or not at all: null
    /// is an argument left out.</summary>
    public static readonly IReadOnlyDictionary<string, string> Texts = new Dictionary<string, string>
    {
        [ApiMappers.ReleaseDateInvalid] = "releaseDate must be a date, such as \"2024-05-01\"; an empty string clears it.",
        [ApiMappers.BirthDateInvalid] = "birthDate must be a date, such as \"1993-08-16\"; an empty string clears it.",
        [ApiMappers.CentimetersInvalid("heightCm")] = Centimeters("heightCm"),
        [ApiMappers.CentimetersInvalid("bustCm")] = Centimeters("bustCm"),
        [ApiMappers.CentimetersInvalid("waistCm")] = Centimeters("waistCm"),
        [ApiMappers.CentimetersInvalid("hipsCm")] = Centimeters("hipsCm"),
        [ApiMappers.VrTypeInvalid] = $"vrType must be \"flat\" (flat video) or one of: {string.Join(", ", VrFormat.All)}.",
        [ApiMovieOperations.StatusCodesInvalid] = $"codes must hold between 1 and {ApiMovieOperations.MaxStatusCodes} codes, each of them text.",
        [ApiMovieWriteOperations.FetchIdRequired] = "fetchId is required: the one fetch_movie_metadata returned.",
        [ApiMovieWriteOperations.FetchGoneMessage] = "That fetchId is unknown or expired (a fetch is kept for 30 minutes). Fetch again with fetch_movie_metadata.",
        [ApiDownloadOperations.ReleaseIdRequired] = "releaseId is required: one search_releases returned.",
        [ApiDownloadOperations.ReleaseGoneMessage] = "That releaseId is unknown or expired (search results are kept for 30 minutes, or until the movie is searched again). Search again with search_releases.",
        [MovieService.DeleteUnidentifiedPerformer] = "An unidentified performer is taken out of the movie by deleting them: use delete_actor (offered only with Mcp__AllowDestructive=true).",
        [ApiDownloadOperations.HashRequired] = "hash is required: the torrent's hash, as list_client_torrents lists it.",
    };

    /// <summary><see cref="Texts"/> for the end of a message that starts with names.</summary>
    public static readonly IReadOnlyDictionary<string, string> Endings = new Dictionary<string, string>
    {
        [ActorAliasClashes.UseMergeTool] = "If these are the same person, use merge_actors instead (offered only with Mcp__AllowDestructive=true).",
        [TagService.ActorTagHasName] = "list_actor_tags has it. No other tag can have the same name, so use another one.",
    };

    /// <summary>A successful rescan's message in the tools' terms: it can name a button of the web UI.</summary>
    public static string? ForRescan(string? message) => message?.Replace(
        MovieRescanService.UseMarkAsWanted,
        "If you deleted the files, set the movie to wanted with set_movie_status.",
        StringComparison.Ordinal);

    // The tool a call is for, for the errors made anywhere within it. Set for that call only: a value set in an async method
    // doesn't reach its caller.
    private static readonly AsyncLocal<string?> CurrentTool = new();

    /// <summary>A call-tool filter that makes the tool known to <see cref="For(ApiError)"/>. Registered outside the filters that
    /// answer errors.</summary>
    public static McpRequestHandler<CallToolRequestParams, CallToolResult> Apply(McpRequestHandler<CallToolRequestParams, CallToolResult> next) =>
        async (context, ct) =>
        {
            CurrentTool.Value = (context.MatchedPrimitive as McpServerTool)?.ProtocolTool.Name;
            return await next(context, ct);
        };

    /// <summary>The error's message and the names of the invalid arguments, as the tool being called has them.</summary>
    public static (string Message, IReadOnlyList<string> Arguments) For(ApiError error) => For(error, CurrentTool.Value);

    public static (string Message, IReadOnlyList<string> Arguments) For(ApiError error, string? tool)
    {
        var message = error.MessageWithNames ?? error.Message;
        var arguments = new List<string>();
        foreach (var (field, texts) in error.FieldErrors ?? new Dictionary<string, string[]>())
        {
            var argument = ArgumentFor(tool, field);
            if (argument.Length > 0)
            {
                arguments.Add(argument);
            }
            // The message holds each field's texts (ApiError.Invalid), sometimes with more around them.
            foreach (var text in texts.Where(t => t.Length > 0))
            {
                message = message.Replace(text, Reword(text, field, argument), StringComparison.Ordinal);
            }
        }
        return (Reword(message), arguments);
    }

    private static string ArgumentFor(string? tool, string field) =>
        tool is not null && ArgumentNames.TryGetValue(tool, out var names) && names.TryGetValue(field, out var argument) ? argument : field;

    /// <summary>A field's text, which starts with its name ("ids must hold …"), with the argument's name instead.</summary>
    private static string Reword(string text, string field, string argument) =>
        Texts.TryGetValue(text, out var own) ? own
        : argument != field && text.StartsWith($"{field} ", StringComparison.Ordinal) ? $"{argument}{text[field.Length..]}"
        : text;

    private static string Reword(string message)
    {
        if (Texts.TryGetValue(message, out var own))
        {
            return own;
        }
        foreach (var (ending, instead) in Endings)
        {
            if (message.EndsWith(ending, StringComparison.Ordinal))
            {
                return $"{message[..^ending.Length]}{instead}";
            }
        }
        return message;
    }

    private static string Centimeters(string name) =>
        $"{name} must be a whole number of centimeters from 1 to {ApiMappers.MaxMeasurementCm}; it can't be cleared here.";
}
