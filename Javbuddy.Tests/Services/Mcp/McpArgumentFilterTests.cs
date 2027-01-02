using System.Text.Json;
using Javbuddy.Services.Api;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Mcp;
using Javbuddy.Tests.TestSupport;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Javbuddy.Tests.Services.Mcp;

public sealed class McpArgumentFilterTests
{
    private sealed record Box(int Id, string? Name);

    // An argument per type, those no tool takes today included. Only raw is required.
    private static CallToolResult Probe(
        JsonElement raw, JsonElement? any = null, string? text = null, int count = 0, int? number = null, long? big = null, double? real = null, decimal? exact = null,
        bool? flag = null, bool plainFlag = false, DateOnly? date = null, DateTime? time = null, Guid? guid = null,
        string[]? texts = null, int[]? numbers = null, bool[]? flags = null, List<int>? list = null, Box? box = null, Box[]? boxes = null,
        McpTagSort? sort = null) =>
        new() { Content = [new TextContentBlock { Text = $"{text}{count}{number}{big}{real}{exact}{flag}{plainFlag}{date}{time}{guid}{texts}{numbers}{flags}{list}{box}{boxes}{sort}{any?.ValueKind}{raw.ValueKind}" }] };

    private static CallToolResult Edit(int movieId, string title, McpTagSort sort, int? take = null, string[]? codes = null, int[]? tagIds = null, bool? desc = null) =>
        new() { Content = [new TextContentBlock { Text = $"{movieId} {title} {sort} {take} {codes?.Length} {tagIds?.Length} {desc}" }] };

    private static readonly McpServerTool ProbeTool = McpServerTool.Create(Probe, new() { Name = "probe" });

    private static readonly McpServerTool EditTool = McpServerTool.Create(Edit, new() { Name = "edit" });

    private static readonly McpServerTool ReadTool = McpServerTool.Create(Edit, new() { Name = "read", ReadOnly = true });

    private static readonly string[] Values =
    [
        "null", "true", "false", "0", "12", "-1", "-0", "1.0", "1e2", "1.5", "1e-1", "2147483647", "2147483648", "-2147483649",
        "9223372036854775808", "1e400", "\"\"", "\" \"", "\"abc\"", "\"12\"", "\" 12\"", "\"12 \"", "\"+12\"", "\"012\"", "\"12.0\"", "\"1e2\"",
        "\"2147483648\"", "\"true\"", "\"null\"", "\"NaN\"", "\"[1]\"", "\"2024-05-01\"", "\"2024-05-01T10:00:00Z\"", "\"01/05/2024\"",
        "\"b0a7a1c8-33f8-4c6b-8a52-6f3f3c0a3c11\"", "\"newest\"", "\"NEWEST\"", "\"\\ud800\"", "\"\\ud83d\\ude00\"",
        "[]", "[1]", "[\"1\"]", "[1,\"x\"]", "[null]", "[\"a\",null]", "[\"a\",1]", "[true]", "[[1]]", "[{}]", "[\"\\ud800\"]", "[1.0]", "[2147483648]",
        "{}", "{\"id\":1}", "{\"ID\":\"1\",\"name\":null}", "{\"id\":\"x\"}", "{\"id\":1,\"name\":2}", "{\"id\":1,\"other\":2}", "[{\"id\":1}]", "[{\"id\":\"x\"}]",
    ];

    public static TheoryData<string> ProbeArguments =>
        new(ProbeTool.ProtocolTool.InputSchema.GetProperty("properties").EnumerateObject().Select(p => p.Name));

    /// <summary>The check refuses a value exactly when calling the tool itself throws over it.</summary>
    [Theory]
    [MemberData(nameof(ProbeArguments))]
    public async Task Types_AreRefusedExactlyWhereTheSdksBindingFails(string argument)
    {
        var bound = 0;
        foreach (var value in Values)
        {
            var json = argument == "raw" ? $$"""{"raw": {{value}}}""" : $$"""{"raw": 1, "{{argument}}": {{value}}}""";
            bool binds;
            try
            {
                await ProbeTool.InvokeAsync(McpToolCall.Create(ProbeTool, json));
                binds = true;
            }
            catch (Exception exception) when (exception is not NSubstitute.Exceptions.SubstituteException)
            {
                binds = false;
            }

            var errors = McpArgumentTypes.Check(ProbeTool, McpToolCall.Arguments(json));

            Assert.True(binds == (errors.Count == 0), $"{argument} = {value}: the SDK {(binds ? "binds" : "refuses")} it, the check said {string.Join(" ", errors.Values.SelectMany(e => e))}");
            if (binds) bound++;
        }

        // Both answers occurred (a JsonElement takes anything), so neither side always says the same.
        Assert.InRange(bound, 1, argument is "any" or "raw" ? Values.Length : Values.Length - 1);
    }

