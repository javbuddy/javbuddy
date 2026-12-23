// The Movies page's cookie and address helpers. The grid's virtualization lives in the shared VirtualizedGrid
// component.

// Persists the Poster Options modal's choices across sessions — same "cookie, not localStorage"
// approach the theme toggle (wwwroot/js/app-shell.js) uses, so the value's readable server-side (via
// IHttpContextAccessor) during Movies.razor's own OnInitializedAsync, on both the prerendered
// request and the interactive circuit's reconnect, without waiting on a JS-interop round trip.
export function setPosterOptionsCookie(json) {
    document.cookie = 'poster-options=' + encodeURIComponent(json) + ';path=/;max-age=31536000;samesite=lax';
}

// Takes a one-off query parameter out of the address bar, so it isn't bookmarked, reloaded or returned to. Not through
// NavigationManager, which would fetch and render the whole page again. Only while the address still carries this value:
// the user may have navigated on already. Blazor keeps its scroll and history index in history.state, so that stays.
export function removeQueryParameter(name, value) {
    const url = new URL(location.href);
    if (url.searchParams.get(name) !== value) return;
    url.searchParams.delete(name);
    history.replaceState(history.state, '', url);
}
