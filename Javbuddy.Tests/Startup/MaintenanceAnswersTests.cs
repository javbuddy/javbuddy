using System.Net;
using System.Text.Json;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Tests.TestSupport;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Javbuddy.Tests.Startup;

/// <summary>What the real app answers while another connection holds SQLite's write lock: with the vacuum running
/// (<see cref="DatabaseMaintenanceGate"/>), and without.</summary>
public sealed class MaintenanceAnswersTests(MaintenanceAnswersTests.App factory) : IClassFixture<MaintenanceAnswersTests.App>
{
    /// <summary>Always SQLite. A command waits 1 s for the lock (and SQLite 5 s inside each try) rather than 30, and nothing runs in
    /// the background. As in Production, an unexpected error is a 500, not the developer exception page.</summary>
    public sealed class App : ApiAppFactory
    {
        private readonly string databasePath = Path.Combine(Path.GetTempPath(), $"javbuddy-maintenance-answers-{Guid.NewGuid():N}.db");

        public string ConnectionString => $"Data Source={databasePath};Pooling=False;Default Timeout=1";

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseEnvironment("Production");
            builder.UseSetting("Database:Provider", "Sqlite");
            builder.UseSetting("ConnectionStrings:Default", ConnectionString);
            builder.ConfigureServices(services => services.RemoveAll<IHostedService>());
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            foreach (var suffix in new[] { "", "-wal", "-shm" }) File.Delete(databasePath + suffix);
        }
    }

    private HttpClient Client()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", ApiAppFactory.Key);
        return client;
    }

    private async Task<int> SeedMovieAsync(string code)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await using var db = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();
        var movie = new Movie { Code = code };
        db.Movies.Add(movie);
        await db.SaveChangesAsync();
        return movie.Id;
    }

    private SqliteConnection HoldWriteLock()
    {
        var connection = new SqliteConnection(factory.ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "BEGIN IMMEDIATE;";
        command.ExecuteNonQuery();
        return connection;
    }

    [Fact]
    public async Task DuringMaintenance_ASaveIs503WithRetryAfter_AndReadsAndHealthAreUnaffected()
    {
        using var client = Client();
        var id = await SeedMovieAsync("MNT-001");
        using (await factory.Services.GetRequiredService<DatabaseMaintenanceGate>().EnterExclusiveAsync())
        await using (HoldWriteLock())
        {
            using var response = await client.PutAsJsonAsync($"/api/v1/movies/{id}/favorite", new { value = true });

            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Equal(DatabaseMaintenanceException.RetryAfter, response.Headers.RetryAfter?.Delta);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(503, problem.GetProperty("status").GetInt32());
            Assert.Equal(DatabaseMaintenanceException.UserMessage, problem.GetProperty("detail").GetString());

            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/v1/movies/{id}")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/healthz/live")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/healthz/ready")).StatusCode);
        }

        // Refused means not saved, and the same request works once maintenance is over.
        Assert.False((await client.GetFromJsonAsync<JsonElement>($"/api/v1/movies/{id}")).GetProperty("isFavorite").GetBoolean());
        (await client.PutAsJsonAsync($"/api/v1/movies/{id}/favorite", new { value = true })).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task WithoutMaintenance_ALockedDatabaseStaysA500()
    {
        using var client = Client();
        var id = await SeedMovieAsync("MNT-002");
        await using var held = HoldWriteLock();

        using var response = await client.PutAsJsonAsync($"/api/v1/movies/{id}/favorite", new { value = true });

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Null(response.Headers.RetryAfter);
    }

    [Fact]
    public async Task DuringMaintenance_AnMcpToolSaysSo()
    {
        var id = await SeedMovieAsync("MNT-003");
        await using var transport = new HttpClientTransport(
            new HttpClientTransportOptions { Endpoint = new Uri("http://localhost/mcp"), TransportMode = HttpTransportMode.StreamableHttp },
            Client(), ownsHttpClient: true);
        await using var mcp = await McpClient.CreateAsync(transport);
        using var vacuum = await factory.Services.GetRequiredService<DatabaseMaintenanceGate>().EnterExclusiveAsync();
        await using var held = HoldWriteLock();

        var result = await mcp.CallToolAsync("set_movie_favorite", new Dictionary<string, object?> { ["movieId"] = id, ["isFavorite"] = true });

        Assert.True(result.IsError);
        Assert.Equal($"Not available: {DatabaseMaintenanceException.UserMessage}", Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text);
    }
}
