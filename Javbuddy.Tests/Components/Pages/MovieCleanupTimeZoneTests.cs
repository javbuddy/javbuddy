using Bunit;
using Javbuddy.Components.Pages;
using Javbuddy.Models;
using Javbuddy.Services.Movies;
using Javbuddy.Tests.TestSupport;
using NSubstitute;

namespace Javbuddy.Tests.Components.Pages;

/// <summary>Sets TZ as a Docker setup does, because the test machines run in UTC, where the server's day is UTC's.</summary>
[Collection(LocalTimeZoneIsolatedCollection.Name)]
[Trait(SerialTests.Trait, SerialTests.Value)]
public sealed class MovieCleanupTimeZoneTests : IDisposable
{
    private readonly string? originalTimeZone = Environment.GetEnvironmentVariable("TZ");

    public MovieCleanupTimeZoneTests() => SetTimeZone("Asia/Tokyo");

    public void Dispose() => SetTimeZone(originalTimeZone);

    private static void SetTimeZone(string? id)
    {
        Environment.SetEnvironmentVariable("TZ", id);
        TimeZoneInfo.ClearCachedData();
    }

    [Fact]
    public async Task TheAddedDate_IsTheDayInTheServersTimeZone()
    {
        if (OperatingSystem.IsWindows()) return; // .NET doesn't read TZ there.
        await using var page = new MovieCleanupTests();
        var cleanupService = Substitute.For<IMovieCleanupService>();
        cleanupService.BuildQueueAsync(CleanupOrder.Random, Arg.Any<int?>(), Arg.Any<CleanupMode>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(page.Queued([new Movie { Id = 1, Code = "ADD-1", Status = MovieStatus.Got, FileAddedAt = new DateTime(2026, 12, 28, 16, 30, 0) }]));
        using var factory = page.SetUpServices(cleanupService);

        var cut = page.Render<MovieCleanup>();

        cut.WaitForAssertion(() => Assert.Contains("Added Dec 29 2026", cut.Find(".cleanup-meta-props").TextContent));
    }
}
