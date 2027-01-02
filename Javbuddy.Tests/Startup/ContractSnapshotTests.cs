using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Javbuddy.Services.Api;
using Javbuddy.Services.Images;
using Javbuddy.Services.Mcp;
using Javbuddy.Services.Nfo;
using Javbuddy.Startup.Api;
using Javbuddy.Tests.TestSupport;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Javbuddy.Tests.Startup;

/// <summary>Holds /api/v1 and the MCP tools and prompts to the contract in docs/compatibility.md: a route, parameter, field, tool, prompt or
/// argument that is renamed, removed or retyped, and a value, default or limit that changes, fails here. How to accept an intended change is in the failure message
/// and in CONTRIBUTING.md, "Contract snapshots".</summary>
public sealed class ContractSnapshotTests(
    ApiAppFactory factory, McpAllowDestructiveEndpointsTests.AllowDestructiveAppFactory destructiveFactory, McpAllSettingsAppFactory allSettingsFactory)
    : IClassFixture<ApiAppFactory>, IClassFixture<McpAllowDestructiveEndpointsTests.AllowDestructiveAppFactory>, IClassFixture<McpAllSettingsAppFactory>
{
    [Fact]
    public async Task OpenApiDocument_IsTheCommittedOne()
    {
        var document = JsonNode.Parse(await factory.CreateClient().GetStringAsync("/api/v1/openapi.json"))!;

        // Not the server's address, which is the one the request came in on, nor the document's own version and title.
        ContractSnapshot.Verify("openapi.json", new JsonObject
        {
            ["paths"] = document["paths"]!.DeepClone(),
            ["components"] = document["components"]!.DeepClone(),
        });
    }

    [Fact]
    public async Task McpTools_AreTheCommittedOnes()
    {
        var tools = await ToolsAsync(factory);
        var withDestructive = await ToolsAsync(destructiveFactory);
        var withAll = await ToolsAsync(allSettingsFactory);
        // The limits only a tool's descriptions state go next to the argument they belong to, so a new tool or argument
        // brings its own along, and one on an argument that was there already shows as the restriction it is.
        foreach (var limit in McpLimits(withAll))
        {
            foreach (var tool in tools.Concat(withDestructive).Concat(withAll).Where(t => t.Key == limit.Tool))
            {
                var argument = Arguments(tool.Value!)[limit.Argument]!.AsObject();
                Assert.DoesNotContain(argument, member => member.Key is "maximum" or "maxItems" || (member.Key == "default" && member.Value is not null));
                argument[limit.Default is null ? "maxItems" : "maximum"] = limit.Max;
                if (limit.Default is { } fallback)
                {
                    argument["default"] = fallback;
                }
            }
        }

        // Apart, because moving a tool from one to the other is a breaking change too.
        ContractSnapshot.Verify("mcp-tools.json", new JsonObject
        {
            ["tools"] = new JsonObject(tools),
            ["destructiveTools"] = new JsonObject(withDestructive.ExceptBy(tools.Select(t => t.Key), t => t.Key)),
            ["watchHistoryTools"] = new JsonObject(withAll.ExceptBy(withDestructive.Select(t => t.Key), t => t.Key)),
        });
    }

    /// <summary>docs/mcp-tools.md lists every tool, with the purpose its description gives and what it takes to use it.
    /// Rewriting the page needs the same command as the snapshots.</summary>
    [Fact]
    public async Task McpToolsPage_ListsEveryTool()
    {
        var onByDefault = (await ToolsAsync(factory)).Select(t => t.Key).ToHashSet();
        var withDestructive = (await ToolsAsync(destructiveFactory)).Select(t => t.Key).ToHashSet();
        var tools = (await ToolsAsync(allSettingsFactory)).Select(t => new McpToolsPage.Tool(
            t.Key,
            (string)t.Value!["description"]!,
            (bool)t.Value["annotations"]!["readOnlyHint"]!,
            NeededSetting: onByDefault.Contains(t.Key) ? null : withDestructive.Contains(t.Key) ? "Mcp__AllowDestructive" : "Mcp__AllowWatchHistory"));

        ContractSnapshot.VerifyPagePart("docs/mcp-tools.md", McpToolsPage.Start, McpToolsPage.End, McpToolsPage.Tables([.. tools]));
    }

    /// <summary>The prompts as the server lists them, without their titles and descriptions. Their arguments are written as a
    /// tool's are, since the same changes break them: all are text, and a prompt has no schema of its own.</summary>
    [Fact]
    public async Task McpPrompts_AreTheCommittedOnes()
    {
        await using var client = await factory.ConnectMcpAsync();
        var prompts = await client.ListPromptsAsync(cancellationToken: CancellationToken.None);

        ContractSnapshot.Verify("mcp-prompts.json", new JsonObject
        {
            ["prompts"] = new JsonObject(prompts.Select(p => KeyValuePair.Create(p.Name, (JsonNode?)new JsonObject
            {
                ["inputSchema"] = new JsonObject
                {
                    ["properties"] = new JsonObject(p.ProtocolPrompt.Arguments!.Select(a => KeyValuePair.Create(a.Name, (JsonNode?)new JsonObject { ["type"] = "string" }))),
                    ["required"] = new JsonArray([.. p.ProtocolPrompt.Arguments!.Where(a => a.Required == true).Select(a => (JsonNode)a.Name)]),
                },
            }))),
        });
    }

    /// <summary>The script in docs/configuration.md is the one the prompt gives, with the default limits. Rewriting the page
    /// needs the same command as the snapshots.</summary>
    [Fact]
    public void UploadScriptInTheDocs_IsThePromptsOwn() =>
        ContractSnapshot.VerifyPagePart(
            "docs/configuration.md",
            "<!-- upload-script:start (made from the code, see \"Contract snapshots\" in CONTRIBUTING.md; don't edit by hand) -->",
            "<!-- upload-script:end -->",
            $"```bash\n{ActorPhotoUploadScript.Render("https://<host>", ImageUploadSettings.Default)}\n```");

    /// <summary>What the two schemas can't say, read from the code that decides it: which way each sort goes when
    /// <c>desc</c> is left out, and the limits that belong to no parameter, field or argument.</summary>
    [Fact]
    public void ValuesNoSchemaStates_AreTheCommittedOnes()
    {
        var descending = ApiMovieOperations.SortFields.Select(field =>
        {
            ApiMovieOperations.ResolveSort(field, null, [], out var sort);
            return KeyValuePair.Create(field, (JsonNode?)sort.Descending);
        });
        var years = Enumerable.Range(-1, 10_003).Where(year => ApiMovieOperations.YearError("year", year) is null).ToList();

        ContractSnapshot.Verify("contract-values.json", new JsonObject
        {
            ["api"] = new JsonObject
            {
                ["descendingByDefault"] = new JsonObject(descending),
                ["limits"] = new JsonObject
                {
                    ["filter.ranges.releaseYear"] = new JsonObject { ["minimum"] = years[0], ["maximum"] = years[^1] },
                    ["minutes a releaseId or fetchId lasts"] = ApiHandoffCache.Lifetime.TotalMinutes,
                    ["bytes of a JSON body of POST /actors/{id}/photos"] = new JsonObject { ["maximum"] = ActorPhotoApiEndpoints.MaxPhotoJsonBytes },
                    ["finished .nfo pushes kept"] = NfoDriftPushLauncher.KeptJobs,
                },
            },
            ["mcp"] = new JsonObject
            {
                ["limits"] = new JsonObject
                {
                    ["search_releases: releases returned"] = new JsonObject { ["maximum"] = McpDownloadTools.MaxReleases },
                },
            },
        });
    }

    /// <summary>What a tool takes at most of an argument, and its default when it's a <c>take</c>: every tool's
    /// <c>take</c>, and each list that has a limit. <see cref="McpLists_WithALimit_AreAllListed"/> notices a list left
    /// out here.</summary>
    private static List<(string Tool, string Argument, int Max, int? Default)> McpLimits(IEnumerable<KeyValuePair<string, JsonNode?>> tools) =>
    [
        .. tools.Where(t => Arguments(t.Value!)["take"] is not null).Select(t => t.Key == "search_library"
            ? (t.Key, "take", ApiSystemOperations.MaxSearchTake, (int?)ApiSystemOperations.DefaultSearchTake)
            : (t.Key, "take", McpPaging.MaxTake, McpPaging.DefaultTake)),
        ("approve_tags", "tagIds", McpLibraryTools.MaxBulkTags, null),
        ("bulk_update_movies", "movieIds", McpMovieWriteTools.MaxBulkMovies, null),
        ("check_codes", "codes", ApiMovieOperations.MaxStatusCodes, null),
        ("ignore_tags", "tagIds", McpLibraryTools.MaxBulkTags, null),
        ("merge_tags", "sourceTagIds", McpLibraryDestructiveTools.MaxMergeTags, null),
        ("remove_download", "downloadIds", McpDownloadDestructiveTools.MaxRemoveDownloads, null),
    ];

    private static JsonObject Arguments(JsonNode tool) => tool["inputSchema"]!["properties"]!.AsObject();

    private static bool IsList(JsonNode argument) => argument["items"] is not null;

    /// <summary><paramref name="count"/> times the same value the list <paramref name="argument"/> takes, an id nothing
    /// has.</summary>
    private static object[] Repeated(JsonNode argument, int count) => [.. Enumerable.Repeat(ValueFor(argument["items"]!), count)];

    private static object ValueFor(JsonNode schema) =>
        IsList(schema) ? Repeated(schema, 1)
        : schema["enum"] is { } values ? (string)values[0]!
        : (string?)schema["type"] == "string" ? "a"
        : 1_000_001;

    private static async Task<(bool IsError, string Text)> CallAsync(McpClient client, KeyValuePair<string, JsonNode?> tool, string argument, object value)
    {
        var arguments = (tool.Value!["inputSchema"]!["required"]?.AsArray() ?? [])
            .ToDictionary(name => (string)name!, name => (object?)ValueFor(Arguments(tool.Value)[(string)name!]!));
        arguments[argument] = value;
        var result = await client.CallToolAsync(tool.Key, arguments, cancellationToken: CancellationToken.None);
        return (result.IsError == true, Assert.IsType<TextContentBlock>(result.Content[0]).Text);
    }

    /// <summary>The limits the snapshot gives the tools are the ones they go by and the ones their descriptions state: one
    /// more is refused with an error that says the limit.</summary>
    [Fact]
    public async Task McpLimits_AreTheToolsOwn()
    {
        var tools = await ToolsAsync(allSettingsFactory);
        await using var client = await allSettingsFactory.ConnectMcpAsync();

        foreach (var (name, argument, max, fallback) in McpLimits(tools))
        {
            var tool = tools.Single(t => t.Key == name);
            var schema = Arguments(tool.Value!)[argument]!;

            var (isError, text) = await CallAsync(client, tool, argument, IsList(schema) ? Repeated(schema, max + 1) : max + 1);

            Assert.True(isError && Regex.IsMatch(text, $@"between 1 and {max}\b"), $"{name} with {max + 1} {argument}: {text}");
            if (fallback is not null)
            {
                Assert.Contains($"(1-{max}, default {fallback})", (string)schema["description"]!, StringComparison.Ordinal);
            }
            else
            {
                Assert.Matches($@"(\(1-|up to ){max}\b", $"{schema["description"]} {tool.Value!["description"]}");
            }
        }
    }

    /// <summary>A list argument <see cref="McpLimits"/> doesn't name has no limit: many times the same value is answered as
    /// one is.</summary>
    [Fact]
    public async Task McpLists_WithALimit_AreAllListed()
    {
        var tools = await ToolsAsync(allSettingsFactory);
        var limited = McpLimits(tools).Select(l => (l.Tool, l.Argument)).ToHashSet();
        await using var client = await allSettingsFactory.ConnectMcpAsync();
        var tried = 0;

        foreach (var tool in tools)
        {
            foreach (var (argument, schema) in Arguments(tool.Value!).Where(a => IsList(a.Value!) && !limited.Contains((tool.Key, a.Key))))
            {
                var one = await CallAsync(client, tool, argument, Repeated(schema!, 1));
                var many = await CallAsync(client, tool, argument, Repeated(schema!, 1001));
                Assert.True(one == many, $"{tool.Key} answers 1001 {argument} with \"{many.Text}\". If that's a limit, add it to McpLimits.");
                tried++;
            }
        }
        Assert.NotEqual(0, tried);
    }

    /// <summary>The tools as the server lists them, by name. Every one has an output schema, which the SDK derives from
    /// the result type with the options the result is written with, so it pins the result's fields.</summary>
    private static async Task<List<KeyValuePair<string, JsonNode?>>> ToolsAsync(ApiAppFactory app)
    {
        await using var client = await app.ConnectMcpAsync();
        var tools = await client.ListToolsAsync(cancellationToken: CancellationToken.None);
        Assert.All(tools, tool => Assert.True(tool.ProtocolTool.OutputSchema is not null, $"{tool.Name} has no output schema, so nothing pins its result fields."));
        return [.. tools.Select(tool => KeyValuePair.Create(tool.Name, JsonSerializer.SerializeToNode(tool.ProtocolTool, McpJsonUtilities.DefaultOptions)))];
    }
}
