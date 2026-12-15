using System.Net;
using System.Text.Json;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.ActorEnrichment;
using Javbuddy.Services.ActorEnrichment.Sources;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Javbuddy.Tests.Startup;

/// <summary>POST /api/v1/actors/{id}/refresh with actor enrichment substituted
/// (<see cref="FakeIntegrationsApiAppFactory"/>): what a refresh found, and the 502 when a source is blocked.</summary>
public sealed class ActorWriteIntegrationApiEndpointsTests(FakeIntegrationsApiAppFactory factory) : IClassFixture<FakeIntegrationsApiAppFactory>
{
    private HttpClient Client()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", ApiAppFactory.Key);
        return client;
    }

    private async Task<Actor> SeedActorAsync(Actor actor)
    {
        var dbFactory = factory.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var db = await dbFactory.CreateDbContextAsync();
        db.Actors.Add(actor);
        await db.SaveChangesAsync();
        return actor;
    }

    [Fact]
    public async Task Refresh_AnswersWhatItFound_WithTheActorAfterwards()
    {
        var actor = await SeedActorAsync(new Actor { FirstName = "Found", LastName = "Actrefreshok" });
        factory.ActorEnrichment
            .EnrichActorAsync(actor.Id, Arg.Is<ActorEnrichmentOptions>(o => o.Source == LocalActorMetadataSource.SourceNameConstant), Arg.Any<CancellationToken>())
            .Returns(ActorEnrichmentResult.Ok("Local", 2, ["JapaneseNameKanji", "Hips"], ["Found-chan"], imageRefreshed: false));

        var response = await Client().PostAsync($"/api/v1/actors/{actor.Id}/refresh", null);

        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);
        using var json = JsonDocument.Parse(body);
        var root = json.RootElement;
        Assert.Equal("Local", root.GetProperty("source").GetString());
        Assert.Equal(["japaneseNameKanji", "hipsCm"], root.GetProperty("updatedFields").EnumerateArray().Select(f => f.GetString()));
        Assert.Equal(["Found-chan"], root.GetProperty("addedAliases").EnumerateArray().Select(a => a.GetString()));
        Assert.False(root.GetProperty("imageRefreshed").GetBoolean());
        Assert.Equal(actor.Id, root.GetProperty("actor").GetProperty("id").GetInt32());
    }

    [Fact]
    public async Task Refresh_ASourceBlocked_Is502()
    {
        var actor = await SeedActorAsync(new Actor { FirstName = "Blocked", LastName = "Actrefreshblocked" });
        factory.ActorEnrichment
            .EnrichActorAsync(actor.Id, Arg.Any<ActorEnrichmentOptions>(), Arg.Any<CancellationToken>())
            .Returns(ActorEnrichmentResult.BlockedBy("The site served a challenge."));

        var response = await Client().PostAsync($"/api/v1/actors/{actor.Id}/refresh", null);

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }
}
