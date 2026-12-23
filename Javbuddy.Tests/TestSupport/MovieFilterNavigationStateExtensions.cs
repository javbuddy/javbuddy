using Javbuddy.Services.Movies;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.WebUtilities;

namespace Javbuddy.Tests.TestSupport;

public static class MovieFilterNavigationStateExtensions
{
    /// <summary>The filter still pending for the address <paramref name="nav"/> is at, which carries its id.</summary>
    public static MovieFilterNavigationTarget? PendingAt(this MovieFilterNavigationState state, NavigationManager nav) =>
        state.PendingAt(nav.Uri);

    public static MovieFilterNavigationTarget? PendingAt(this MovieFilterNavigationState state, string address) =>
        state.PeekPendingFilter(IdIn(address));

    public static string? IdIn(string address) =>
        QueryHelpers.ParseQuery(address[(address.IndexOf('?') + 1)..]).TryGetValue(MovieFilterNavigationState.QueryParameter, out var id) ? id.ToString() : null;
}
