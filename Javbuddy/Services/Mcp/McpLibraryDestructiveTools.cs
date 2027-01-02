using System.ComponentModel;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Api;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Tags;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Javbuddy.Services.Mcp;

/// <summary>The library tools that delete records: deleting a movie, an actor or a tag, ignoring tags, and merging
/// actors or tags (which deletes the merged ones). Each acts through the same shared operation as its REST route. None deletes a file
/// in the media library or writes an .nfo file itself: delete_movie always keeps the movie's folder, and merge_actors never rewrites .nfo files;
/// both of those stay REST-only, so a person confirms them. Offered only with <c>Mcp__AllowDestructive=true</c>
/// (<c>McpEndpoints.DestructiveToolTypes</c>).</summary>
[McpServerToolType]
public sealed class McpLibraryDestructiveTools(
    IMovieService movies,
    IMovieDetailQueryService details,
    IActorService actors,
    IActorMergeService actorMerges,
    ITagService tags)
{
    /// <summary>The most tags one merge_tags call may merge, as for the REST bulk route.</summary>
    public const int MaxMergeTags = 500;

    private static CallToolResult Deleted(ApiOutcome<string> outcome, string kind, int id, Func<string, string> summary) =>
        !outcome.IsSuccess ? McpToolResults.Error(outcome.Error) : McpToolResults.Ok(new McpDeleted(kind, id, outcome.Value), summary(outcome.Value));

    [McpServerTool(Name = "delete_movie", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(McpDeleted))]
    [Description("Remove a movie from the library, as Delete on its page does without deleting files: its record, versions, tags and clips in Javbuddy go, and it's listed in get_deleted_movies. The downloads grabbed for it leave the queue and the download history too, running ones included and also for the other movies of a pack; their torrents stay in qBittorrent, but Javbuddy no longer tracks, sorts or deletes them, and a sort already running may still move its files into the library. Its folder and files in the library are always kept.")]
    public async Task<CallToolResult> DeleteMovie(
        [Description("The movie's id (id in movie results).")] int movieId,
        CancellationToken ct = default) =>
        // Never the folder: deleting files is REST-only (DELETE /movies/{id}?deleteFiles=true), for a person to decide on.
        Deleted(
            await ApiMovieWriteOperations.DeleteAsync(movieId, deleteFiles: false, movies, details, ct),
            "movie",
            movieId,
            code => $"Removed {McpSummary.Name(code)} (movie id {movieId}) from the library; its files are kept.");

    [McpServerTool(Name = "delete_actor", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(McpDeleted))]
    [Description("Delete an actor, as Delete on their page does: their links to movies, aliases and pictures go, and the movies keep the name in their cast, unmatched. No file in the library is touched.")]
    public async Task<CallToolResult> DeleteActor(
        [Description("The actor's id (id in actor results).")] int actorId,
        CancellationToken ct = default) =>
        Deleted(await ApiActorOperations.DeleteAsync(actorId, actors, ct), "actor", actorId, name => $"Deleted the actor {McpSummary.Name(name)} (id {actorId}).");

    [McpServerTool(Name = "delete_tag", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(McpTagDeleted))]
    [Description("Delete a tag, as Delete on the Tags page does: it comes off every movie and scene. Their genres are updated in Javbuddy; an .nfo file is only written if the setting Resolve .nfo drift automatically allows it. Metadata naming it can add it again; to stop that, ignore it with ignore_tags instead. A tag with subtags is refused. Creating the tag again doesn't restore its links, so check its counts in list_tags first; bulk_update_movies with the returned movieIds can put it back on the movies.")]
    public async Task<CallToolResult> DeleteTag(
        [Description("The tag's id (id in list_tags).")] int tagId,
        CancellationToken ct = default)
    {
        if (await McpResolvers.CheckNoActorTagAsync([tagId], tags, ct) is { } actorTag)
        {
            return McpToolResults.Error(actorTag);
        }
        var outcome = await ApiTagOperations.DeleteAsync(tagId, tags, ct);
        if (!outcome.IsSuccess) return McpToolResults.Error(outcome.Error);
        var (label, tag) = outcome.Value;
        return McpToolResults.Ok(
            new McpTagDeleted("tag", tagId, label, tag.MovieCount, tag.SceneCount, tag.MovieIds ?? []),
            $"Deleted the tag {McpSummary.Name(label)} (id {tagId}); it came off {MoviesAndScenes(tag.MovieCount, tag.SceneCount)}.");
    }

    [McpServerTool(Name = "ignore_tags", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(TagBulkResult))]
    [Description("Ignore up to 500 tags at once, as the Tags page's Ignore does: each is deleted, taken off every movie and scene, and no longer added by metadata naming it. This leaves a rule for each name, which list_tag_rules lists and remove_tag_rule removes. The genres are updated in Javbuddy; an .nfo file is only written if the setting Resolve .nfo drift automatically allows it. A tag with subtags is skipped, and every id must name a tag list_tags lists, or nothing is ignored. Creating a tag again doesn't restore its links, so check the counts in list_tags first; bulk_update_movies with the returned movieIds can put it back on the movies. Returns how many were ignored (updated), what each was on (tags), and the skipped ones with the reason.")]
    public async Task<CallToolResult> IgnoreTags(
        [Description("The tags' ids (1-500).")] int[] tagIds,
        CancellationToken ct = default)
    {
        // A list that is too long is refused below, before anything is looked up.
        if (tagIds.Length <= McpLibraryTools.MaxBulkTags && await McpResolvers.CheckNoActorTagAsync(tagIds, tags, ct) is { } actorTag)
        {
            return McpToolResults.Error(actorTag);
        }
        var outcome = await ApiTagOperations.IgnoreManyAsync(tagIds, McpLibraryTools.MaxBulkTags, tags, ct);
        if (!outcome.IsSuccess) return McpToolResults.Error(outcome.Error);
        var (result, takenOff) = outcome.Value;
        return McpToolResults.Ok(
            result,
            $"Ignored {McpSummary.Count(result.Updated, "tag")}{Loss(takenOff, "came off")}."
                + (result.Skipped is { Count: > 0 } skipped ? $" Skipped {McpSummary.Count(skipped.Count, "tag")} (see skipped)." : ""));
    }

    /// <summary>"; it came off 2 movies and 1 scene", or nothing without a tag. One that had several of the tags counts
    /// once.</summary>
    private static string Loss(TagsTakenOff takenOff, string verb) => takenOff.Tags.Count switch
    {
        0 => "",
        1 => $"; it {verb} {MoviesAndScenes(takenOff.Movies, takenOff.Scenes)}",
        _ => $"; they {verb} {MoviesAndScenes(takenOff.Movies, takenOff.Scenes)}",
    };

    private static string MoviesAndScenes(int movies, int scenes) => $"{McpSummary.Count(movies, "movie")} and {McpSummary.Count(scenes, "scene")}";

    [McpServerTool(Name = "merge_actors", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(ActorDetail))]
    [Description("Merge one actor into another, as the Merge dialog does, and delete the merged one. The target keeps its profile, fills in what it lacks from the source, and takes the source's names as aliases, their movies and their photos. It is also marked as a favorite, retired or transgender if the source was; the summary says which are new. An unidentified performer's name, profile and marks aren't taken over. An .nfo file is only written if the setting Resolve .nfo drift automatically allows it. Merging into itself or into an unidentified performer is refused. Returns the target afterwards.")]
    public async Task<CallToolResult> MergeActors(
        [Description("The id of the actor to merge away (id in actor results).")] int sourceActorId,
        [Description("The id of the actor to keep (id in actor results).")] int targetActorId,
        CancellationToken ct = default)
    {
        // Never the .nfo files: rewriting them is REST-only (updateNfoOnDisk), for a person to decide on.
        var outcome = await ApiActorOperations.MergeWithMarksAsync(sourceActorId, targetActorId, updateNfoOnDisk: false, actors, actorMerges, ct);
        if (!outcome.IsSuccess) return McpToolResults.Error(outcome.Error);
        var (target, newMarks) = outcome.Value;
        return McpToolResults.Ok(target, $"Merged actor {sourceActorId} into {McpSummary.Name(target.Name)} (id {target.Id}).{MarksNote(newMarks)}");
    }

    private static string MarksNote(ActorMarks marks)
    {
        var names = new List<string>();
        if (marks.Favorite) names.Add("a favorite");
        if (marks.Retired) names.Add("retired");
        if (marks.Transgender) names.Add("transgender");
        return names.Count switch
        {
            0 => "",
            1 => $" Now also marked as {names[0]}, as the merged actor was.",
            _ => $" Now also marked as {string.Join(", ", names.SkipLast(1))} and {names[^1]}, as the merged actor was.",
        };
    }

    [McpServerTool(Name = "merge_tags", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(TagBulkResult))]
    [Description("Merge up to 500 tags into one, as the Tags page's Merge does: their movies and scenes get the target instead, their subtags move to it, and they're deleted. The target among sourceTagIds is skipped. Every id must name a tag list_tags lists, or nothing is merged. list_tag_rules lists the rules createReplacementRule adds, and remove_tag_rule removes one. Creating a merged tag again doesn't restore its links, so check the counts in list_tags first; bulk_update_movies can only put it on the movieIds you give it. Returns how many were merged, and how many movies and scenes had each (tags).")]
    public async Task<CallToolResult> MergeTags(
        [Description("The ids of the tags to merge away (1-500; id in list_tags).")] int[] sourceTagIds,
        [Description("The id of the tag to keep (id in list_tags).")] int targetTagId,
        [Description("true also makes metadata naming a merged tag add the target from now on (default false).")] bool? createReplacementRule = null,
        CancellationToken ct = default)
    {
        // A list that is too long is refused below, before anything is looked up.
        if (sourceTagIds.Length <= MaxMergeTags && await McpResolvers.CheckNoActorTagAsync([.. sourceTagIds, targetTagId], tags, ct) is { } actorTag)
        {
            return McpToolResults.Error(actorTag);
        }
        var outcome = await ApiTagOperations.MergeManyAsync(sourceTagIds, targetTagId, createReplacementRule ?? ApiTagOperations.CreateReplacementRuleByDefault, MaxMergeTags, tags, ct);
        if (!outcome.IsSuccess) return McpToolResults.Error(outcome.Error);
        var (result, takenOff) = outcome.Value;
        return McpToolResults.Ok(
            result,
            $"Merged {McpSummary.Count(result.Updated, "tag")} into tag {targetTagId}{Loss(takenOff, takenOff.Tags.Count == 1 ? "was on" : "were on")}.");
    }
}
