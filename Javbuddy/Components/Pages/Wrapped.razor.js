// The yearly recap (Wrapped.razor): tells the window's shape, takes swipes and taps, and saves a card as an image.
const WIDE = [1120, 630];
const TALL = [390, 780];
const SWIPE = 50;

export function bind(story, page) {
    // The page was left while this call was on its way.
    if (!story) return { unbind() { } };
    const portrait = matchMedia('(orientation: portrait)');
    const tellShape = () => page.invokeMethodAsync('SetTall', portrait.matches).catch(() => { });
    const press = key => page.invokeMethodAsync('HandleBoundKey', key).catch(() => { });

    // A page that is zoomed in is moved with the same finger.
    const turn = key => { if (!(window.visualViewport?.scale > 1.01)) press(key); };

    let start = null;
    // A finger on a list that scrolls sideways moves that.
    const scrolling = target => { const list = target.closest('.wr-picked-list'); return list && list.scrollWidth > list.clientWidth ? list : null; };
    const onTouchStart = e => { start = e.touches.length === 1 && !scrolling(e.target) ? e.touches[0] : null; };
    const onTouchEnd = e => {
        if (!start) return;
        const x = e.changedTouches[0].clientX - start.clientX;
        const y = e.changedTouches[0].clientY - start.clientY;
        start = null;
        if (Math.abs(x) >= SWIPE && Math.abs(x) > Math.abs(y)) turn(x < 0 ? 'ArrowRight' : 'ArrowLeft');
    };
    // A mouse's wheel only turns up and down.
    const onWheel = e => {
        const list = scrolling(e.target);
        if (!list || e.ctrlKey || Math.abs(e.deltaX) >= Math.abs(e.deltaY)) return;
        e.preventDefault();
        list.scrollLeft += e.deltaMode === WheelEvent.DOM_DELTA_LINE ? e.deltaY * 32 : e.deltaY;
    };
    // The tall card has no arrows beside it: its left third goes back, the rest goes on.
    // Not every browser says with the click what it was made with.
    let pointer = '';
    const onPointerDown = e => { pointer = e.pointerType; };
    // A link that shows something when it is pointed at: a finger can't, so its first tap does that and the next one opens it.
    let tapped = null;
    const tapsTwice = e => {
        const link = e.target.closest('[data-taps-twice]');
        if (!link || pointer !== 'touch' || e.detail === 0 || link === tapped) return;
        tapped = link;
        e.preventDefault();
    };
    const onClick = e => {
        tapsTwice(e);
        // The one clicked would keep the focus, and be outlined as soon as an arrow key goes on from there. Pressed with a
        // key (no detail), it keeps it.
        if (e.detail > 0 && e.target.closest('.gallery-progress-segment, .wr-nav')) story.focus({ preventScroll: true });
        const weed = e.target.closest('.wr-weed');
        if (weed) return gust(weed);
        if (e.target.closest('a, button, [role=alert], .wr-hour, .wr-weekdays, .wr-picked, .wr-month, .wr-layer')) return;
        const days = e.target.closest('.wr-days');
        if (days) return pointer === 'mouse' ? undefined : nearestDay(days, e)?.click();
        // Nor does the mouse that has just selected some text.
        if (!portrait.matches || !getSelection().isCollapsed) return;
        turn(e.clientX < story.clientWidth / 3 ? 'ArrowLeft' : 'ArrowRight');
    };

    portrait.addEventListener('change', tellShape);
    story.addEventListener('touchstart', onTouchStart, { passive: true });
    story.addEventListener('touchend', onTouchEnd);
    story.addEventListener('wheel', onWheel, { passive: false });
    story.addEventListener('pointerdown', onPointerDown);
    story.addEventListener('click', onClick);
    tellShape();
    return {
        unbind() {
            portrait.removeEventListener('change', tellShape);
            story.removeEventListener('touchstart', onTouchStart);
            story.removeEventListener('touchend', onTouchEnd);
            story.removeEventListener('wheel', onWheel);
            story.removeEventListener('pointerdown', onPointerDown);
            story.removeEventListener('click', onClick);
        }
    };
}

// A year without plays: the tumbleweed runs ahead, and slows down again.
const GUST = 1300;
const gusts = new WeakMap();
function gust(weed) {
    const blowing = gusts.has(weed);
    gusts.set(weed, performance.now() + GUST);
    if (blowing) return;
    const all = weed.getAnimations({ subtree: true });
    const slowDown = () => {
        const left = Math.max(0, (gusts.get(weed) - performance.now()) / GUST);
        for (const animation of all) animation.playbackRate = 1 + 2.6 * left;
        if (left > 0 && weed.isConnected) requestAnimationFrame(slowDown);
        else gusts.delete(weed);
    };
    slowDown();
}

// A day is small for a finger.
function nearestDay(days, { clientX, clientY }) {
    let nearest = null, least = 24;
    for (const day of days.querySelectorAll('button')) {
        const box = day.getBoundingClientRect();
        const distance = Math.hypot(clientX - box.left - box.width / 2, clientY - box.top - box.height / 2);
        if (distance < least) [nearest, least] = [day, distance];
    }
    return nearest;
}

