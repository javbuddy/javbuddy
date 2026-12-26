using System.Net;
using System.Text.Json.Nodes;
using Javbuddy.Services.Common;

namespace Javbuddy.Services.Javinizer;

/// <summary>The sorting layout Javbuddy can read, as javinizer-go settings.</summary>
public static class JavinizerLayout
{
    /// <summary>The settings under <c>output:</c>. Most are javinizer-go's defaults, set as well so that the user's own
    /// config can't change them for a sort.</summary>
    private static readonly Dictionary<string, string?> Output = new()
    {
        ["operation_mode"] = "organize",
        ["folder_format"] = "<ID>",
        [SubfolderFormat] = null,
        ["file_format"] = "<ID><IF:MULTIPART>-pt<PART></IF>",
        ["poster_format"] = "poster.jpg",
        ["fanart_format"] = "fanart.jpg",
        ["trailer_format"] = "<ID>-trailer.mp4",
        ["screenshot_folder"] = "extrafanart",
        ["screenshot_format"] = "fanart<INDEX>.jpg",
        ["actress_folder"] = ".actors"
    };

    /// <summary>The one setting that is a list; Javbuddy needs it empty.</summary>
    private const string SubfolderFormat = "subfolder_format";

    public static IReadOnlyCollection<string> OutputSettings => Output.Keys;

    /// <summary>What a setting under <c>output:</c> has to be, as written in javinizer-go's config.</summary>
    public static string Describe(string setting) => Output[setting] ?? "[]";

    /// <summary>What a setting under <c>output:</c> has to be, as JSON.</summary>
    public static JsonNode ToJson(string setting) => Output[setting] is { } value ? JsonValue.Create(value) : new JsonArray();

    /// <summary>These settings under <c>output:</c>, as JSON.</summary>
    public static JsonObject ToOutput(IEnumerable<string> settings) =>
        new(settings.Select(s => KeyValuePair.Create(s, (JsonNode?)ToJson(s))));

    /// <summary>The overrides of a profile with the whole layout.</summary>
    public static JsonObject ToOverrides() => new()
    {
        ["output"] = ToOutput(Output.Keys),
        ["metadata"] = new JsonObject
        {
            ["nfo"] = new JsonObject { ["enabled"] = true, ["filename_template"] = "<ID>.nfo" }
        }
    };
}

/// <summary>Whether javinizer-go has Javbuddy's layout profile. <see cref="Error"/> is set when that couldn't be read.</summary>
public sealed record LayoutProfileStatus(bool IsSetUp, string? Error = null);

public interface IJavinizerLayoutProfileService
{
    Task<LayoutProfileStatus> GetStatusAsync(CancellationToken ct = default);

    /// <summary>Creates the profile; one that exists is left as it is. Only ever called on an explicit user action.</summary>
    Task<OperationResult> SetUpAsync(CancellationToken ct = default);

    /// <summary>Sets <paramref name="settings"/> (names under <c>output:</c>) in the profile to what Javbuddy needs, leaving
    /// the user's other changes alone, and moves the job to the profile. When there is none, creates it with just these
    /// settings, so that the rest of the user's own config still applies. Only ever called on an explicit user action.</summary>
    Task<OperationResult> FixAsync(string jobId, IReadOnlyCollection<string> settings, CancellationToken ct = default);
}

/// <summary>Manages the javinizer-go profile that Torrent sort uses, so that nobody has to edit javinizer-go's config.
/// The profile existing is what turns it on: without it, javinizer-go's own settings apply.</summary>
public sealed class JavinizerLayoutProfileService(IJavinizerClient javinizerClient) : IJavinizerLayoutProfileService
{
    public const string Slug = "javbuddy";

    public async Task<LayoutProfileStatus> GetStatusAsync(CancellationToken ct = default)
    {
        var result = await FindAsync(ct);
        return result switch
        {
            { Success: true } => new LayoutProfileStatus(true),
            { Status: HttpStatusCode.NotFound } => new LayoutProfileStatus(false),
            _ => new LayoutProfileStatus(false, result.ErrorMessage ?? "Could not read javinizer-go's profiles.")
        };
    }

    public Task<OperationResult> SetUpAsync(CancellationToken ct = default) => CreateAsync(JavinizerLayout.ToOverrides(), ct);

    /// <summary>The profile, or status 404. javinizer-go also looks a profile up by its name, so a profile of the user's own
    /// that happens to be called "Javbuddy" doesn't count.</summary>
    private async Task<JavinizerProfileResult> FindAsync(CancellationToken ct)
    {
        var result = await javinizerClient.GetProfileAsync(Slug, ct);
        return result is { Success: true, Profile: { } profile } && profile.Slug != Slug
            ? new JavinizerProfileResult(false, null, null, HttpStatusCode.NotFound)
            : result;
    }

    private async Task<OperationResult> CreateAsync(JsonObject overrides, CancellationToken ct)
    {
        var result = await javinizerClient.CreateProfileAsync(new JavinizerProfileDto
        {
            Slug = Slug,
            Name = "Javbuddy",
            Description = "The folder and file names Javbuddy can read. Javbuddy's Torrent sort uses this profile while it exists.",
            Overrides = overrides
        }, ct);
        return result.Success || result.Status == HttpStatusCode.Conflict
            ? OperationResult.Ok()
            : OperationResult.Fail(result.ErrorMessage ?? "javinizer-go didn't create the profile.");
    }

    public async Task<OperationResult> FixAsync(string jobId, IReadOnlyCollection<string> settings, CancellationToken ct = default)
    {
        var current = await FindAsync(ct);
        OperationResult saved;
        if (current is { Success: true, Profile: { } profile })
        {
            saved = await UpdateAsync(profile, settings, ct);
        }
        else if (current.Status == HttpStatusCode.NotFound)
        {
            saved = await CreateAsync(new JsonObject { ["output"] = JavinizerLayout.ToOutput(settings) }, ct);
        }
        else
        {
            saved = OperationResult.Fail(current.ErrorMessage ?? "Could not read javinizer-go's profiles.");
        }

        return saved.Success ? await javinizerClient.SetJobProfileAsync(jobId, Slug, ct) : saved;
    }

    private async Task<OperationResult> UpdateAsync(JavinizerProfileDto profile, IReadOnlyCollection<string> settings, CancellationToken ct)
    {
        profile.Overrides ??= [];
        if (profile.Overrides["output"] is not JsonObject output)
        {
            profile.Overrides["output"] = output = [];
        }

        // The profile can be right already, when the job was started without it.
        var wrong = settings.Where(s => !JsonNode.DeepEquals(output[s], JavinizerLayout.ToJson(s))).ToList();
        if (wrong.Count == 0) return OperationResult.Ok();

        foreach (var setting in wrong)
        {
            output[setting] = JavinizerLayout.ToJson(setting);
        }

        var result = await javinizerClient.UpdateProfileAsync(profile, ct);
        return result.Success ? OperationResult.Ok() : OperationResult.Fail(result.ErrorMessage ?? "javinizer-go didn't save the profile.");
    }
}
