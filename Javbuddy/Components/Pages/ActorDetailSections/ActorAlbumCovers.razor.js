// Scrolls the strip sideways until the active cover is in view. Not scrollIntoView, which would also scroll the page.
export function revealActive(strip) {
    const active = strip?.querySelector('.active');
    if (!active) return;
    const view = strip.getBoundingClientRect();
    const cover = active.getBoundingClientRect();
    // Leaves a bit of its neighbour visible.
    const margin = cover.width / 3;
    if (cover.left < view.left) strip.scrollLeft += cover.left - view.left - margin;
    else if (cover.right > view.right) strip.scrollLeft += cover.right - view.right + margin;
}
