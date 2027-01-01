// Ready to type in, except on a touch screen, where the keyboard would cover half of the list.
export function focusSearch(input) {
    if (input instanceof HTMLElement && window.matchMedia('(hover: hover)').matches) input.focus({ preventScroll: true });
}
