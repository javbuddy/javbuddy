using System.Net;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Tests.TestSupport;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Javbuddy.Tests.Startup;

/// <summary>Stopping the real app while someone is watching a video. On a real Kestrel socket: the in-memory TestServer
/// doesn't wait for open requests.</summary>
public sealed class ShutdownTests : IDisposable
{
    private readonly StreamingAppFactory factory = new();

    public void Dispose() => factory.Dispose();

    [Fact]
    public async Task BackgroundWorkIsCancelledAtOnce_WhileAStreamKeepsTheWebServerWaiting()
    {
        factory.StartServer();
        using var client = factory.CreateClient();
        using var response = await client.GetAsync(StreamingAppFactory.Path, HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var working = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = factory.Services.GetRequiredService<BackgroundJobRunner>().Enqueue("long job", async (_, ct) =>
        {
            working.SetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            }
            finally
            {
                // Not from a callback on the token: the delay's own runs first and wakes this job, which could then end
                // and dispose the registration before its callback ran.
                cancelled.SetResult();
            }
        });
        await working.Task.WaitAsync(TimeSpan.FromSeconds(30));

        var stopping = factory.Services.GetRequiredService<IHost>().StopAsync();

        // Well within the 30 s a shutdown may take, all of which the stream would use up.
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(stopping.IsCompleted, "The stream didn't keep the server waiting, so this test shows nothing.");
        factory.EndStream();
        await stopping;
    }

    private sealed class StreamingAppFactory : ApiAppFactory, IStartupFilter
    {
        public const string Path = "/test-stream";

        private readonly TaskCompletionSource ended = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public StreamingAppFactory() => UseKestrel(0);

        public void EndStream() => ended.TrySetResult();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureServices(services => services.AddSingleton<IStartupFilter>(this));
        }

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Map(Path, stream => stream.Run(async context =>
            {
                await context.Response.WriteAsync("first part");
                await context.Response.Body.FlushAsync();
                await ended.Task;
            }));
            next(app);
        };

        protected override void Dispose(bool disposing)
        {
            EndStream();
            base.Dispose(disposing);
        }
    }
}
