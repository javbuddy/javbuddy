using System.ComponentModel;
using System.Text.Json;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Api;
using Javbuddy.Services.Tags;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Javbuddy.Services.Mcp;

/// <summary>MCP write tools for actors, tags and tag rules. The edits overwrite values without an undo, so they are hinted
/// destructive, as are taking an alias off and removing a tag rule. Each acts through the same service and shared operation
/// (<see cref="ApiActorOperations"/>, <see cref="ApiTagOperations"/>) as the REST write route it mirrors, and answers
/// the actor or tag afterwards, or the rule it removed. None deletes an actor, a tag or a file, or writes an
/// .nfo file itself: renaming an actor updates the cast of their movies in Javbuddy, and the .nfo only follows when automatic
/// drift resolution allows it.</summary>
[McpServerToolType]
public sealed class McpLibraryWriteTools(IActorService actors, ITagService tags, ITagRuleService tagRules)
{
    private static string ActorSummary(ActorDetail actor) => $"{McpSummary.Name(actor.Name)} (id {actor.Id}).";

    private static string NewlyLinked(int movies) =>
        movies == 0 ? "No movies were newly linked." : $"{McpSummary.Count(movies, "movie")} {McpSummary.Noun(movies, "was", "were")} newly linked.";

    private static string TagSummary(TagItem tag) => $"{McpSummary.Name(tag.Label)} (id {tag.Id}){(tag.NeedsReview ? ", awaiting review" : "")}.";

    [McpServerTool(Name = "add_actor", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(ActorDetail))]
    [Description("Add an actor by name. Nothing is looked up online; update_actor fills in the profile. Movies whose cast credits the name, in either order, are linked to the actor, and their cast then shows it family name first. A name another actor has, as their name or an alias and in either order, is refused, naming that actor's id, and so is one with a comma or a semicolon. Adding a deleted actor again makes a new one, without the old profile, aliases and photos. Returns the actor afterwards, with how many movies were linked as linkedMovies.")]
    public async Task<CallToolResult> AddActor(
        [Description("The given name, not the whole name; or the only name of an actor with a single one.")] string firstName,
        [Description("The family name; leave it out for a single name.")] string? lastName = null,
        CancellationToken ct = default) =>
        McpToolResults.From(
            await ApiActorOperations.CreateAsync(firstName, lastName, actors, ct),
            a => $"Added {ActorSummary(a)} {NewlyLinked(a.LinkedMovies ?? 0)}");

    [McpServerTool(Name = "update_actor", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(ActorDetail))]
    [Description("Change some of an actor's profile in Javbuddy. Only the fields given change; an empty string clears a text field or the birth date. A new name keeps the old one as an alias and updates the cast of the actor's movies in Javbuddy; an .nfo file is only written if the setting Resolve .nfo drift automatically allows it. A name another actor has, as their name or an alias, is refused, and so is a new first or last name with a comma or a semicolon. Returns the actor afterwards.")]
    public async Task<CallToolResult> UpdateActor(
        [Description("The actor's id (id in actor results).")] int actorId,
        [Description("The given name (can't be cleared). Javbuddy shows the name family name first.")] string? firstName = null,
        [Description("The family name.")] string? lastName = null,
        [Description("The Japanese name in kanji.")] string? japaneseNameKanji = null,
        [Description("The Japanese name in kana.")] string? japaneseNameKana = null,
        [Description("The birth date, as 1993-08-16.")] string? birthDate = null,
        [Description("The cup size, a letter A-K.")] string? cupSize = null,
        [Description("The height in whole centimeters, 1-300 (can't be cleared here).")] int? heightCm = null,
        [Description("The bust in whole centimeters, 1-300 (can't be cleared here).")] int? bustCm = null,
        [Description("The waist in whole centimeters, 1-300 (can't be cleared here).")] int? waistCm = null,
        [Description("The hips in whole centimeters, 1-300 (can't be cleared here).")] int? hipsCm = null,
        [Description("Whether the actor is retired.")] bool? isRetired = null,
        [Description("Whether the actor is transgender.")] bool? isTransgender = null,
        CancellationToken ct = default)
    {
        if (await actors.GetByIdAsync(actorId, ct) is not { } current)
        {
            return McpToolResults.Error(ApiError.ActorNotFound(actorId));
        }
        var body = McpMappers.ToBodyObject(new Dictionary<string, string?>
        {
            ["firstName"] = firstName,
            ["lastName"] = lastName,
            ["japaneseNameKanji"] = japaneseNameKanji,
            ["japaneseNameKana"] = japaneseNameKana,
            ["birthDate"] = birthDate,
            // The PATCH body takes a size only as it's spelled; an assistant may use any casing.
            ["cupSize"] = ActorPhysicalAttributesHelper.NormalizeCupSize(cupSize) ?? cupSize,
        });
        if (heightCm is { } height) body["heightCm"] = height;
        if (bustCm is { } bust) body["bustCm"] = bust;
        if (waistCm is { } waist) body["waistCm"] = waist;
        if (hipsCm is { } hips) body["hipsCm"] = hips;
        if (isRetired is { } retired) body["isRetired"] = retired;
        if (isTransgender is { } transgender) body["isTransgender"] = transgender;
        return McpToolResults.From(
            await ApiActorOperations.PatchAsync(current, JsonSerializer.SerializeToElement(body), actors, ct),
            a => $"Saved the profile of {McpSummary.Name(a.Name)} (id {a.Id}); the result has its values now."
                + (lastName is not null && a.IsPlaceholder ? " An unidentified performer's last name stays their movie's code." : ""));
    }

