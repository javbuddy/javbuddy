using System.Text.Json.Nodes;

namespace Javbuddy.Tests.TestSupport;

/// <summary>Which differences <see cref="ContractSnapshot"/> calls breaking and which an addition.</summary>
public sealed class ContractSnapshotCompareTests
{
    private const string Response = """{"schemas":{"Movie":{"required":["id"],"properties":{"id":{"type":"integer"},"description":{"type":"string"}}}}}""";
    private const string Request = """{"schemas":{"Body":{"additionalProperties":false,"properties":{"sort":{"enum":["code"]}}}}}""";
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
    // Routes: a method, a status or an optional parameter may be added, not a required parameter.
    [InlineData(Route, "\"get\":{", "\"post\":{},\"get\":{", 0, 1)]
    [InlineData(Route, "\"200\":{}", "\"200\":{},\"404\":{}", 0, 1)]
    [InlineData(Route, "\"responses\"", "\"parameters\":[{\"name\":\"q\",\"in\":\"query\"}],\"responses\"", 0, 1)]
    [InlineData(Route, "\"responses\"", "\"parameters\":[{\"name\":\"q\",\"in\":\"query\",\"required\":true}],\"responses\"", 1, 0)]
    // Prose and order say nothing about the wire.
    [InlineData(Route, "\"responses\"", "\"tags\":[\"Movies\"],\"summary\":\"All movies\",\"responses\"", 0, 0)]
    public void Compare_TellsABreakingChangeFromAnAddition(string before, string old, string replacement, int breaking, int added)
    {
        var after = before.Replace(old, replacement);
        Assert.NotEqual(before, after);

        var differences = ContractSnapshot.Compare(
            ContractSnapshot.Normalize(JsonNode.Parse(before))!, ContractSnapshot.Normalize(JsonNode.Parse(after))!);

        Assert.Equal((breaking, added), (differences.Breaking.Count, differences.Added.Count));
    }
}
