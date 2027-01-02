using System.Text.Json.Nodes;

namespace Javbuddy.Tests.TestSupport;

/// <summary>Which differences <see cref="ContractSnapshot"/> calls breaking and which it allows.</summary>
public sealed class ContractSnapshotCompareTests
{
    private const string Response = """{"schemas":{"Movie":{"required":["id"],"properties":{"id":{"type":"integer"},"description":{"type":"string"}}}}}""";
    private const string Request = """{"schemas":{"Body":{"additionalProperties":false,"properties":{"sort":{"enum":["code"]}}}}}""";
    private const string NullableRequest = """{"schemas":{"Body":{"additionalProperties":false,"properties":{"sort":{"oneOf":[{"enum":["code"],"type":"string"},{"type":"null"}]}}}}}""";
    private const string Limited = """{"tools":{"list":{"inputSchema":{"properties":{"take":{"minimum":1,"maximum":50,"default":25}}}}}}""";
    private const string Prompt = """{"prompts":{"upload":{"inputSchema":{"required":["folder"],"properties":{"folder":{},"album":{}}}}}}""";
    private const string Route = """{"paths":{"/movies":{"get":{"responses":{"200":{}}}}}}""";

    [Theory]
    // Responses: a field may be added, not removed, renamed or retyped.
    [InlineData(Response, "\"description\":{", "\"note\":{", 1, 1)]
    [InlineData(Response, ",\"description\":{\"type\":\"string\"}", "", 1, 0)]
    [InlineData(Response, "\"integer\"", "[\"integer\",\"null\"]", 1, 0)]
    [InlineData(Response, "[\"id\"]", "[]", 1, 0)]
    [InlineData(Response, "\"required\":[\"id\"],", "\"required\":[\"id\",\"note\"],", 0, 1)]
    [InlineData(Response, "{\"id\":{", "{\"note\":{\"type\":\"string\"},\"id\":{", 0, 1)]
    // Requests: an optional field and an enum value may be added, not a required field or a new restriction.
    [InlineData(Request, "{\"sort\":{", "{\"note\":{},\"sort\":{", 0, 1)]
    [InlineData(Request, "\"properties\"", "\"required\":[\"sort\"],\"properties\"", 1, 0)]
    [InlineData(Request, "[\"code\"]", "[\"code\",\"title\"]", 0, 1)]
    [InlineData(Request, "[\"code\"]", "[\"title\"]", 1, 1)]
    [InlineData(Request, "\"enum\"", "\"maxLength\":5,\"enum\"", 1, 0)]
    [InlineData(NullableRequest, "[\"code\"]", "[\"code\",\"title\"]", 0, 1)]
    [InlineData(NullableRequest, "[\"code\"]", "[\"title\"]", 1, 1)]
    [InlineData(NullableRequest, ",{\"type\":\"null\"}", "", 1, 0)]
    // Limits: a looser one or none takes nothing from a client, a tighter or a new one on what was there does, and a new default too.
    [InlineData(Limited, "50", "100", 0, 1)]
    [InlineData(Limited, "50", "9", 1, 0)]
    [InlineData(Limited, "\"minimum\":1", "\"minimum\":0", 0, 1)]
    [InlineData(Limited, "\"minimum\":1", "\"minimum\":2", 1, 0)]
    [InlineData(Limited, "\"maximum\":50,", "", 0, 1)]
    [InlineData(Limited, "\"maximum\"", "\"maxItems\":10,\"maximum\"", 1, 0)]
    [InlineData(Limited, "25", "30", 1, 0)]
    [InlineData(Limited, "\"take\":{", "\"ids\":{\"maxItems\":10},\"take\":{", 0, 1)]
    [InlineData(Limited, "\"list\":{", "\"find\":{\"inputSchema\":{\"properties\":{\"take\":{\"maximum\":10}}}},\"list\":{", 0, 1)]
    // Prompts: another one or an optional argument may be added, not a required argument, and none may go.
    [InlineData(Prompt, "\"upload\":{", "\"other\":{},\"upload\":{", 0, 1)]
    [InlineData(Prompt, "\"album\":{}", "\"album\":{},\"note\":{}", 0, 1)]
    [InlineData(Prompt, "[\"folder\"]", "[\"folder\",\"album\"]", 1, 0)]
    [InlineData(Prompt, ",\"album\":{}", "", 1, 0)]
    // Routes: a method or an optional parameter may be added, not a required parameter, nor a status an accepted request may now get.
    [InlineData(Route, "\"get\":{", "\"post\":{},\"get\":{", 0, 1)]
    [InlineData(Route, "\"200\":{}", "\"200\":{},\"404\":{}", 1, 0)]
    [InlineData(Route, "\"responses\"", "\"parameters\":[{\"name\":\"q\",\"in\":\"query\"}],\"responses\"", 0, 1)]
    [InlineData(Route, "\"responses\"", "\"parameters\":[{\"name\":\"q\",\"in\":\"query\",\"required\":true}],\"responses\"", 1, 0)]
    // Prose and order say nothing about the wire.
    [InlineData(Route, "\"responses\"", "\"tags\":[\"Movies\"],\"summary\":\"All movies\",\"responses\"", 0, 0)]
    public void Compare_TellsABreakingChangeFromAnAllowedOne(string before, string old, string replacement, int breaking, int allowed)
    {
        var after = before.Replace(old, replacement);
        Assert.NotEqual(before, after);

        var differences = ContractSnapshot.Compare(
            ContractSnapshot.Normalize(JsonNode.Parse(before))!, ContractSnapshot.Normalize(JsonNode.Parse(after))!);

        Assert.Equal((breaking, allowed), (differences.Breaking.Count, differences.Allowed.Count));
    }
}
