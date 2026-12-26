using Javbuddy.Services.Infrastructure;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace Javbuddy.Components.Shared;

/// <summary>Restores the filters and sort a prerendered page saved in its <see cref="JsonCookieState"/> cookie. The cookie
/// is only current on the prerendered pass: the interactive one reuses the HttpContext captured when the circuit connected,
/// which never sees a cookie written afterwards, so it is handed the prerendered pass's state through
/// <see cref="PersistentComponentState"/> instead. Dispose it with the page.</summary>
/// <param name="services">The page's services. Both sources are optional: bUnit registers neither.</param>
/// <param name="cookieName">The cookie the page saves its state in.</param>
/// <param name="persistKey">The state's key in <see cref="PersistentComponentState"/>, unique to the page.</param>
public sealed class PrerenderedViewState<T>(IServiceProvider services, string cookieName, string persistKey) : IDisposable
    where T : class
{
    private PersistingComponentStateSubscription? subscription;

    /// <summary>Calls <paramref name="apply"/> with the cookie's state, then with the prerendered pass's, which wins; not
    /// at all when there is neither. <paramref name="current"/> reads the state to hand over.</summary>
    public void Restore(Action<T> apply, Func<T> current)
    {
        if (JsonCookieState.TryLoad<T>(services.GetService<IHttpContextAccessor>(), cookieName) is { } saved) apply(saved);

        if (services.GetService<PersistentComponentState>() is not { } applicationState) return;

        // Blazor can only infer the render mode of a callback that belongs to a component, and this one doesn't.
        subscription = applicationState.RegisterOnPersisting(() =>
        {
            applicationState.PersistAsJson(persistKey, current());
            return Task.CompletedTask;
        }, RenderMode.InteractiveServer);
        if (applicationState.TryTakeFromJson<T>(persistKey, out var persisted) && persisted is not null) apply(persisted);
    }

    public void Dispose() => subscription?.Dispose();
}