    [McpServerTool(Name = "set_actor_favorite", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(ActorDetail))]
    [Description("Set whether an actor is a favorite. Returns the actor afterwards.")]
    public async Task<CallToolResult> SetActorFavorite(
        [Description("The actor's id (id in actor results).")] int actorId,
        [Description("true to favorite, false to unfavorite.")] bool isFavorite,
        CancellationToken ct = default) =>
        McpToolResults.From(
            await ApiActorOperations.SetFavoriteAsync(actorId, isFavorite, actors, ct),
            a => $"{McpSummary.Name(a.Name)} (id {a.Id}) {(a.IsFavorite ? "is" : "isn't")} marked as a favorite.");

    [McpServerTool(Name = "add_actor_alias", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(ActorDetail))]
    [Description("Give an actor another name they're credited under. Movies whose cast credits the alias are linked to the actor, and their cast then shows the actor's own name; removing the alias doesn't undo this. If it answers a finished download's open question, automatic sorting may sort that download. A name that's already this actor's, or another actor's name or alias, is refused, naming that other actor's id. Returns the actor afterwards, with each alias's id and, as linkedMovies, how many movies weren't linked to the actor before.")]
    public async Task<CallToolResult> AddActorAlias(
        [Description("The actor's id (id in actor results).")] int actorId,
        [Description("The alias: one name, at most 200 characters, without a comma, a semicolon, a line break or a control character.")] string name,
        CancellationToken ct = default) =>
        McpToolResults.From(
            await ApiActorOperations.AddAliasAsync(actorId, name, actors, ct),
            a => $"Added the alias to {ActorSummary(a)} {NewlyLinked(a.LinkedMovies ?? 0)}");

    // Takes an alias (a name) off an actor; it deletes no actor and no file.
    [McpServerTool(Name = "remove_actor_alias", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(ActorDetail))]
    [Description("Take an alias off an actor, by the alias id get_actor lists. Movies already linked to the actor stay linked, and their cast keeps the actor's own name; unlink_actor takes the actor out of a movie. Returns the actor afterwards.")]
    public async Task<CallToolResult> RemoveActorAlias(
        [Description("The actor's id (id in actor results).")] int actorId,
        [Description("The alias's id, from the actor's aliases.")] int aliasId,
        CancellationToken ct = default) =>
        McpToolResults.From(
            await ApiActorOperations.RemoveAliasAsync(actorId, aliasId, actors, ct),
            a => $"Removed the alias from {ActorSummary(a)}");

    [McpServerTool(Name = "create_tag", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(TagItem))]
    [Description("Add a tag, approved; with parentTagId, as a subtag of an approved top-level tag. A name another tag has is refused, naming that tag's id, and so is a name with ##, ›, a line break or a control character. If the name was on the ignore list, it is taken off it, so that metadata adds the tag again: the result then has ignoreLifted. Returns the tag, with a warning when metadata still won't add it.")]
    public async Task<CallToolResult> CreateTag(
        [Description("The tag's name, without its parent's.")] string name,
        [Description("The parent tag's id, to make it a subtag.")] int? parentTagId = null,
        CancellationToken ct = default)
    {
        if (await McpResolvers.CheckNoActorTagAsync(parentTagId is { } parent ? [parent] : [], tags, ct) is { } actorTag)
        {
            return McpToolResults.Error(actorTag);
        }
        return McpToolResults.From(
            await ApiTagOperations.CreateAsync(name, parentTagId, tags, ct),
            t => $"Created {TagSummary(t)}{TagOperationResult.CreatedNotes(t.IgnoreLifted ?? false, t.Warning)}");
    }

    [McpServerTool(Name = "update_tag", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(TagItem))]
    [Description("Rename a tag or change its parent. Only what's given changes. Renaming also approves the tag. The movies carrying it get their genres updated in Javbuddy; an .nfo file is only written if the setting Resolve .nfo drift automatically allows it. A name another tag has is refused, and so is a new name with ##, ›, a line break or a control character. Returns the tag afterwards.")]
    public async Task<CallToolResult> UpdateTag(
        [Description("The tag's id (id in list_tags).")] int tagId,
        [Description("The new name (can't be cleared).")] string? name = null,
        [Description("The id of the top-level tag to make it a subtag of.")] int? parentTagId = null,
        [Description("true makes it a top-level tag (not with parentTagId).")] bool? topLevel = null,
        CancellationToken ct = default)
    {
        if (await McpResolvers.CheckNoActorTagAsync(parentTagId is { } parent ? [tagId, parent] : [tagId], tags, ct) is { } actorTag)
        {
            return McpToolResults.Error(actorTag);
        }
        if (await tags.GetTagItemAsync(tagId, ct) is not { } current)
        {
            return McpToolResults.Error(ApiError.TagNotFound(tagId));
        }
        if (parentTagId is not null && topLevel == true)
        {
            return McpToolResults.Error(ApiError.Invalid("topLevel", "Send parentTagId or topLevel, not both."));
        }
        var body = McpMappers.ToBodyObject(new Dictionary<string, string?> { ["name"] = name });
        if (parentTagId is { } parentId) body["parentTagId"] = parentId;
        if (topLevel == true) body["parentTagId"] = null;
        return McpToolResults.From(
            await ApiTagOperations.PatchAsync(current, JsonSerializer.SerializeToElement(body), tags, ct),
            t => $"The tag is now {TagSummary(t)}");
    }

    // Only a rule goes: no tag, movie or file changes. So it's on by default, unlike the tools that make the rules.
    [McpServerTool(Name = "remove_tag_rule", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(TagRuleItem))]
    [Description("Remove a tag rule, an ignored name or a replacement, by the kind and ruleId list_tag_rules lists. Only metadata read from then on goes without it: tags already taken off movies don't come back by themselves, and a merged tag isn't restored. Another rule for the same name still applies, as does the setting that ignores names in a non-Latin script. Returns the removed rule, which can be added again on the Tags page.")]
    public async Task<CallToolResult> RemoveTagRule(
        [Description("The rule's kind: ignored or replacement.")] TagRuleKind kind,
        [Description("The rule's id within its kind (ruleId in list_tag_rules).")] int ruleId,
        CancellationToken ct = default) =>
        McpToolResults.From(
            await ApiTagOperations.RemoveRuleAsync(kind, ruleId, tagRules, ct),
            r => (r.TargetTagLabel is { } target
                    ? $"Removed the rule that replaced {McpSummary.Name(r.Name)} with {McpSummary.Name(target)}."
                    : $"Removed the rule that ignored {McpSummary.Name(r.Name)}.")
                + " This only affects metadata read from now on: tags already taken off movies don't come back by themselves.");
}
