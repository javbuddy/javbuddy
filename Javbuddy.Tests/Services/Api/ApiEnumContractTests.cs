using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Javbuddy.Models;
using Javbuddy.Services.Api;
using Javbuddy.Services.Mcp;

namespace Javbuddy.Tests.Services.Api;

/// <summary>Pins the one /api/v1 enum convention: API-owned enums only, camelCase names, numbers refused.</summary>
public class ApiEnumContractTests
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    private static readonly Assembly App = typeof(ApiMappers).Assembly;

    private static IEnumerable<Type> ContractTypes() => App.GetTypes().Where(t =>
        t.IsPublic && (t.Namespace == typeof(ApiMappers).Namespace || t.Namespace == typeof(McpMappers).Namespace)
        && t.GetMethod("<Clone>$") is not null
        // In-process only, never serialized: an operation's error (answered as ProblemDetails).
        && t != typeof(ApiError));

    private static Type Unwrap(Type type)
    {
        var inner = Nullable.GetUnderlyingType(type) ?? type;
        if (inner.IsGenericType && inner.GetGenericArguments() is [var item] && typeof(System.Collections.IEnumerable).IsAssignableFrom(inner))
        {
            return Unwrap(item);
        }
        return inner;
    }

    [Fact]
    public void EveryEnumOnTheWire_IsApiOwnedAndCarriesApiEnumConverter()
    {
        var enums = ContractTypes()
            .SelectMany(t => t.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            .Select(p => (Property: $"{p.DeclaringType!.Name}.{p.Name}", Owner: p.DeclaringType.Namespace, Type: Unwrap(p.PropertyType)))
            .Where(p => p.Type.IsEnum)
            .ToList();

        Assert.NotEmpty(enums);
        Assert.All(enums, p =>
        {
            // An enum of MCP's own only in MCP's own contracts: the JSON API must not get one.
            Assert.True(
                p.Type.Namespace == typeof(ApiMappers).Namespace || (p.Type.Namespace == typeof(McpMappers).Namespace && p.Owner == typeof(McpMappers).Namespace),
                $"{p.Property} has the enum {p.Type.FullName}, which isn't the API's.");
            var converter = p.Type.GetCustomAttribute<JsonConverterAttribute>()?.ConverterType;
            Assert.True(converter == typeof(ApiEnumConverter<>).MakeGenericType(p.Type), $"{p.Type.Name} ({p.Property}) doesn't carry ApiEnumConverter.");
            Assert.All(p.Type.GetFields(BindingFlags.Public | BindingFlags.Static), f =>
                Assert.True(f.GetCustomAttribute<JsonStringEnumMemberNameAttribute>() is not null, $"{p.Type.Name}.{f.Name} has no JsonStringEnumMemberName."));
        });
    }

    [Fact]
    public void McpStructuredContent_UsesTheSameNames()
    {
        var state = JsonSerializer.SerializeToElement(new SearchMovie(1, "A-1", null, ApiMovieStatus.Wanted, false, null, "/movies/A-1"), McpToolResults.SerializerOptions);

        Assert.Equal("wanted", state.GetProperty("status").GetString());
        Assert.Equal("\"javbuddyChanged\"", JsonSerializer.Serialize(ApiNfoDrift.JavbuddyChanged, McpToolResults.SerializerOptions));
    }

    [Fact]
    public void WireValues_AreCamelCase()
    {
        Assert.Equal(["wanted", "got"], ApiEnum.Names<ApiMovieStatus>());
        Assert.Equal(["censored", "uncensored", "decensored"], ApiEnum.Names<ApiContentType>());
        Assert.Equal(["none", "javbuddyChanged", "externalEdit", "bothChanged", "unreadable"], ApiEnum.Names<ApiNfoDrift>());
        Assert.Equal(["new", "dismissed", "added"], ApiEnum.Names<ApiDiscoverStatus>());
        Assert.Equal(["queued", "running", "succeeded", "failed"], ApiEnum.Names<TaskRunStatus>());
        Assert.Equal(["wanted", "got"], ApiEnum.Names<StatusFilter>());
        Assert.Equal(["sd", "hd", "fourK", "eightK"], ApiEnum.Names<ResolutionFilter>());
        Assert.Equal("hasSubtitles", ApiEnum.Name(FeatureFilter.HasSubtitles));
        Assert.Equal(["javbuddyChanged", "externalEdit", "bothChanged", "unreadable"], ApiEnum.Names<NfoDriftFilter>());
        Assert.Equal(["any", "only", "exclude"], ApiEnum.Names<TransgenderChoice>());
        Assert.Equal(["notLookedUp", "lookingUp", "ready", "needsYou", "unavailable", "queued", "sorting"], ApiEnum.Names<DownloadSortState>());
        Assert.Equal(["ignored", "replacement"], ApiEnum.Names<TagRuleKind>());
        Assert.Equal(["exact", "caseInsensitive"], ApiEnum.Names<TagRuleMatchMode>());
        // An explicit member name still wins over the naming policy.
        Assert.Equal("r18dev", ApiEnum.Name(LookupSource.R18Dev));
    }

    [Fact]
    public void DomainEnums_MapToTheirApiValues()
    {
        Assert.Equal(ApiMovieStatus.Wanted, ApiMappers.ToApiMovieStatus(MovieStatus.Missing));
        Assert.Equal(ApiMovieStatus.Got, ApiMappers.ToApiMovieStatus(MovieStatus.Got));
        Assert.All(Enum.GetValues<MovieStatus>(), s => Assert.Equal(s, ApiMappers.ToMovieStatus(ApiMappers.ToApiMovieStatus(s))));
        Assert.All(Enum.GetValues<MovieContentType>(), c => Assert.Equal(c, ApiMappers.ToMovieContentType(ApiMappers.ToApiContentType(c))));
        Assert.Equal(
            Enum.GetNames<NfoDriftKind>(),
            Enum.GetValues<NfoDriftKind>().Select(d => ApiMappers.ToApiNfoDrift(d).ToString()));
        Assert.Equal(
            Enum.GetNames<DiscoveredMovieStatus>(),
            Enum.GetValues<DiscoveredMovieStatus>().Select(d => ApiMappers.ToApiDiscoverStatus(d).ToString()));
        Assert.Equal(
            Enum.GetNames<TagMatchMode>(),
            Enum.GetValues<TagMatchMode>().Select(m => ApiMappers.ToTagRuleMatchMode(m).ToString()));
    }

    [Fact]
    public void Responses_SerializeCamelCase()
    {
        var json = JsonSerializer.Serialize(new NfoSyncResult(1, true, ApiNfoDrift.JavbuddyChanged), WebJson);

        Assert.Equal("""{"movieId":1,"written":true,"nfoDrift":"javbuddyChanged"}""", json);
    }

    [Theory]
    [InlineData("""{"status":"wanted"}""", ApiMovieStatus.Wanted)]
    [InlineData("""{"status":"got"}""", ApiMovieStatus.Got)]
    public void Requests_ReadCamelCaseNames(string body, ApiMovieStatus expected) =>
        Assert.Equal(expected, JsonSerializer.Deserialize<MovieStatusRequest>(body, WebJson)!.Status);

    [Theory]
    [InlineData("""{"status":1}""")]
    [InlineData("""{"status":"1"}""")]
    [InlineData("""{"status":"Missing"}""")]
    [InlineData("""{"status":"Got"}""")]
    [InlineData("""{"status":"GOT"}""")]
    [InlineData("""{"status":" got"}""")]
    [InlineData("""{"status":"wanted,got"}""")]
    [InlineData("""{"status":"got, got"}""")]
    [InlineData("""{"status":null}""", false)]
    public void Requests_RefuseNumbersAndOldNames(string body, bool refused = true)
    {
        if (refused)
        {
            Assert.ThrowsAny<JsonException>(() => JsonSerializer.Deserialize<MovieStatusRequest>(body, WebJson));
        }
        else
        {
            Assert.Null(JsonSerializer.Deserialize<MovieStatusRequest>(body, WebJson)!.Status);
        }
    }

    [Theory]
    [InlineData("""{"filter":{"features":[0]}}""")]
    [InlineData("""{"filter":{"resolutions":["2"]}}""")]
    [InlineData("""{"filter":{"actorAttributes":{"transgender":1}}}""")]
    // Comma-joined names would be OR-ed into one value by the built-in converter: "sd, hd" read as hd.
    [InlineData("""{"filter":{"resolutions":["sd, hd"]}}""")]
    [InlineData("""{"filter":{"features":["hasSubtitles,hasTrailers"]}}""")]
    [InlineData("""{"filter":{"actorAttributes":{"transgender":"only, exclude"}}}""")]
    [InlineData("""{"filter":{"status":"Wanted"}}""")]
    public void QueryFilter_RefusesNumbersAndJoinedNames(string body) =>
        Assert.ThrowsAny<JsonException>(() => JsonSerializer.Deserialize<MovieQueryRequest>(body, WebJson));

    [Fact]
    public void QueryFilter_ReadsEachName()
    {
        var request = JsonSerializer.Deserialize<MovieQueryRequest>(
            """{"filter":{"status":"wanted","resolutions":["sd","fourK"],"actorAttributes":{"transgender":"exclude"}}}""", WebJson)!;

        Assert.Equal(StatusFilter.Wanted, request.Filter!.Status);
        Assert.Equal([ResolutionFilter.Sd, ResolutionFilter.FourK], request.Filter.Resolutions);
        Assert.Equal(TransgenderChoice.Exclude, request.Filter.ActorAttributes!.Transgender);
    }

    [Fact]
    public void Write_RefusesAnUndefinedValue() =>
        Assert.ThrowsAny<JsonException>(() => JsonSerializer.Serialize((ApiMovieStatus)7, WebJson));

    [Theory]
    [InlineData("wanted", true, ApiMovieStatus.Wanted)]
    [InlineData(" got ", true, ApiMovieStatus.Got)]
    [InlineData("GOT", true, ApiMovieStatus.Got)]
    [InlineData("1", false, default(ApiMovieStatus))]
    [InlineData("-1", false, default(ApiMovieStatus))]
    [InlineData("missing", false, default(ApiMovieStatus))]
    [InlineData("wanted,got", false, default(ApiMovieStatus))]
    [InlineData("", false, default(ApiMovieStatus))]
    [InlineData(null, false, default(ApiMovieStatus))]
    public void TryParse_ReadsNamesOnly(string? text, bool ok, ApiMovieStatus expected)
    {
        Assert.Equal(ok, ApiEnum.TryParse<ApiMovieStatus>(text, out var parsed));
        Assert.Equal(expected, parsed);
    }

    [Theory]
    [InlineData("got", true)]
    [InlineData("Got", false)]
    [InlineData(" got", false)]
    public void TryParseExact_ReadsTheExactNameOnly(string text, bool ok) =>
        Assert.Equal(ok, ApiEnum.TryParseExact<ApiMovieStatus>(text, out _));
}
