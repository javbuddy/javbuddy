using System.Text.Json;
using Xunit.Sdk;

namespace Javbuddy.Tests.TestSupport;

/// <summary>What <see cref="McpOutputSchema"/> accepts and what it refuses.</summary>
public sealed class McpOutputSchemaTests
{
    private const string Fields = """{"type":"object","properties":{"fields":{"type":"object","additionalProperties":{"type":["string","null"]}}},"required":["fields"]}""";
    private const string TextFields = """{"type":"object","properties":{"fields":{"type":"object","additionalProperties":{"type":"string"}}}}""";
    private const string Referring = """{"type":"object","properties":{"first":{"type":"array","items":{"type":"integer"}},"second":{"$ref":"#/properties/first"}}}""";

    [Theory]
    [InlineData(Fields, """{"fields":{"series":null,"label":"a"}}""")]
    [InlineData(Referring, """{"first":[1],"second":[2]}""")]
    [InlineData("""{"enum":["a",null]}""", "null")]
    [InlineData("""{"type":"string","format":"date"}""", "\"2024-05-01\"")]
    [InlineData("""{"type":"string","format":"date-time"}""", "\"2024-05-01T10:00:00.5Z\"")]
    public void AValueTheSchemaAllows_Matches(string schema, string value) => AssertMatches(schema, value);

    [Theory]
    [InlineData(TextFields, """{"fields":{"series":null}}""", "fields.series is Null")]
    [InlineData(Fields, """{"fields":{"series":1}}""", "fields.series is Number")]
    [InlineData(Fields, "{}", "fields is required")]
    [InlineData(Fields, """{"fields":{},"other":1}""", "other isn't in the output schema")]
    [InlineData(Referring, """{"second":["a"]}""", "second[0] is String")]
    [InlineData("""{"enum":["a"]}""", "\"b\"", "one of")]
    [InlineData("""{"type":"object","additionalProperties":false}""", """{"a":1}""", "a isn't allowed")]
    [InlineData("""{"type":"string","format":"date"}""", "\"2024-02-31\"", "says a date")]
    [InlineData("""{"type":"string","format":"date-time"}""", "\"2024-05-01T10:00:00\"", "says a date-time")]
    // A keyword it can't check is never passed over, wherever it is.
    [InlineData("""{"type":"object","properties":{"list":{"type":"array","items":{"minLength":1}}}}""", "{}", "keyword minLength")]
    [InlineData("""{"type":"string","format":"uri"}""", "\"a\"", "format uri")]
    public void AValueTheSchemaForbids_OrASchemaItCannotCheck_Fails(string schema, string value, string message)
    {
        var failure = Assert.ThrowsAny<XunitException>(() => AssertMatches(schema, value));

        Assert.Contains(message, failure.Message, StringComparison.Ordinal);
    }

    private static void AssertMatches(string schema, string value)
    {
        using var schemaDocument = JsonDocument.Parse(schema);
        using var valueDocument = JsonDocument.Parse(value);
        McpOutputSchema.AssertMatches(schemaDocument.RootElement, valueDocument.RootElement, "result");
    }
}
