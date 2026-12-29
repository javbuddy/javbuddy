// For a listener on window or document that belongs to one component's element.
//
// Its component removes it when it is disposed, but not when the circuit was lost: a resumed one puts a new page in place
// and knows nothing of the old one's listeners, which would then handle, and claim, the new page's events. So the listener
// checks that `owner` is still in the page, and otherwise calls `dispose`, which has to remove it.
export function whileAttached(owner, handler, dispose) {
    return event => {
        if (owner.isConnected) handler(event);
        else dispose();
    };
}
