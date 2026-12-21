using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Monitoring;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Torrents;
using Microsoft.Extensions.Logging.Abstractions;

namespace Javbuddy.Tests.Services.Infrastructure;

public class SafeEventTests
{
    [Fact]
    public void Raise_AThrowingSubscriber_DoesNotStopTheOthersOrReachTheCaller()
    {
        var calls = new List<string>();
        Action handlers = () => calls.Add("first");
        handlers += () => throw new InvalidOperationException("subscriber failed");
        handlers += () => calls.Add("third");

        SafeEvent.Raise(handlers, NullLogger.Instance, "Test.Changed");

        Assert.Equal(["first", "third"], calls);
    }

    [Fact]
    public void Raise_NoSubscribers_DoesNothing() => SafeEvent.Raise(null, NullLogger.Instance, "Test.Changed");

    public static TheoryData<string> Notifiers => ["movie", "torrent", "task"];

    [Theory]
    [MemberData(nameof(Notifiers))]
    public void NotifyChanged_IsolatesSubscribers(string kind)
    {
        var reached = 0;
        void Throwing() => throw new InvalidOperationException("subscriber failed");
        void Counting() => reached++;

        Action notify;
        switch (kind)
        {
            case "movie":
                var movies = new MovieChangeNotifier();
                movies.Changed += Throwing;
                movies.Changed += Counting;
                notify = movies.NotifyChanged;
                break;
            case "torrent":
                var torrents = new TorrentChangeNotifier();
                torrents.Changed += Throwing;
                torrents.Changed += Counting;
                notify = torrents.NotifyChanged;
                break;
            default:
                var tasks = new ScheduledTaskChangeNotifier();
                tasks.Changed += Throwing;
                tasks.Changed += Counting;
                notify = tasks.NotifyChanged;
                break;
        }

        notify();

        Assert.Equal(1, reached);
    }
}
