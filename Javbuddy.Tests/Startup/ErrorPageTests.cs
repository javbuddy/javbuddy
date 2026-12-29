using System.Collections.Concurrent;
using System.Net;
using System.Text.RegularExpressions;
using Javbuddy.Services.Torrents;
using Javbuddy.Tests.TestSupport;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Javbuddy.Tests.Startup;

/// <summary>The Production error page, when what failed is the navigation menu that every other page shows.</summary>
public sealed class ErrorPageTests(ProductionApiAppFactory factory) : IClassFixture<ProductionApiAppFactory>
{
    [Fact]
    public async Task AFailingMenu_StillGetsTheErrorPage()
    {
        var queue = Substitute.For<ITorrentQueueService>();
        queue.GetActiveCountAsync().ThrowsAsyncForAnyArgs(new InvalidOperationException("database is gone"));
        var log = new RecordingLoggerProvider();
        using var app = factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        {
            s.AddScoped(_ => queue);
            s.AddSingleton<ILoggerProvider>(log);
        }));

        var response = await app.CreateClient().GetAsync("/settings?secret=in-the-address");
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Contains("Something went wrong", html);
        Assert.Contains("Request ID:", html);
        Assert.DoesNotContain("database is gone", html);

        // SF-4: with the log levels the app ships with.
        var requestId = Regex.Match(html, "Request ID:</strong> <code>([^<]+)</code>").Groups[1].Value;
        Assert.NotEmpty(requestId);
        var line = Assert.Single(log.Entries, e => e.Message.Contains(requestId, StringComparison.Ordinal));
        Assert.Equal(LogLevel.Error, line.Level);
        Assert.DoesNotContain("in-the-address", line.Message);
    }

    private sealed class RecordingLoggerProvider : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<(LogLevel Level, string Message)> Entries { get; } = [];

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Enqueue((logLevel, formatter(state, exception)));

        public void Dispose()
        {
        }
    }
}
