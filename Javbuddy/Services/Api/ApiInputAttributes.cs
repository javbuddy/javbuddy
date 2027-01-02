using System.Collections;
using System.Reflection;

namespace Javbuddy.Services.Api;

// What a query parameter or a request field takes, for the OpenAPI document (ApiDocsEndpoints), where the contract
// snapshot pins it. Like ApiNotNullAttribute these change nothing at run time: the operation checks the value. Name the
// constant or the set the operation itself reads, never a copy of it, so that the document can't say something else.

/// <summary>The fixed values a text parameter or field takes (<c>enum</c>): the wire names of an API enum, or the names in
/// a public static set, list or dictionary (its keys) of <paramref name="source"/>.</summary>
[AttributeUsage(AttributeTargets.Parameter)]
public sealed class ApiValuesAttribute(Type source, string? member = null) : Attribute
{
    public IReadOnlyList<string> Values => member is null
        ? ApiEnum.Names(source)
        : source.GetField(member, BindingFlags.Public | BindingFlags.Static)?.GetValue(null) switch
        {
            IDictionary { Keys: IEnumerable<string> names } => [.. names],
            IEnumerable<string> names => [.. names],
            _ => throw new InvalidOperationException($"{source.Name}.{member} isn't a public static set of names."),
        };
}

/// <summary>The smallest and largest value of a number (<c>minimum</c>, <c>maximum</c>), the fewest and most items of a
/// list (<c>minItems</c>, <c>maxItems</c>), or the most characters of a text (<c>maxLength</c>; the spaces around it
/// don't count). One that isn't set isn't documented.</summary>
[AttributeUsage(AttributeTargets.Parameter)]
public sealed class ApiLimitsAttribute : Attribute
{
    public int Min { get; init; } = int.MinValue;

    public int Max { get; init; } = int.MaxValue;
}

/// <summary>A text that has to be a date, such as 2024-05-01 (<c>format: date</c>). The parameter stays text because binding
/// would take other forms of a date too.</summary>
[AttributeUsage(AttributeTargets.Parameter)]
public sealed class ApiDateAttribute : Attribute;

/// <summary>The value a parameter or field left out stands for (<c>default</c>). A default that depends on something else
/// (<c>desc</c>, on the sort) has none.</summary>
[AttributeUsage(AttributeTargets.Parameter)]
public sealed class ApiDefaultAttribute(object value) : Attribute
{
    public object Value => value;
}
