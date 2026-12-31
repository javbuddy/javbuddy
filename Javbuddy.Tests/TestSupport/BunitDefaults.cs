using System.Globalization;
using System.Runtime.CompilerServices;
using Bunit;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Prowlarr;
using Javbuddy.Services.Tasks;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NSubstitute;

namespace Javbuddy.Tests.TestSupport;

internal static class BunitDefaults
{
    /// <summary>bUnit's WaitFor helpers give up after 1 second by default, which a busy CI runner
    /// running the whole suite in parallel overshoots (a 250ms search debounce plus the reload it
    /// triggers, or a background job's continuation). A passing wait returns as soon as its
    /// condition holds, so the longer ceiling only slows down a test that fails anyway.</summary>
    /// <remarks>Also pins the culture for the whole assembly: tests assert literal numbers and dates ("4,430 (8.5 GB)"),
    /// which the app formats in the current culture, so they'd fail on a machine set to German or French.</remarks>
    [ModuleInitializer]
    internal static void Initialize()
    {
        BunitContext.DefaultWaitTimeout = TimeSpan.FromSeconds(60);
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
    }
}

internal static class WantedReleaseTestExtensions
{
    /// <summary>What the sidebar, Missing, Movie Detail (which marks releases as seen), the release search and the Prowlarr settings need, with the search for
    /// wanted movies off.</summary>
    internal static void AddWantedReleasesOff(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton(Substitute.For<IWantedReleaseService>());
        services.AddSingleton(TestServices.WantedReleaseNotifier());
        services.TryAddSingleton(TestServices.TorrentChangeNotifier());
        services.TryAddSingleton(TestServices.MovieChangeNotifier());
        services.TryAddSingleton<ScheduledTaskRunTracker>();
        services.TryAddSingleton<DatabaseMaintenanceGate>();
        services.TryAddSingleton<BackgroundJobRunner>();
        services.TryAddSingleton<ScheduledTaskLauncher>();
        services.TryAddSingleton(TestServices.ScheduledTaskChangeNotifier());
    }
}

internal static class TypingTestExtensions
{
    /// <summary>Finds a text field and types into it in one go: a render in between, from a search ending or a page still
    /// loading, gives a bound field (<c>@bind:set</c>) another input handler, and the one found is then unknown.</summary>
    internal static void TypeInto<TComponent>(this IRenderedComponent<TComponent> cut, string selector, string text) where TComponent : IComponent =>
        cut.InvokeAsync(() => cut.Find(selector).Input(text)).GetAwaiter().GetResult();
}

internal static class BunitJSInteropExtensions
{
    internal const string InertBackgroundModule = "./Components/Shared/InertBackground.razor.js";

    /// <summary>A ModalShell, SlideOverDrawer, GalleryLightbox and ImageLightboxModal bind their keys and hold the focus
    /// (InertBackground) whenever they open; bUnit's default Strict JSInterop throws on those unconfigured calls, so a test
    /// that renders one allows them here. Returns InertBackground's module, to check its calls.</summary>
    internal static BunitJSModuleInterop AllowModalShell(this BunitJSInterop jsInterop)
    {
        jsInterop.AllowEscapeKeys();
        var module = jsInterop.SetupModule(InertBackgroundModule);
        module.Mode = JSRuntimeMode.Loose;
        return module;
    }

    /// <summary>An open DropdownMenuButton menu and an opened ToolbarMenuButton bind Escape with app-shell.js's
    /// <c>javbuddyKeys.bindEscape</c>; a test that renders one under bUnit's Strict JSInterop allows that call here
    /// (a dialog's or drawer's with <see cref="AllowModalShell"/>).</summary>
    internal static BunitJSInterop AllowEscapeKeys(this BunitJSInterop jsInterop)
    {
        jsInterop.SetupVoid(EscapeKeyTestExtensions.BindEscape, _ => true).SetVoidResult();
        return jsInterop;
    }

    /// <summary>KeepFocus watches its content with its own script.</summary>
    internal static BunitJSInterop AllowKeepFocus(this BunitJSInterop jsInterop)
    {
        jsInterop.SetupModule("./Components/Shared/KeepFocus.razor.js").Mode = JSRuntimeMode.Loose;
        return jsInterop;
    }
}

/// <summary>Escape in a dialog is heard in the browser (app-shell.js's <c>javbuddyKeys</c>), not by a Blazor key
/// handler, so a bUnit test presses it by making the call that script makes.</summary>
internal static class EscapeKeyTestExtensions
{
    internal const string BindEscape = "javbuddyKeys.bindEscape";

    /// <summary>Presses Escape in the open ModalShell under <paramref name="cut"/> whose backdrop matches
    /// <paramref name="backdropSelector"/> (the only one by default).</summary>
    internal static Task PressEscapeInModalAsync(this IRenderedComponent<Microsoft.AspNetCore.Components.IComponent> cut, string backdropSelector = ".modal-shell-backdrop")
    {
        // FindComponents skips the root, so a ModalShell under test is taken as is.
        var shell = cut.Instance as Javbuddy.Components.Shared.ModalShell
            ?? cut.FindComponents<Javbuddy.Components.Shared.ModalShell>()
                .Single(m => m.Nodes.OfType<AngleSharp.Dom.IElement>().First().Matches(backdropSelector)).Instance;
        return cut.InvokeAsync(() => shell.HandleBoundKey("Escape"));
    }
}

/// <summary>A BunitContext with its <c>RendererInfo</c> set, which bUnit leaves unset (a component reading
/// <c>RendererInfo.IsInteractive</c> then throws). <see cref="Interactive"/> (true by default) is applied before
/// the first render of any kind, so every render path sees it; a test of the prerender sets it to false first.
/// It can't be set in the constructor: bUnit builds its service provider when the renderer info is set, and tests
/// still register their services after construction. Because Render is not virtual, each public render entry
/// point is hidden here to apply it.</summary>
public abstract class RendererInfoBunitContext : BunitContext
{
    private bool rendererInfoApplied;

    /// <summary>The search for wanted movies is off, unless a test registers its own services after this.</summary>
    protected RendererInfoBunitContext() => Services.AddWantedReleasesOff();

    protected bool Interactive { get; set; } = true;

    private void ApplyRendererInfo()
    {
        if (rendererInfoApplied) return;
        rendererInfoApplied = true;
        SetRendererInfo(new Microsoft.AspNetCore.Components.RendererInfo(Interactive ? "Server" : "Static", Interactive));
    }

    public new IRenderedComponent<TComponent> Render<TComponent>(Action<ComponentParameterCollectionBuilder<TComponent>>? parameterBuilder = null)
        where TComponent : Microsoft.AspNetCore.Components.IComponent
    {
        ApplyRendererInfo();
        return base.Render(parameterBuilder);
    }

    public new IRenderedComponent<TComponent> Render<TComponent>(Microsoft.AspNetCore.Components.RenderFragment renderFragment)
        where TComponent : Microsoft.AspNetCore.Components.IComponent
    {
        ApplyRendererInfo();
        return base.Render<TComponent>(renderFragment);
    }

    public new IRenderedComponent<Microsoft.AspNetCore.Components.IComponent> Render(Microsoft.AspNetCore.Components.RenderFragment renderFragment)
    {
        ApplyRendererInfo();
        return base.Render(renderFragment);
    }
}

/// <summary>Renders as the interactive circuit does (<c>RendererInfo.IsInteractive</c> is true).</summary>
public abstract class InteractiveBunitContext : RendererInfoBunitContext;
