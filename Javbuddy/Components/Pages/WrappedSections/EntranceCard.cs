using Javbuddy.Components.Shared;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace Javbuddy.Components.Pages.WrappedSections;

/// <summary>A card whose pictures come in one after the other. They are held until all of them are there, or each would flash
/// up in its colored tile. The card puts <see cref="Pictures"/> and <see cref="Entrance"/> on what they are in.</summary>
public abstract class EntranceCard : WrappedCard, IAsyncDisposable
{
    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(1.5);

    private readonly JsModule jsModule = new("./Components/Pages/Wrapped.razor.js");
    private bool ready;

    [Inject] private IJSRuntime JS { get; set; } = default!;

    [Inject] private ILoggerFactory LoggerFactory { get; set; } = default!;

    protected ElementReference Pictures { get; set; }

    /// <summary>The class that holds every animation in it.</summary>
    protected string? Entrance => ready ? null : "wr-entrance-waits";

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender) return;
        try
        {
            await jsModule.InvokeVoidAsync(JS, "picturesReady", () => [Pictures, LongestWait.TotalMilliseconds]);
        }
        catch (JSException ex)
        {
            LoggerFactory.CreateLogger(GetType()).LogWarning(ex, "Waiting for a card's pictures failed");
        }
        ready = true;
        StateHasChanged();
    }

    public virtual ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        return jsModule.DisposeAsync();
    }
}
