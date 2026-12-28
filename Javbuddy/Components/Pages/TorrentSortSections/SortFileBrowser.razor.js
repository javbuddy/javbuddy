// The end of a long path says more than its start, which every folder shares.
export function showEnd(input) {
    if (input instanceof HTMLInputElement) input.scrollLeft = input.scrollWidth;
}
