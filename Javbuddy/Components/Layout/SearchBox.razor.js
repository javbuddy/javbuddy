// Tells the header's search box when the focus has left it, results included. Returns what JsModule.BindAsync expects.
export function bindLeave(form, dotNetRef) {
    const onFocusOut = e => {
        // relatedTarget is where the focus goes: null for nowhere (a click on the page, another window).
        if (e.relatedTarget && form.contains(e.relatedTarget)) return;
        dotNetRef.invokeMethodAsync('OnLeave').catch(() => { });
    };
    form.addEventListener('focusout', onFocusOut);
    return { unbind: () => form.removeEventListener('focusout', onFocusOut) };
}
