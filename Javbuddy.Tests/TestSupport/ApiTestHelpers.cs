using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Javbuddy.Tests.TestSupport;

/// <summary>What nearly every <c>/api/v1</c> endpoint test does: call the app with the API key, and check the answer's
/// status and content type before reading its JSON.</summary>
public static class ApiTestHelpers
{
    /// <summary>A client that sends the API key the app is configured with, another one, or none (null).</summary>
    public static HttpClient CreateApiClient(this WebApplicationFactory<Program> factory, string? key = ApiAppFactory.Key)
    {
        var client = factory.CreateClient();
        if (key is not null) client.DefaultRequestHeaders.Add("X-Api-Key", key);
        return client;
    }

    /// <summary>Asserts a JSON answer with this status and returns its body; a wrong status fails with the body.</summary>
    public static async Task<JsonElement> JsonAsync(this HttpResponseMessage response, HttpStatusCode expectedStatus = HttpStatusCode.OK)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expectedStatus, $"{(int)response.StatusCode}: {body}");
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        using var document = JsonDocument.Parse(body);
        return document.RootElement.Clone();
    }

    /// <summary>Asserts a problem details answer with this status, in the body too, and returns it.</summary>
    public static async Task<JsonElement> ProblemAsync(this HttpResponseMessage response, HttpStatusCode expectedStatus)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expectedStatus, $"{(int)response.StatusCode}: {body}");
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var problem = JsonDocument.Parse(body);
        Assert.Equal((int)expectedStatus, problem.RootElement.GetProperty("status").GetInt32());
        return problem.RootElement.Clone();
    }
}
