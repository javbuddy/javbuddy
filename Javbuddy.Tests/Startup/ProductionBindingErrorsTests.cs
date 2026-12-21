using System.Net;
using System.Text.Json;
using Javbuddy.Tests.TestSupport;

namespace Javbuddy.Tests.Startup;

/// <summary>Binding failures in the Production pipeline: the API answers a field-level ValidationProblem, and every
/// other route a 400 as it did before minimal APIs were set to throw on a bad request (never a 500).</summary>
public sealed class ProductionBindingErrorsTests(ProductionApiAppFactory factory) : IClassFixture<ProductionApiAppFactory>
{
    private HttpClient Client()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", ApiAppFactory.Key);
        return client;
    }

    [Theory]
    [InlineData("GET", "/api/v1/movies?take=abc", "", "take")]
    [InlineData("PUT", "/api/v1/movies/1/status", """{"status":"owned"}""", "status")]
    [InlineData("PUT", "/api/v1/movies/1/favorite", "{not json", "")]
    public async Task ApiBindingFailures_AreValidationProblems(string method, string url, string json, string field)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), url);
        if (json.Length > 0) request.Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");

        var response = await Client().SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.True(problem.RootElement.GetProperty("errors").TryGetProperty(field, out _), problem.RootElement.GetRawText());
    }

    [Theory]
    [InlineData("/stream/movies/1?fileId=abc")]
    [InlineData("/subtitles/movies/1/0?fileId=abc")]
    public async Task OtherRoutes_AnswerABadParameterWith400(string url)
    {
        var response = await Client().GetAsync(url);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
