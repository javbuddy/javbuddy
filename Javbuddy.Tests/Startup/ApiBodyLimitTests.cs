using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Startup.Api;
using Javbuddy.Tests.TestSupport;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Javbuddy.Tests.Startup;

/// <summary>Request bodies over a size limit against the real app on a real Kestrel socket: the in-memory TestServer
/// doesn't enforce the server's limits, which are what stops a body that doesn't say its length.</summary>
public sealed class ApiBodyLimitTests(ApiBodyLimitTests.KestrelApiAppFactory factory) : IClassFixture<ApiBodyLimitTests.KestrelApiAppFactory>
{
    public const int ServerLimit = 512 * 1024;

    /// <summary>The app on a free port, with Kestrel's own limit (30 MB by default) and the image limit lowered.</summary>
    public sealed class KestrelApiAppFactory : ApiAppFactory
    {
        public KestrelApiAppFactory() => UseKestrel(0);

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("ImageUpload:MaxSizeMb", "1");
            builder.ConfigureServices(services => services.Configure<KestrelServerOptions>(o => o.Limits.MaxRequestBodySize = ServerLimit));
        }
    }

    private async Task<int> SeedActorAsync()
    {
        await using var db = await factory.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();
        var actor = new Actor { FirstName = "Body", LastName = $"Limit{Guid.NewGuid():N}" };
        db.Add(actor);
        await db.SaveChangesAsync();
        return actor.Id;
    }

    /// <summary>The server answers and closes the connection without reading the rest of the body, so a client that is
    /// still sending can get a broken pipe instead of the answer. Expect: 100-continue lets it learn the answer before it
    /// sends a body with a known length; a chunked one, only refused part-way, is sent again.</summary>
    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string url, HttpContent content, bool chunked)
    {
        for (var attempt = 1; ; attempt++)
        {
            // Not disposed: that would dispose the content, which the next attempt sends again.
            var request = new HttpRequestMessage(method, url) { Content = content };
            request.Headers.Add("X-Api-Key", ApiAppFactory.Key);
            request.Headers.TransferEncodingChunked = chunked;
            request.Headers.ExpectContinue = true;
            try
            {
                return await client.SendAsync(request);
            }
            catch (HttpRequestException ex) when (ex.InnerException is IOException && attempt < 10)
            {
            }
        }
    }

    private async Task<JsonElement> SendTooLargeAsync(HttpMethod method, string url, HttpContent content, bool chunked)
    {
        using var client = factory.CreateClient();
        using var response = await SendAsync(client, method, url, content, chunked);

        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.RequestEntityTooLarge, $"{(int)response.StatusCode}: {body}");
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var problem = JsonDocument.Parse(body);
        Assert.Equal(413, problem.RootElement.GetProperty("status").GetInt32());
        return problem.RootElement.Clone();
    }

    private static StringContent Json(string json, long size) =>
        new(json[..^1] + new string(' ', (int)size) + json[^1], Encoding.UTF8, "application/json");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PhotoJson_NamesItsLimit(bool chunked)
    {
        var url = $"/api/v1/actors/{await SeedActorAsync()}/photos";

        var problem = await SendTooLargeAsync(HttpMethod.Post, url, Json("""{"url":"https://example.com/p.png"}""", ActorPhotoApiEndpoints.MaxPhotoJsonBytes), chunked);

        Assert.Contains("64 KB", problem.GetProperty("detail").GetString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PortraitForm_NamesItsLimit(bool chunked)
    {
        var url = $"/api/v1/actors/{await SeedActorAsync()}/portrait";
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(new byte[(2 * 1024 * 1024) + 1]);
        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, "file", "p.png");

        var problem = await SendTooLargeAsync(HttpMethod.Put, url, form, chunked);

        Assert.Contains("1 MB", problem.GetProperty("detail").GetString());
    }

    // Routes without a limit of their own are held to the server's: a body the framework binds, and one a route reads.
    [Theory]
    [InlineData("POST", "/api/v1/movies/status", false)]
    [InlineData("POST", "/api/v1/movies/status", true)]
    [InlineData("PATCH", "/api/v1/actors/{id}", false)]
    [InlineData("PATCH", "/api/v1/actors/{id}", true)]
    public async Task AnyOtherJsonBody_OverTheServersLimit(string method, string url, bool chunked)
    {
        url = url.Replace("{id}", $"{await SeedActorAsync()}", StringComparison.Ordinal);

        await SendTooLargeAsync(new HttpMethod(method), url, Json("{}", ServerLimit), chunked);
    }
}
