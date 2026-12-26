using Bunit;
using Bunit.TestDoubles;
using Javbuddy.Components.Shared;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Javbuddy.Tests.Components.Shared;

public class PrerenderedViewStateTests : BunitContext
{
    private const string Cookie = "view-cookie";
    private const string Key = "view-key";

    public sealed record View(string Sort = "name");

    private readonly List<string> applied = [];
    private string current = "current";

    private PrerenderedViewState<View> Restore()
    {
        var state = new PrerenderedViewState<View>(Services, Cookie, Key);
        state.Restore(view => applied.Add(view.Sort), () => new View(current));
        return state;
    }

    private void AddCookie(string json)
    {
        var context = new DefaultHttpContext();
        context.Request.Headers.Cookie = $"{Cookie}={Uri.EscapeDataString(json)}";
        var accessor = Substitute.For<IHttpContextAccessor>();
        accessor.HttpContext.Returns(context);
        Services.AddSingleton(accessor);
    }

    [Fact]
    public void Restore_AppliesNothing_WithoutEitherSource()
    {
        using var state = Restore();

        Assert.Empty(applied);
    }

    [Fact]
    public void Restore_AppliesTheCookie()
    {
        AddCookie("""{"Sort":"cookie"}""");

        using var state = Restore();

        Assert.Equal(["cookie"], applied);
    }

    [Fact]
    public void Restore_AppliesThePrerenderedStateLast_SoItWinsOverAStaleCookie()
    {
        AddCookie("""{"Sort":"cookie"}""");
        AddBunitPersistentComponentState().Persist(Key, new View("prerendered"));

        using var state = Restore();

        Assert.Equal(["cookie", "prerendered"], applied);
    }

    [Fact]
    public void Persisting_HandsOverTheStateAtThatMoment()
    {
        var persistent = AddBunitPersistentComponentState();
        using var state = Restore();
        current = "changed";

        persistent.TriggerOnPersisting();

        Assert.True(persistent.TryTake<View>(Key, out var handedOver));
        Assert.Equal("changed", handedOver!.Sort);
    }

    [Fact]
    public void Persisting_HandsOverNothing_OnceDisposed()
    {
        var persistent = AddBunitPersistentComponentState();
        Restore().Dispose();

        persistent.TriggerOnPersisting();

        Assert.False(persistent.TryTake<View>(Key, out _));
    }
}
