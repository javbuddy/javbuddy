// How close to the top (below the page's header) and bottom of the window a dragged row scrolls the page, how far it has to
// be dragged there first when it was picked up close to it, and how fast it scrolls at most, in px and px per second.
const SCROLL_EDGE = 80;
const HEADER = 52;
const SCROLL_AFTER = 24;
const SCROLL_SPEED = 900;

// Dragging and the arrow keys for WaitingSorts.razor. The rows are only shifted with transforms: their order in the page is
// Blazor's. Returns what JsModule.BindAsync expects.
export function bindWaitingSorts(list, dotNetRef) {
    // The page was left while this call was on its way.
    if (!list) return { unbind() { } };
    let drag = null;
    // Places to move by the arrow keys, by row id, while an earlier move is being saved: a held key presses faster than that.
    const keyed = new Map();
    let saving = false;

    const move = (row, places) => dotNetRef.invokeMethodAsync('MoveRowAsync', Number(row.dataset.sortId), places).catch(() => { });

    async function saveKeyed() {
        if (saving) return;
        saving = true;
        while (keyed.size) {
            const [[id, places]] = keyed;
            keyed.delete(id);
            const row = list.querySelector(`[data-sort-id="${id}"]`);
            if (row && places) await move(row, places);
        }
        saving = false;
    }

    function onPointerDown(e) {
        const grip = e.target.closest('.waiting-sort-grip');
        if (!grip || e.button !== 0 || !e.isPrimary) return;
        reset();

        const rows = [...list.querySelectorAll('.waiting-sort')];
        const row = grip.closest('.waiting-sort');
        const from = rows.indexOf(row);
        // In page coordinates, so scrolling doesn't change them.
        const boxes = rows.map(r => {
            const box = r.getBoundingClientRect();
            return { top: box.top + scrollY, height: box.height };
        });
        drag = { rows, row, grip, boxes, from, to: from, pointerId: e.pointerId, startY: e.clientY + scrollY, startClientY: e.clientY, clientY: e.clientY, frame: 0, time: performance.now(), dropped: false };
        grip.setPointerCapture(e.pointerId);
        row.classList.add('dragging');
        list.classList.add('reordering');
        drag.frame = requestAnimationFrame(onFrame);
    }

    function onPointerMove(e) {
        if (drag && !drag.dropped && e.pointerId === drag.pointerId) drag.clientY = e.clientY;
    }

    function onFrame(now) {
        if (!drag || drag.dropped) return;
        const { clientY, startClientY } = drag;
        const seconds = clamp((now - drag.time) / 1000, 0, 0.05);
        drag.time = now;
        const intoTop = Math.min(HEADER + SCROLL_EDGE, startClientY - SCROLL_AFTER) - clientY;
        const intoBottom = clientY - Math.max(innerHeight - SCROLL_EDGE, startClientY + SCROLL_AFTER);
        const { boxes, from } = drag;
        const last = boxes[boxes.length - 1];
        // Not past the list: the row can't go there.
        if (intoTop > 0 && boxes[0].top < scrollY + HEADER + SCROLL_EDGE) scrollBy({ top: -speed(intoTop) * seconds, behavior: 'instant' });
        else if (intoBottom > 0 && last.top + last.height > scrollY + innerHeight - SCROLL_EDGE) scrollBy({ top: speed(intoBottom) * seconds, behavior: 'instant' });
        place(clamp(clientY + scrollY - drag.startY, boxes[0].top - boxes[from].top, last.top + last.height - boxes[from].top - boxes[from].height));
        drag.frame = requestAnimationFrame(onFrame);
    }

    const speed = into => Math.min(into / SCROLL_EDGE, 1) * SCROLL_SPEED;
    const clamp = (value, min, max) => Math.max(min, Math.min(max, value));

    function place(offset) {
        const { rows, row, boxes, from } = drag;
        const top = boxes[from].top + offset;
        const bottom = top + boxes[from].height;
        // It takes the place of a row once it covers half of it.
        let to = from;
        while (to > 0 && top < boxes[to - 1].top + boxes[to - 1].height / 2) to--;
        while (to < rows.length - 1 && bottom > boxes[to + 1].top + boxes[to + 1].height / 2) to++;
        drag.to = to;
        row.style.transform = `translateY(${offset}px)`;
        rows.forEach((other, i) => {
            if (other === row) return;
            const shift = i > from && i <= to ? -boxes[from].height : i < from && i >= to ? boxes[from].height : 0;
            other.style.transform = shift ? `translateY(${shift}px)` : '';
        });
    }

    function onPointerUp(e) {
        if (!drag || drag.dropped || e.pointerId !== drag.pointerId) return;
        drag.clientY = e.clientY;
        const { row, grip, from, boxes } = drag;
        const last = boxes[boxes.length - 1];
        place(clamp(e.clientY + scrollY - drag.startY, boxes[0].top - boxes[from].top, last.top + last.height - boxes[from].top - boxes[from].height));
        const { to } = drag;
        if (to === from) {
            reset();
            return;
        }
        // The rows stay shifted until the new order is in the page (the observer below), or it was refused.
        const current = drag;
        current.dropped = true;
        cancelAnimationFrame(current.frame);
        row.style.transform = `translateY(${to > from ? boxes[to].top + boxes[to].height - boxes[from].top - boxes[from].height : boxes[to].top - boxes[from].top}px)`;
        // Blazor gives a focused element that it moves the focus again at once, which scrolls to where the row would be with
        // its shift added to its new place. KeepFocus.razor.js gives the focus back instead, without scrolling.
        grip.blur();
        move(row, to - from).then(() => {
            if (drag === current) reset();
            // The list stayed as it is, so nothing else gave it back.
            if (grip.isConnected && document.activeElement === document.body) grip.focus({ preventScroll: true });
        });
    }

    function onPointerCancel(e) {
        if (drag && !drag.dropped && e.pointerId === drag.pointerId) reset();
    }

    function onKeyDown(e) {
        if (drag && !drag.dropped && e.key === 'Escape') {
            e.preventDefault();
            e.stopPropagation();
            reset();
            return;
        }
        const places = e.key === 'ArrowUp' ? -1 : e.key === 'ArrowDown' ? 1 : 0;
        const grip = e.target.closest('.waiting-sort-grip');
        if (!places || !grip || e.altKey || e.ctrlKey || e.metaKey || e.shiftKey) return;
        e.preventDefault();
        if (drag) return;
        const id = grip.closest('.waiting-sort').dataset.sortId;
        keyed.set(id, (keyed.get(id) ?? 0) + places);
        saveKeyed();
    }

    function reset() {
        if (!drag) return;
        const { rows, row, grip, frame, pointerId } = drag;
        drag = null;
        cancelAnimationFrame(frame);
        if (grip.hasPointerCapture(pointerId)) grip.releasePointerCapture(pointerId);
        list.classList.remove('reordering');
        row.classList.remove('dragging');
        for (const other of rows) other.style.transform = '';
    }

    // The new order arrived, or a row came or went meanwhile, so the places taken at the start are no longer right. Runs
    // before the next paint.
    const observer = new MutationObserver(reset);
    observer.observe(list, { childList: true });
    list.addEventListener('pointerdown', onPointerDown);
    list.addEventListener('pointermove', onPointerMove);
    list.addEventListener('pointerup', onPointerUp);
    list.addEventListener('pointercancel', onPointerCancel);
    document.addEventListener('keydown', onKeyDown, true);
    list.setAttribute('data-sortable', '');
    return {
        unbind() {
            reset();
            observer.disconnect();
            document.removeEventListener('keydown', onKeyDown, true);
        },
    };
}