    [Theory]
    [InlineData("""{"take": "abc"}""", "take must be a whole number, such as 12.")]
    [InlineData("""{"take": 1.5}""", "take must be a whole number, such as 12.")]
    [InlineData("""{"take": 1.0}""", "take must be a whole number, such as 12.")]
    [InlineData("""{"take": 1e2}""", "take must be a whole number, such as 12.")]
    [InlineData("""{"take": {}}""", "take must be a whole number, such as 12.")]
    [InlineData("""{"take": "\ud800"}""", "take must be a whole number, such as 12.")]
    [InlineData("""{"take": 3000000000}""", "take must be a whole number from -2147483648 to 2147483647.")]
    [InlineData("""{"take": "-3000000000"}""", "take must be a whole number from -2147483648 to 2147483647.")]
    [InlineData("""{"codes": "ABC-1"}""", "codes must be a list of text.")]
    [InlineData("""{"codes": ["ABC-1", 5]}""", "Item 2 of codes must be text.")]
    [InlineData("""{"tagIds": 5}""", "tagIds must be a list of whole numbers.")]
    [InlineData("""{"tagIds": [5, 6, null]}""", "Item 3 of tagIds must be a whole number, such as 12.")]
    [InlineData("""{"tagIds": [3000000000]}""", "Item 1 of tagIds must be a whole number from -2147483648 to 2147483647.")]
    [InlineData("""{"desc": "true"}""", "desc must be true or false, without quotes.")]
    [InlineData("""{"desc": 1}""", "desc must be true or false.")]
    [InlineData("""{"title": 5}""", "title must be text.")]
    [InlineData("""{"title": "\ud800"}""", "title must be text without broken Unicode characters.")]
    public void AWrongType_IsNamed_WithWhatTheArgumentTakes(string json, string message)
    {
        var error = Assert.Single(McpArgumentTypes.Check(EditTool, McpToolCall.Arguments(json)));

        Assert.Equal(McpToolCall.Arguments(json).Keys.Single(), error.Key);
        Assert.Equal([message], error.Value);
    }

    [Fact]
    public void EverythingWrong_IsNamedInOneError_TheMissingOnesFirst()
    {
        var error = McpArgumentFilter.Check(EditTool, McpToolCall.Arguments("""{"take": "abc", "sort": "x", "title": null, "codes": "secret", "extra": {}}""")).Error!;

        Assert.Equal(ApiErrorKind.Invalid, error.Kind);
        Assert.Equal(
            "edit requires movieId, title; it takes movieId, title, sort, take, codes, tagIds, desc. take must be a whole number, such as 12. "
            + "sort must be one of name, mostUsed, leastUsed, newest. codes must be a list of text.",
            error.Message);
        Assert.Equal(["movieId", "title", "take", "sort", "codes"], error.FieldErrors!.Keys);
    }

    [Fact]
    public void WhatWorks_IsPassedOn_WithEnumsAsTheSchemaSpellsThem()
    {
        var arguments = McpArgumentFilter.Check(EditTool, McpToolCall.Arguments("""{"movieId": "3", "title": "T", "sort": " Newest ", "take": null, "extra": 1}""")).Value!;

        Assert.Equal(["movieId", "title", "sort", "take", "extra"], arguments.Keys);
        Assert.Equal("3", arguments["movieId"].GetString());
        Assert.Equal("newest", arguments["sort"].GetString());
    }

    // ---- names that are almost right ----

    private static ApiError Refused(string json) => McpArgumentFilter.Check(EditTool, McpToolCall.Arguments(json)).Error!;

    [Fact]
    public void ANearMiss_IsRefused_ByAToolThatIsNotReadOnly()
    {
        const string Json = """{"movieId": 3, "title": "T", "sort": "name", "tags": [1], "page": 2}""";

        var error = Refused(Json);

        Assert.Equal(ApiErrorKind.Invalid, error.Kind);
        Assert.Equal("edit has no tags; did you mean tagIds? If not, leave it out.", error.Message);
        Assert.Equal(["tagIds"], error.FieldErrors!.Keys);
        Assert.True(McpArgumentFilter.Check(ReadTool, McpToolCall.Arguments(Json)).IsSuccess);
    }

    [Fact]
    public void ANearMissOfARequiredArgument_IsOneMistake()
    {
        Assert.Equal("edit has no movie_id; did you mean movieId? If not, leave it out.", Refused("""{"movie_id": 3, "title": "T", "sort": "name"}""").Message);
        // A null in the right place is the same as leaving it out.
        Assert.Equal("edit has no id; did you mean movieId? If not, leave it out.", Refused("""{"id": 3, "movieId": null, "title": "T", "sort": "name"}""").Message);

        var more = Refused("""{"movie": 3, "sort": "name", "take": "abc", "desk": true}""");
        Assert.Equal(
            "edit requires title; it takes movieId, title, sort, take, codes, tagIds, desc. edit has no movie; did you mean movieId? "
            + "edit has no desk; did you mean desc? If not, leave them out. take must be a whole number, such as 12.",
            more.Message);
        Assert.Equal(["title", "movieId", "desc", "take"], more.FieldErrors!.Keys);
    }

