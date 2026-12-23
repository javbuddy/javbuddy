// Tells a module when the Blazor circuit loses its connection and when the same circuit is back.
//
// A call to .NET that the connection drops under never settles, not even after the reconnect. So a module that waits
// for one call before it sends the next has to stop sending on `onLost`, and give up on the call it still waits for
// on `onRestored`.
//
// Returns the function that stops listening.
export function watchConnection(onLost, onRestored) {
    // Blazor dispatches this on the reconnect dialog and it doesn't bubble, hence the capturing listener.
    const listener = event => {
        const state = event.detail?.state;
        if (state === 'show') onLost();
        else if (state === 'hide') onRestored();
    };
    document.addEventListener('components-reconnect-state-changed', listener, true);
    return () => document.removeEventListener('components-reconnect-state-changed', listener, true);
}