// Ends when the pictures in it can be drawn, or after `longest` milliseconds.
export async function picturesReady(container, longest) {
    // Those that show only once something is picked load in the meantime.
    const pictures = [...container?.querySelectorAll('img') ?? []].filter(picture => !picture.closest('.wr-together-off'));
    const ready = pictures.map(async picture => {
        await picture.decode().catch(() => { });
        // Too small for its place, or missing: the other one stands in.
        const { least, instead } = picture.dataset;
        if (instead && picture.naturalWidth < Number(least)) {
            picture.removeAttribute('data-instead');
            picture.style.visibility = '';
            picture.src = instead;
            await picture.decode().catch(() => { });
        }
        // Its colored tile goes, or a browser that draws the picture a frame late would show it.
        if (picture.naturalWidth > 0) picture.classList.add('wr-drawn');
    });
    // One that takes longer keeps its own place covered until it is there, and the others go ahead.
    ready.forEach((loaded, i) => {
        const place = pictures[i].closest('.wr-cover, .wr-avatar, .wr-face-photo, .wr-issue, .wr-sum-photo');
        place?.classList.add('wr-late');
        loaded.then(() => place?.classList.remove('wr-late'));
    });
    await Promise.race([Promise.all(ready), new Promise(resolve => setTimeout(resolve, longest))]);
}

// Not through NavigationManager, which would render the page again. Blazor keeps its own things in history.state.
export function showInAddress(card) {
    const url = new URL(location.href);
    // The page was left in the meantime.
    if (!url.pathname.includes('/system/wrapped/')) return;
    url.searchParams.set('card', card);
    history.replaceState(history.state, '', url);
}

// The latest year opened in this browser, for the sidebar's badge.
export function markOpened(year) {
    const opened = Number(window.lsJsonCookie.get('wrapped-opened')) || 0;
    if (year > opened) window.lsJsonCookie.set('wrapped-opened', String(year), 400 * 24 * 60 * 60);
}

const asDataUrl = blob => new Promise((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => resolve(reader.result);
    reader.onerror = () => reject(reader.error);
    reader.readAsDataURL(blob);
});

// The rules the card is drawn with: those with a class of its own (see Wrapped.razor.css).
function cardStyles() {
    const rules = [];
    for (const sheet of document.styleSheets) {
        let all;
        try { all = sheet.cssRules; } catch { continue; /* another site's, such as a browser extension's */ }
        for (const rule of all) if (rule.selectorText?.includes('.wr-')) rules.push(rule.cssText);
    }
    return rules.join('\n');
}

// Saves the card on the stage as a PNG, 1920 by 1080 or 1080 by 2160. The browser draws it once more, inside an SVG image,
// which can load nothing by itself: the styles and the pictures go in with it. A picture that another site doesn't hand out
// is left away, so its tile shows.
export async function save(stage, fileName) {
    const card = stage.querySelector('.wr-card');
    if (!card) return;
    const [width, height] = card.classList.contains('wr-tall') ? TALL : WIDE;
    const scale = card.classList.contains('wr-tall') ? 1080 / width : 1920 / width;

    // Without its transform, and without the controls.
    const root = stage.cloneNode(false);
    root.style.cssText = `position:relative;left:0;top:0;transform:none;overflow:hidden;width:${width}px;height:${height}px;background:var(--wr-bg)`;
    const copy = card.cloneNode(true);
    // Before anything is taken out, so that each still meets its own.
    const shownPictures = card.querySelectorAll('img');
    const copies = [...copy.querySelectorAll('img')].map((image, i) => [image, shownPictures[i]]);
    // An image can't be scrolled.
    const list = card.querySelector('.wr-picked-list');
    if (list?.scrollLeft > 0) copy.querySelector('.wr-picked-list').firstElementChild.style.marginLeft = `${-list.scrollLeft}px`;
    copy.querySelectorAll('.wr-or, video, [data-not-saved]').forEach(control => control.remove());
    root.append(copy);
    const pictures = new Map();
    await Promise.all(copies.filter(([image]) => root.contains(image)).map(async ([image, shown]) => {
        image.removeAttribute('onerror');
        if (shown.style.visibility === 'hidden') return image.remove();
        if (!pictures.has(shown.src)) {
            pictures.set(shown.src, fetch(shown.src).then(r => r.ok ? r.blob() : Promise.reject(new Error(r.status))).then(asDataUrl));
        }
        try { image.src = await pictures.get(shown.src); } catch { image.remove(); }
    }));

    const style = document.createElement('style');
    // As it stands once everything has moved in.
    style.textContent = `${cardStyles()}\n* { animation: none !important; }\n.wr-picked-list { overflow: hidden !important; }\n.wr-saved-logo { display: flex !important; }`;
    root.prepend(style);
    const svg = `<svg xmlns="http://www.w3.org/2000/svg" width="${width * scale}" height="${height * scale}" viewBox="0 0 ${width} ${height}">`
        + `<foreignObject width="${width}" height="${height}">${new XMLSerializer().serializeToString(root)}</foreignObject></svg>`;
    const drawing = new Image();
    drawing.src = `data:image/svg+xml;charset=utf-8,${encodeURIComponent(svg)}`;
    await drawing.decode();

    const canvas = document.createElement('canvas');
    canvas.width = Math.round(width * scale);
    canvas.height = Math.round(height * scale);
    canvas.getContext('2d').drawImage(drawing, 0, 0, canvas.width, canvas.height);
    const blob = await new Promise(resolve => canvas.toBlob(resolve, 'image/png'));
    if (!blob) throw new Error('The browser made no image.');

    const link = document.createElement('a');
    link.href = URL.createObjectURL(blob);
    link.download = fileName;
    link.click();
    setTimeout(() => URL.revokeObjectURL(link.href), 60000);
}