    [Fact]
    public void ANearMiss_IsNotRefused_WhenItRepeatsAnArgumentOrIsNull()
    {
        Assert.True(McpArgumentFilter.Check(EditTool, McpToolCall.Arguments(
            """{"movieId": 3, "title": "T", "sort": "name", "movie": 3, "id": 3, "titles": ["T"], "takee": null}""")).IsSuccess);
    }

    [Fact]
    public void NearMisses_AreCleaned_AndFiveAreShown()
    {
        Assert.Equal("edit has no desc with extra characters in its name; did you mean desc? If not, leave it out.",
            Refused("""{"movieId": 3, "title": "T", "sort": "name", "desc\n": true}""").Message);
        Assert.Equal("edit has no takee; did you mean take? If not, leave it out.",
            Refused("""{"movieId": 3, "title": "T", "sort": "name", "<ta\u202ekee>\n": 5}""").Message);
        // The one that counts is found behind any number of others.
        Assert.Equal("edit has no takee; did you mean take? If not, leave it out.",
            Refused("""{"movieId": 3, "title": "T", "sort": "name", "aaaa1": 1, "aaaa2": 1, "aaaa3": 1, "aaaa4": 1, "aaaa5": 1, "aaaa6": 1, "takee": 5}""").Message);
        var many = Refused("""{"movieId": 3, "title": "T", "sort": "name", "ta_ke": 1, "t_ake": 1, "tak_e": 1, "take_": 1, "_take": 1, "takee": 1, "takes": 1}""").Message;
        Assert.Equal(5, many.Split("did you mean take?").Length - 1);
        Assert.EndsWith("? If not, leave them out. 2 more arguments have names that are almost right.", many);
    }

    // ---- the filters together ----

    private static Task<CallToolResult> CallAsync(string json, Func<CallToolResult> answer, McpServerTool? tool = null) =>
        McpUnknownArgumentFilter.Apply(McpMaintenanceFilter.Apply(McpArgumentFilter.Apply((_, _) => ValueTask.FromResult(answer()))))(
            McpToolCall.Create(tool ?? ReadTool, json), CancellationToken.None).AsTask();

    private const string Good = """{"movieId": 3, "title": "T", "sort": "name", "takee": 5}""";

    private static string Text(CallToolResult result) => Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;

    [Fact]
    public async Task UnknownArguments_AreNamedInTheErrorsOfTheOtherFiltersToo()
    {
        var wrong = await CallAsync("""{"movieId": 3, "title": 1, "sort": "name", "takee": 5}""", () => throw new InvalidOperationException("The tool mustn't run."));
        var maintenance = await CallAsync(Good, () => throw new DatabaseMaintenanceException(new TimeoutException()));

        Assert.True(wrong.IsError);
        Assert.Equal("Invalid arguments: title must be text. (arguments: title) Ignored unknown arguments: takee (did you mean take?).", Text(wrong));
        Assert.True(maintenance.IsError);
        Assert.StartsWith("Not available: ", Text(maintenance));
        Assert.EndsWith(" Ignored unknown arguments: takee (did you mean take?).", Text(maintenance));
    }

    [Fact]
    public async Task ARefusedName_IsOnlyInTheError_AndTheToolNeverRuns()
    {
        var result = await CallAsync("""{"movieId": 3, "title": "T", "sort": "name", "takee": 5, "page": 2}""", () => throw new InvalidOperationException("The tool mustn't run."), EditTool);

        Assert.True(result.IsError);
        Assert.Equal("Invalid arguments: edit has no takee; did you mean take? If not, leave it out. (arguments: take) Ignored unknown arguments: page.", Text(result));
    }

    [Fact]
    public async Task UnknownArguments_AreNamedAfterTheSummary_AndTheJsonStaysAsItIs()
    {
        var plain = McpToolResults.Ok(new[] { 1, 2 }, "2 things.");

        var result = await CallAsync(Good, () => McpToolResults.Ok(new[] { 1, 2 }, "2 things."));

        Assert.Equal("2 things. Ignored unknown arguments: takee (did you mean take?).", Assert.IsType<TextContentBlock>(result.Content[0]).Text);
        Assert.Equal(Assert.IsType<TextContentBlock>(plain.Content[1]).Text, Assert.IsType<TextContentBlock>(result.Content[1]).Text);
        Assert.Equal(2, result.Content.Count);
        Assert.Equal(plain.StructuredContent!.Value.GetRawText(), result.StructuredContent!.Value.GetRawText());
    }

    [Fact]
    public async Task UnknownArguments_GetATextOfTheirOwn_WhenTheResultHasNone()
    {
        var empty = await CallAsync(Good, () => new CallToolResult());
        var image = await CallAsync(Good, () => new CallToolResult { Content = [ImageContentBlock.FromBytes(new byte[] { 1 }, "image/png")] });

        Assert.Equal("Ignored unknown arguments: takee (did you mean take?).", Text(empty));
        Assert.Equal(2, image.Content.Count);
        Assert.IsType<ImageContentBlock>(image.Content[0]);
        Assert.Equal("Ignored unknown arguments: takee (did you mean take?).", Assert.IsType<TextContentBlock>(image.Content[1]).Text);
    }
}
