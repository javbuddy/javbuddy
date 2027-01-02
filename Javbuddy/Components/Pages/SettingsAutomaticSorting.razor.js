let unsaved = false;

export function setUnsaved(value) {
    unsaved = value;
}

// Asks before the page is left with unsaved changes. Its links are loaded by Blazor's enhanced navigation, which a
// NavigationLock doesn't see on a page without an interactive router. The browser's own Back button isn't covered.
export function guardUnsaved(form) {
    // The page was left while this call was on its way.
    if (!form) return { unbind() { } };
    // Typed text reaches the server only when its field is left.
    const onInput = () => unsaved = true;

    const onClick = e => {
        const link = e.target.closest?.('a[href]');
        if (!unsaved || !link || (link.target && link.target !== '_self') || link.getAttribute('href').startsWith('#')
            || e.button !== 0 || e.ctrlKey || e.metaKey || e.shiftKey || e.altKey) return;
        if (window.confirm('Leave without saving your changes?')) {
            unsaved = false;
        } else {
            e.preventDefault();
            e.stopImmediatePropagation();
        }
    };

    const onBeforeUnload = e => {
        if (unsaved) e.preventDefault();
    };

    unsaved = false;
    form.addEventListener('input', onInput);
    window.addEventListener('click', onClick, true);
    window.addEventListener('beforeunload', onBeforeUnload);
    return {
        unbind() {
            form.removeEventListener('input', onInput);
            window.removeEventListener('click', onClick, true);
            window.removeEventListener('beforeunload', onBeforeUnload);
        },
    };
}
