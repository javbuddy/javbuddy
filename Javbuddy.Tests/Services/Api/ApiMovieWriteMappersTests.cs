using System.Text.Json;
using Javbuddy.Models;
using Javbuddy.Services.Api;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Movies;

namespace Javbuddy.Tests.Services.Api;

public class ApiMovieWriteMappersTests
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    private static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static Movie Current() => new()
    {
        Code = "ABC-123",
        Title = "Manual",
        MetaTitle = "Display",
        MetaOriginalTitle = "Original",
        MetaReleaseDate = new DateTime(2020, 1, 2),
        MetaStudio = "Studio",
        MetaLabel = "Label",
        MetaSeries = "Series",
        MetaDirector = "Director",
        MetaDescription = "Description",
        ContentType = MovieContentType.Uncensored,
    };

    [Fact]
    public void TryReadMetadataPatch_LeftOutFieldsKeepTheirValues_NullOrEmptyClears_SentOnesChange()
    {
        var ok = ApiMappers.TryReadMetadataPatch(
            Json("""{"title":"New Display","studio":null,"label":"","releaseDate":"2024-05-01","contentType":"decensored"}"""),
            Current(), out var update, out var errors);

        Assert.True(ok, string.Join("; ", errors.Select(e => $"{e.Key}: {string.Join(" ", e.Value)}")));
        Assert.Equal(new MovieMetadataUpdate(
            "Manual", "New Display", "Original", new DateTime(2024, 5, 1), null, "", "Series", "Director", "Description", MovieContentType.Decensored), update);
    }

    [Fact]
    public void TryReadMetadataPatch_ContentTypeLeftOut_StaysUnchanged_AndNamesMatchIgnoringCase()
    {
        Assert.True(ApiMappers.TryReadMetadataPatch(Json("""{"ManualTitle":null,"RELEASEDATE":null}"""), Current(), out var update, out _));

        Assert.Null(update.Title);
        Assert.Null(update.MetaReleaseDate);
        Assert.Null(update.ContentType);
        Assert.Equal("Display", update.MetaTitle);
    }

    [Theory]
    [InlineData("{}", "")]
    [InlineData("[]", "")]
    [InlineData("""{"bogus":"x"}""", "bogus")]
    [InlineData("""{"title":5}""", "title")]
    [InlineData("""{"releaseDate":"May 1st"}""", "releaseDate")]
    [InlineData("""{"releaseDate":20240501}""", "releaseDate")]
    [InlineData("""{"contentType":null}""", "contentType")]
    [InlineData("""{"contentType":"Mosaic"}""", "contentType")]
    [InlineData("""{"contentType":"Censored"}""", "contentType")]
    [InlineData("""{"contentType":" censored"}""", "contentType")]
    [InlineData("""{"contentType":"1"}""", "contentType")]
    [InlineData("""{"contentType":1}""", "contentType")]
    public void TryReadMetadataPatch_BadBody_FailsWithTheFieldNamed(string json, string field)
    {
        Assert.False(ApiMappers.TryReadMetadataPatch(Json(json), Current(), out _, out var errors));
        Assert.Contains(field, errors.Keys);
    }

    [Fact]
    public void TryReadMetadataPatch_ManualTitleOverTheLimit_Fails()
    {
        var json = JsonSerializer.Serialize(new { manualTitle = new string('x', ApiMappers.MaxManualTitleLength + 1) });

        Assert.False(ApiMappers.TryReadMetadataPatch(Json(json), Current(), out _, out var errors));
        Assert.Contains("manualTitle", errors.Keys);
    }

    [Fact]
    public void TryReadFilePatch_ReadsEachPart()
    {
        Assert.True(ApiMappers.TryReadFilePatch(Json("""{"isPrimary":true,"vrType":"VR180 SBS","contentType":"censored"}"""), out var edit, out _));
        Assert.Equal(new MovieFileEdit(true, true, VrFormat.Vr180Sbs, false, MovieContentType.Censored), edit);

        Assert.True(ApiMappers.TryReadFilePatch(Json("""{"vrType":null}"""), out var flat, out _));
        Assert.Equal(new MovieFileEdit(false, true, null, false, null), flat);

        Assert.True(ApiMappers.TryReadFilePatch(Json("""{"detectVr":true}"""), out var detect, out _));
        Assert.Equal(new MovieFileEdit(false, false, null, true, null), detect);
    }

    [Theory]
    [InlineData("{}", "")]
    [InlineData("""{"detectVr":false}""", "")]
    [InlineData("""{"isPrimary":false}""", "isPrimary")]
    [InlineData("""{"isPrimary":"yes"}""", "isPrimary")]
    [InlineData("""{"vrType":"VR999"}""", "vrType")]
    [InlineData("""{"vrType":"vr180 sbs"}""", "vrType")]
    [InlineData("""{"contentType":"Censored"}""", "contentType")]
    [InlineData("""{"vrType":3}""", "vrType")]
    [InlineData("""{"detectVr":true,"vrType":null}""", "detectVr")]
    [InlineData("""{"contentType":null}""", "contentType")]
    [InlineData("""{"fileName":"x.mp4"}""", "fileName")]
    public void TryReadFilePatch_BadBody_FailsWithTheFieldNamed(string json, string field)
    {
        Assert.False(ApiMappers.TryReadFilePatch(Json(json), out _, out var errors));
        Assert.Contains(field, errors.Keys);
    }

    [Fact]
    public void ToMovieBulkEditResponse_OneItemPerResult_WithPathsRedacted()
    {
        var response = ApiMappers.ToMovieBulkEditResponse(new MovieBulkEditOutcome(null,
        [
            new MovieBulkEditResult(1, true),
            new MovieBulkEditResult(2, false, "Couldn't read /media/library/ABC-123/ABC-123.nfo"),
        ]));

        Assert.Equal([new MovieBulkEditItem(1, true, null), new MovieBulkEditItem(2, false, "Couldn't read …")], response.Items);
    }

    [Fact]
    public void ToMovieRescan_CopiesTheFlags_AndRedactsTheMessage()
    {
        var rescan = ApiMappers.ToMovieRescan(7, new MovieRescanResult(true, "Read /srv/media/ABC-123", LocalFound: true, TrickplayQueued: true, NfoUnreadable: true));

        Assert.Equal(new MovieRescan(7, true, false, false, true, false, false, false, true, "Read …"), rescan);
    }

    [Fact]
    public void ToJavinizerFetch_MapsEachFieldWithItsJsonName_AndExpiryInUtc()
    {
        var fetch = ApiMappers.ToJavinizerFetch(
            new ApiHandoff("abc", new DateTimeOffset(2026, 1, 1, 9, 0, 0, TimeSpan.FromHours(9))),
            [new MovieMetadataFieldDiff(MovieMetadataField.OriginalTitle, "a", "b", true)]);

        Assert.Equal("abc", fetch.FetchId);
        Assert.Equal(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), fetch.ExpiresAt);
        Assert.Equal(DateTimeKind.Utc, fetch.ExpiresAt.Kind);
        var json = JsonSerializer.Serialize(fetch, WebJson);
        Assert.Contains("\"field\":\"originalTitle\"", json);
        Assert.Contains("\"expiresAt\":\"2026-01-01T00:00:00Z\"", json);
    }

    [Fact]
    public void JavinizerFields_RoundTripBetweenTheApiAndTheService()
    {
        foreach (var field in Enum.GetValues<MovieMetadataField>())
        {
            Assert.Equal(field, ApiMappers.ToMovieMetadataField(ApiMappers.ToJavinizerField(field)));
        }
        Assert.Equal(Enum.GetValues<MovieMetadataField>().Length, Enum.GetValues<JavinizerField>().Length);
    }

    [Fact]
    public void Requests_ReadEnumsByName()
    {
        var status = JsonSerializer.Deserialize<MovieStatusRequest>("""{"status":"got"}""", WebJson);
        var bulk = JsonSerializer.Deserialize<MovieBulkEditRequest>("""{"movieIds":[1],"status":"wanted"}""", WebJson);
        var apply = JsonSerializer.Deserialize<JavinizerApplyRequest>("""{"fetchId":"x","fields":["title","cast"]}""", WebJson);

        Assert.Equal(ApiMovieStatus.Got, status!.Status);
        Assert.Equal(ApiMovieStatus.Wanted, bulk!.Status);
        Assert.Equal([JavinizerField.Title, JavinizerField.Cast], apply!.Fields);
        Assert.Null(JsonSerializer.Deserialize<MovieStatusRequest>("{}", WebJson)!.Status);
        Assert.ThrowsAny<JsonException>(() => JsonSerializer.Deserialize<MovieStatusRequest>("""{"status":"Owned"}""", WebJson));
    }
}
