namespace Javbuddy.Services.Api;

/// <summary>Marks a request field, query parameter or body that is nullable in C# only so that the operation can answer
/// a missing one with its own 400 (see ApiMovieWriteContracts.cs): the route refuses null. It changes nothing at run
/// time; the OpenAPI document (<c>ApiDocsEndpoints</c>) shows a marked field as not nullable, and a marked parameter or
/// body as required. Whether a field may be left out is read from the record instead: one without a default value is
/// required, so a PATCH field that can be left out but not cleared has both this and a default.</summary>
[AttributeUsage(AttributeTargets.Parameter)]
public sealed class ApiNotNullAttribute : Attribute;
