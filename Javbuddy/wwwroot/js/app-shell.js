// The app shell's scripts, served as one fingerprinted, cached file (App.razor, <head>, render-blocking).
// Blocking on purpose: the theme, sidebar and backdrop attributes must be on <html> before first paint, and
// the capture-phase backdrop guard must be registered before blazor.web.js attaches its delegated handlers.
// What needs Blazor itself (the enhancedload listener, the InputFile guard) waits for DOMContentLoaded, by which
// time the blazor.web.js tag at the end of <body> has run.

(function () {
    // The last moment a component can still call .NET when the page is closed or left: Blazor ends its circuit on
    // 'pagehide' too. This one has to run before Blazor's, so it is both added first and capturing: browsers can go by
    // either, and Chromium goes by the order added for this event (checked in version 161).
    window.addEventListener('pagehide', function () { window.dispatchEvent(new Event('javbuddy:leave')); }, { capture: true });

    // Cookie helpers shared by every preference below. readCookie returns the decoded value, or null when it is unset or
    // unreadable (cut off or edited): throwing here would stop the rest of this script, and the page with it.
    function readCookie(name) {
        try {
            var m = document.cookie.match(new RegExp('(?:^|; )' + name + '=([^;]*)'));
            return m ? decodeURIComponent(m[1]) : null;
        } catch (e) { return null; }
    }
    function writeCookie(name, value, maxAgeSeconds) {
        document.cookie = name + '=' + value + ';path=/;max-age=' + (maxAgeSeconds === undefined ? 31536000 : maxAgeSeconds) + ';samesite=lax';
    }

    (function () {
        function resolve(pref) {
            if (pref === 'dark' || pref === 'light') return pref;
            return window.matchMedia('(prefers-color-scheme: dark)').matches ? 'dark' : 'light';
        }
        function getPref() {
            var v = readCookie('ls-theme');
            return v === null ? 'auto' : v;
        }
        function apply() {
            document.documentElement.setAttribute('data-theme', resolve(getPref()));
        }
        apply();
        window.matchMedia('(prefers-color-scheme: dark)').addEventListener('change', function () {
            if (getPref() === 'auto') apply();
        });
        window.lsTheme = {
            set: function (pref) {
                writeCookie('ls-theme', encodeURIComponent(pref));
                apply();
            },
            get: getPref,
            apply: apply
        };
    })();

    (function () {
        function getPref() {
            return readCookie('ls-sidebar-collapsed') === 'true';
        }
        function apply() {
            document.documentElement.setAttribute('data-sidebar-collapsed', getPref() ? 'true' : 'false');
        }
        apply();
        window.lsSidebar = {
            toggle: function () {
                var next = !getPref();
                writeCookie('ls-sidebar-collapsed', next);
                apply();
            },
            apply: apply
        };
    })();

    (function () {
        function getPref() {
            return readCookie('ls-movie-backdrop') !== 'false';
        }
        function apply() {
            document.documentElement.setAttribute('data-movie-backdrop', getPref() ? 'true' : 'false');
        }
        apply();
        window.lsMovieBackdrop = {
            set: function (pref) {
                writeCookie('ls-movie-backdrop', pref);
                apply();
            },
            get: getPref,
            apply: apply
        };
    })();

    (function () {
        // The width the page's scrollbar takes (0 without one, or with one that floats over the page), which app.css
        // keeps reserved while an image viewer or the video player hides it. Until that closes, the last width stays.
        var root = document.documentElement, width = 0;
        function apply() {
            if (getComputedStyle(root).overflowY !== 'hidden') width = Math.max(0, window.innerWidth - root.clientWidth);
            var value = width + 'px';
            if (root.style.getPropertyValue('--jb-scrollbar-width') !== value) root.style.setProperty('--jb-scrollbar-width', value);
        }
        // <html> changes width when the window does and when the scrollbar comes or goes.
        new ResizeObserver(apply).observe(root);
        window.lsScrollbarWidth = { apply: apply };
    })();

    (function () {
        // Seconds before an apex the player starts counting down; 0 = off.
        var DEFAULT = 10, MAX = 60;
        function get() {
            var v = readCookie('ls-apex-countdown');
            var n = v !== null ? parseInt(v, 10) : NaN;
            return isNaN(n) ? DEFAULT : Math.min(Math.max(n, 0), MAX);
        }
        window.lsApexCountdown = {
            get: get,
            set: function (seconds) {
                writeCookie('ls-apex-countdown', seconds);
            }
        };
    })();

    (function () {
        // Actor Detail's section order, comma-separated section names; "" = default.
        window.lsActorDetailSections = {
            get: function () {
                var v = readCookie('ls-actor-detail-sections');
                return v === null ? '' : v;
            },
            set: function (order) {
                writeCookie('ls-actor-detail-sections', encodeURIComponent(order));
            }
        };
        // Persists a page's remembered view state (name + JSON) - see JsonCookieState.SaveAsync.
        window.lsJsonCookie = {
            set: function (name, json, maxAgeSeconds) {
                writeCookie(name, encodeURIComponent(json), maxAgeSeconds);
            },
            get: function (name) {
                return readCookie(name);
            }
        };
        // Takes a one-off query parameter out of the address bar, so it isn't bookmarked, reloaded or returned to. Not through
        // NavigationManager, which would fetch and render the whole page again. Only while the address still carries this
        // value: the user may have navigated on already. Blazor keeps its scroll and history index in history.state, so that stays.
        window.lsAddress = {
            removeQueryParameter: function (name, value) {
                var url = new URL(location.href);
                if (url.searchParams.get(name) !== value) return;
                url.searchParams.delete(name);
                history.replaceState(history.state, '', url);
            }
        };
        // The Movies page's poster options (MoviePosterOptions), also used by Actor Detail's grid.
        window.lsPosterOptions = {
            get: function () {
                return readCookie('poster-options');
            }
        };
    })();

    (function () {
        // Poster cards fade their image in over a blurred placeholder of the poster, its BlurHash (PosterCard.razor.css, and painted below).
        // An image is flagged `poster-pending` (hidden) only if it isn't already loaded the moment it
        // enters the DOM, and unflagged when it loads or fails, so one that is cached, already complete,
        // or kept across an enhanced navigation (which strips classes it doesn't render) is never left
        // hidden. load/error don't bubble, so they're caught in the capture phase on document.
        // Movie Detail's images are flagged the same way, to appear whole: on a slow line the browser would otherwise
        // paint them from top to bottom over their blur.
        var PENDING = '.poster-image img, .movie-detail-poster img, .movie-hero-poster img, .movie-detail-cast-avatar img, .movie-detail-backdrop';
        function flag(node) {
            if (node.nodeType !== 1) return;
            var imgs = node.matches(PENDING) ? [node] : node.querySelectorAll(PENDING);
            for (var i = 0; i < imgs.length; i++) {
                if (!imgs[i].complete) imgs[i].classList.add('poster-pending');
            }
        }
        // Movie Detail is inserted twice as it opens (prerendered, then by the circuit). With the pointer already over its
        // cover or a portrait, each new element would animate into its hover look again, a pulse, so their transition is
        // off (`pointer-at-rest`) until the pointer moves. The browser also sends a mousemove when only the page moved.
        var HOVER_ANIMATED = '.movie-detail-poster-clickable, a.movie-detail-cast-avatar', atRest = [];
        function rest(node) {
            if (node.nodeType !== 1) return;
            var els = node.matches(HOVER_ANIMATED) ? [node] : node.querySelectorAll(HOVER_ANIMATED);
            if (!els.length) return;
            // By touch or keyboard no mousemove may ever come, and the list would keep every page closed since in memory.
            atRest = atRest.filter(function (el) { return el.isConnected; });
            for (var i = 0; i < els.length; i++) {
                els[i].classList.add('pointer-at-rest');
                atRest.push(els[i]);
            }
        }
        document.addEventListener('mousemove', function (e) {
            if (!atRest.length || !(e.movementX || e.movementY)) return;
            atRest.forEach(function (el) { el.classList.remove('pointer-at-rest'); });
            atRest = [];
        }, { capture: true, passive: true });
        function settle(e) {
            if (!(e.target instanceof HTMLImageElement)) return;
            e.target.classList.remove('poster-pending');
            var standIn = e.type === 'load' && e.target.closest(STAND_IN);
            if (standIn) retire(standIn);
        }
        document.addEventListener('load', settle, true);
        document.addEventListener('error', settle, true);
        // Behind an image, its element (a poster card, Movie Detail's cover and cast portraits) shows a blurred
        // stand-in: the BlurHash (rendered into data-blurhash, with its average colour as background-color) decoded to
        // a tiny canvas and set as the background image, which the browser scales up smoothly. A background rather
        // than a child canvas, because Blazor patches this element's children by position and must not find
        // a foreign one. A hash is decoded once and kept in a least-recently-used cache (hashes are per movie, so this
        // mostly saves a card that mounts again as the virtualized grids scroll back over it).
        var B83 = '0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz#$%*+,-.:;=?@[]^_{|}~';
        var BW = 12, BH = 18, BLUR_CACHE_MAX = 2000, blurCache = new Map();
        function dec83(s, a, b) {
            var v = 0;
            for (var i = a; i < b; i++) v = v * 83 + B83.indexOf(s.charAt(i));
            return v;
        }
        function toLinear(c) { c /= 255; return c <= 0.04045 ? c / 12.92 : Math.pow((c + 0.055) / 1.055, 2.4); }
        function toSrgb(v) {
            v = Math.max(0, Math.min(1, v));
            return Math.round((v <= 0.0031308 ? v * 12.92 : 1.055 * Math.pow(v, 1 / 2.4) - 0.055) * 255);
        }
        function signSquare(x) { return x * Math.abs(x); }
        function cachedBlurUrl(hash) {
            var url = blurCache.get(hash);
            if (url) {
                // Most recently used goes last; the first entry is the one evicted.
                blurCache.delete(hash);
                blurCache.set(hash, url);
            }
            return url;
        }
        function blurUrl(hash) {
            var cached = cachedBlurUrl(hash);
            if (cached) return cached;
            var size = dec83(hash, 0, 1), nx = size % 9 + 1, ny = Math.floor(size / 9) + 1;
            if (hash.length !== 6 + 2 * (nx * ny - 1)) return null;
            var max = (dec83(hash, 1, 2) + 1) / 166, colors = [], dc = dec83(hash, 2, 6);
            colors.push([toLinear(dc >> 16), toLinear((dc >> 8) & 255), toLinear(dc & 255)]);
            for (var c = 1; c < nx * ny; c++) {
                var q = dec83(hash, 4 + c * 2, 6 + c * 2);
                colors.push([
                    signSquare((Math.floor(q / 361) - 9) / 9) * max,
                    signSquare((Math.floor(q / 19) % 19 - 9) / 9) * max,
                    signSquare((q % 19 - 9) / 9) * max]);
            }
            var canvas = document.createElement('canvas');
            canvas.width = BW; canvas.height = BH;
            var ctx = canvas.getContext('2d');
            if (!ctx) return null;
            var img = ctx.createImageData(BW, BH);
            // The cosines depend only on pixel and component, so they're tabled once per hash (~80) rather
            // than computed per pixel and component (~2,600).
            var cosX = [], cosY = [], i, j;
            for (i = 0; i < nx; i++) { cosX[i] = []; for (var x0 = 0; x0 < BW; x0++) cosX[i][x0] = Math.cos(Math.PI * x0 * i / BW); }
            for (j = 0; j < ny; j++) { cosY[j] = []; for (var y0 = 0; y0 < BH; y0++) cosY[j][y0] = Math.cos(Math.PI * y0 * j / BH); }
            for (var y = 0; y < BH; y++) {
                for (var x = 0; x < BW; x++) {
                    var r = 0, g = 0, b = 0;
                    for (j = 0; j < ny; j++) {
                        for (i = 0; i < nx; i++) {
                            var basis = cosX[i][x] * cosY[j][y];
                            var col = colors[j * nx + i];
                            r += col[0] * basis; g += col[1] * basis; b += col[2] * basis;
                        }
                    }
                    var o = 4 * (y * BW + x);
                    img.data[o] = toSrgb(r); img.data[o + 1] = toSrgb(g); img.data[o + 2] = toSrgb(b); img.data[o + 3] = 255;
                }
            }
            ctx.putImageData(img, 0, 0);
            if (blurCache.size >= BLUR_CACHE_MAX) blurCache.delete(blurCache.keys().next().value);
            var url = 'url(' + canvas.toDataURL() + ')';
            blurCache.set(hash, url);
            return url;
        }
        // A poster card keeps its stand-in, which its image covers. Elsewhere the image may leave part of its element free
        // (letterboxed on the preview page, or transparent), so there the stand-in goes once the image shows.
        var BLUR = '[data-blurhash]', STAND_IN = '[data-blurhash]:not(.poster-image)';
        function isRetired(el) {
            var img = el.__retiredFor && el.querySelector('img');
            return !!img && img.complete && img.src === el.__retiredFor;
        }
        function clearStandIn(el) {
            // Blazor may write the style again later; only what is there is removed, as each write comes back here.
            if (el.style.backgroundImage) el.style.backgroundImage = el.style.backgroundSize = '';
            if (el.style.backgroundColor) el.style.backgroundColor = '';
        }
        function retire(el) {
            var img = el.querySelector('img');
            if (!img || !img.complete || !img.naturalWidth || isRetired(el)) return;
            var src = img.src;
            // Loaded isn't drawn yet: without waiting for the decoding, a frame could show neither.
            img.decode().then(function () {
                if (!el.contains(img) || img.src !== src) return;
                el.__retiredFor = src;
                clearStandIn(el);
            }, function () { /* the stand-in stays */ });
        }
        function needsPaint(el) {
            if (isRetired(el)) return false;
            var hash = el.getAttribute('data-blurhash');
            // Reused for another movie, or Blazor rewrote the style attribute: repaint; otherwise nothing to do.
            return !!hash && !(el.__blurHash === hash && el.style.backgroundImage);
        }
        function paint(el) {
            if (!el.isConnected || !needsPaint(el)) return;
            var hash = el.getAttribute('data-blurhash');
            try {
                var url = blurUrl(hash);
                if (!url) return;
                el.style.backgroundImage = url;
                el.style.backgroundSize = '100% 100%';
                el.__blurHash = hash;
            } catch (e) { /* the plain colour stays */ }
        }
        // A window of new cards can bring hundreds of unseen hashes at once, so decoding is budgeted: a hash
        // already decoded paints at once, and the rest are decoded a few milliseconds' worth per frame (the
        // first batch before the next paint), each card showing its server-rendered average colour until then.
        var DECODE_BUDGET_MS = 6, blurQueue = new Set(), blurFrame = 0;
        function queuePaint(el) {
            if (isRetired(el)) { clearStandIn(el); return; }
            if (!needsPaint(el)) return;
            if (cachedBlurUrl(el.getAttribute('data-blurhash'))) paint(el);
            else blurQueue.add(el);
        }
        function drainBlurQueue() {
            blurFrame = 0;
            var start = performance.now();
            var it = blurQueue.values();
            for (var next = it.next(); !next.done; next = it.next()) {
                blurQueue.delete(next.value);
                paint(next.value);
                if (performance.now() - start >= DECODE_BUDGET_MS) break;
            }
            if (blurQueue.size && !blurFrame) blurFrame = requestAnimationFrame(drainBlurQueue);
        }
        function arrive(el) {
            var img = el.matches(STAND_IN) && el.querySelector('img');
            // The circuit replaces the prerendered page with its own render, whose images are then already loaded. Their
            // stand-in goes before it is ever drawn, or it would flash up around an image that was showing a frame ago.
            if (img && img.complete && img.naturalWidth) el.__retiredFor = img.src;
            queuePaint(el);
        }
        function paintWithin(node) {
            if (node.nodeType !== 1) return;
            if (node.matches(BLUR)) arrive(node);
            var els = node.querySelectorAll(BLUR);
            for (var i = 0; i < els.length; i++) arrive(els[i]);
        }
        new MutationObserver(function (records) {
            for (var i = 0; i < records.length; i++) {
                var r = records[i];
                if (r.type === 'attributes') {
                    // Every inline-style write in the document lands here (grid spacers, scrub bars, zoom), so
                    // only the changed element itself is checked: neither attribute affects its descendants.
                    if (r.target.matches(BLUR)) queuePaint(r.target);
                    continue;
                }
                for (var j = 0; j < r.addedNodes.length; j++) {
                    flag(r.addedNodes[j]);
                    rest(r.addedNodes[j]);
                    paintWithin(r.addedNodes[j]);
                }
            }
            // A fresh batch gets its first slice before the next paint; one already draining keeps its frames.
            if (blurQueue.size && !blurFrame) drainBlurQueue();
        }).observe(document, { childList: true, subtree: true, attributes: true, attributeFilter: ['data-blurhash', 'style'] });
    })();

    (function () {
        // Actor photos (ActorPhotoGrid: data-src, given a src by its module) lose their src whenever Blazor inserts a new
        // element for them: when the circuit starts, it replaces the prerendered page with its own render. The tiles
        // would go blank and then fade in a second time. An image this page has already shown gets its src back as soon
        // as it's inserted, before the next paint, so it stays on screen; nothing that wasn't shown is loaded.
        var LAZY = 'img.actor-photo-tile-img';
        var shown = new Set();
        document.addEventListener('load', function (e) {
            var img = e.target;
            if (img instanceof HTMLImageElement && img.matches(LAZY) && img.getAttribute('src')) shown.add(img.getAttribute('src'));
        }, true);
        function restore(img) {
            var url = img.getAttribute('data-src');
            if (!url || img.getAttribute('src') || !shown.has(url)) return;
            img.decoding = 'sync';
            img.setAttribute('src', url);
            // The fade-in is skipped for it (ActorPhotoGrid.razor.css): an enhanced navigation back to the
            // page can style the new element before this runs, and the fade would then still play.
            img.classList.add('instant', 'loaded');
        }
        new MutationObserver(function (records) {
            for (var i = 0; i < records.length; i++) {
                for (var j = 0; j < records[i].addedNodes.length; j++) {
                    var node = records[i].addedNodes[j];
                    if (node.nodeType !== 1) continue;
                    if (node.matches(LAZY)) restore(node);
                    var imgs = node.querySelectorAll(LAZY);
                    for (var k = 0; k < imgs.length; k++) restore(imgs[k]);
                }
            }
        }).observe(document, { childList: true, subtree: true });
    })();

    (function () {
        // A drag that starts inside a dialog (selecting text in an input) and is released over its backdrop
        // is reported as a click on the backdrop, which would close the dialog and discard the edit. A
        // backdrop marked data-backdrop-dismiss only gets the click when the press began on it too. Capture
        // phase on window, so it runs before Blazor's own delegated click handler.
        var pressTarget = null;
        window.addEventListener('mousedown', function (e) { pressTarget = e.target; }, true);
        window.addEventListener('click', function (e) {
            var started = pressTarget;
            pressTarget = null;
            if (started && e.target instanceof Element && e.target.hasAttribute('data-backdrop-dismiss') && started !== e.target) {
                e.stopImmediatePropagation();
            }
        }, true);
    })();

    (function () {
        // Escape (and, where asked, Ctrl+Enter) for a container that closes on it: a dialog, a drawer, a dropdown
        // menu. A Blazor @onkeydown on the container hears every key pressed anywhere inside it, so each one typed
        // into a field there cost a SignalR round trip and a re-render of the container and all its child content
        // (every row of an expanded filter list, a whole form). Listening here instead, only the keys the container
        // acts on reach .NET, as VideoPlayerShell.razor.js does for the player: the host's [JSInvokable]
        // HandleBoundKey(key) receives "Escape", "Ctrl+Enter" or a key it named itself. Here rather than in a module, so
        // binding is one interop call sent with the container's first render, with no module import before it: a
        // dialog that opens must already hear an Escape pressed the moment it has focus.
        // Kept per element (the listener is on it, so it goes away with it): a host that is disposed late can't
        // unbind another one's element.
        var bound = new WeakMap();
        // Set on an event by a container bound with stopPropagation, so enclosing bound containers ignore it.
        var STOPPED = '__javbuddyKeysStopped';
        // What stays usable beside an open dialog, and keeps its own keys: the reconnect dialog, the error bar, and what the
        // .nfo editor (Monaco) puts on <body>, its right-click menu and its messages for screen readers.
        var BESIDE_DIALOGS = '#components-reconnect-modal, #blazor-error-ui, .context-view, .monaco-aria-container';
        // Dialogs and menus an Escape was meant for before they were bound.
        var missed = new WeakSet();
        // The dialog, drawer or viewer that can be used now: InertBackground makes those below it inert. One opened over
        // another comes after it in the document.
        function topDialog() {
            var roots = document.querySelectorAll('[data-modal-root]');
            for (var i = roots.length - 1; i >= 0; i--) {
                if (!roots[i].closest('[inert]')) return roots[i];
            }
            return null;
        }
        // A key pressed while the focus isn't in the top dialog is still meant for it: just opened, it gets the focus after a
        // round trip or two, and it loses it when the focused button is removed or disabled.
        document.addEventListener('keydown', function (event) {
            // Ctrl+Enter submits only from inside the form.
            if (event.key === 'Enter') return;
            // An open menu is on screen a round trip before it is bound, as its component binds it after that render. An
            // Escape in it until then is the menu's, not that of a dialog around it.
            var menu = event.key === 'Escape' && event.target instanceof Element && event.target.closest('[data-escape-menu]');
            if (menu && !bound.has(menu)) {
                missed.add(menu);
                event[STOPPED] = true;
                return;
            }
            var dialog = topDialog();
            if (!dialog || dialog.contains(event.target) || event.target.closest(BESIDE_DIALOGS)) return;
            var onKeyDown = bound.get(dialog);
            if (onKeyDown) onKeyDown(event);
            else if (event.key === 'Escape') missed.add(dialog);
            // Not for the dialog below, which may still have the focus.
            event[STOPPED] = true;
        }, true);
        function unbindEscape(element) {
            var onKeyDown = element && bound.get(element);
            if (!onKeyDown) return;
            element.removeEventListener('keydown', onKeyDown);
            delete element.dataset.escapeBound;
            bound.delete(element);
        }
        window.javbuddyKeys = {
            // A menu puts data-escape-menu on the element it binds, while it is open, so an Escape pressed before this call
            // arrives isn't lost.
            // options: { ctrlEnter: also forward Ctrl+Enter;
            //            keys: other keys to forward by their KeyboardEvent.key (an image viewer's arrows);
            //            stopPropagation: keep every key pressed inside from reaching enclosing bound containers, as
            //            Blazor's @onkeydown:stopPropagation does for enclosing Blazor handlers (a dialog over a
            //            drawer: Esc closes only the dialog). The event itself still bubbles, so Blazor's own
            //            handlers inside keep working. }
            bindEscape: function (element, dotNetRef, options) {
                unbindEscape(element);
                if (!(element instanceof HTMLElement) || !dotNetRef) return;
                var ctrlEnter = !!(options && options.ctrlEnter);
                var keys = options && options.keys || [];
                var stopPropagation = !!(options && options.stopPropagation);
                var onKeyDown = function (event) {
                    if (event[STOPPED]) return;
                    if (stopPropagation) event[STOPPED] = true;
                    // Alt+Left goes back in the browser.
                    var modified = event.altKey || event.ctrlKey || event.metaKey;
                    var key = event.key === 'Escape' || keys.indexOf(event.key) >= 0 && !modified ? event.key
                        : ctrlEnter && event.key === 'Enter' && event.ctrlKey ? 'Ctrl+Enter'
                        : null;
                    if (key) dotNetRef.invokeMethodAsync('HandleBoundKey', key).catch(function () { });
                };
                element.addEventListener('keydown', onKeyDown);
                // An attribute Blazor never renders, so it survives its re-renders: tests wait for it.
                element.dataset.escapeBound = '';
                bound.set(element, onKeyDown);
                if (missed.delete(element)) dotNetRef.invokeMethodAsync('HandleBoundKey', 'Escape').catch(function () { });
            },
            unbindEscape: unbindEscape,
            besideDialogs: BESIDE_DIALOGS
        };
    })();

    (function () {
        // Actor photos on screen start loading as soon as they're in the page, not once the circuit is up and
        // ActorPhotoGrid.razor.js runs, which loads the others.
        function loadOnScreen() {
            var tiles = document.querySelectorAll('.actor-photos-timeline:not([data-grid-running]) .actor-photo-tile');
            var onScreen = [];
            tiles.forEach(function (tile) {
                var rect = tile.getBoundingClientRect();
                if (rect.bottom <= 0 || rect.top >= window.innerHeight) return;
                // A collapsed grid cuts off the rows after the first ones.
                if (rect.top >= tile.parentElement.getBoundingClientRect().bottom) return;
                onScreen.push(tile.querySelector('img[data-src]'));
            });
            onScreen.forEach(function (img) {
                if (!img || img.hasAttribute('src')) return;
                var show = function () { img.classList.add('loaded'); };
                img.addEventListener('load', show, { once: true });
                img.addEventListener('error', show, { once: true });
                img.src = img.dataset.src;
                if (!img.complete) return;
                // Already in the browser: shown at once, without the fade-in.
                img.decoding = 'sync';
                img.classList.add('instant', 'loaded');
            });
        }
        window.lsPhotoGrid = { loadOnScreen: loadOnScreen };
        // The scroll position of a reload is restored after the first tiles were parsed.
        window.addEventListener('scroll', loadOnScreen, { passive: true });
    })();

    (function () {
        // A long page without a windowed grid (which keeps its own position) marks its content with
        // data-page-scroll="<its path>", and is where it was left on every way back to it. A reload needs no help: the
        // browser restores that itself.
        function current() {
            var content = document.querySelector('[data-page-scroll]');
            // Navigating changes the address and scrolls to the top while the content is still that of the other page.
            return content && content.getAttribute('data-page-scroll') === decodePath(location.pathname) ? content : null;
        }
        function key(content) { return 'page-scroll:' + content.getAttribute('data-page-scroll'); }
        window.addEventListener('scroll', function () {
            var content = current();
            if (!content) return;
            try { sessionStorage.setItem(key(content), String(window.scrollY)); } catch (e) { }
        }, { passive: true });
        window.lsPageScroll = {
            restore: function () {
                var content = current();
                if (!content || hasHashTarget()) return;
                try {
                    var saved = Number(sessionStorage.getItem(key(content)));
                    if (saved) window.scrollTo({ top: saved, behavior: 'instant' });
                } catch (e) { }
            }
        };
    })();

    // Needs window.Blazor, which blazor.web.js (the last script in <body>) defines.
    document.addEventListener('DOMContentLoaded', function () {
        if (window.Blazor && window.Blazor.addEventListener) {
            window.Blazor.addEventListener('enhancedload', function () {
                window.lsTheme.apply();
                window.lsSidebar.apply();
                window.lsMovieBackdrop.apply();
                window.lsScrollbarWidth.apply();
                restoreGridScrollEarly();
                window.lsPageScroll.restore();
                window.lsPhotoGrid.loadOnScreen(); // Scripts in a page that enhanced navigation brings in don't run.
            });
        }
    });

    // Blazor's <InputFile> sets itself up with a call that throws when its element is gone, which ends the circuit of the
    // page opened meanwhile: enhanced navigation takes the old page away before the server hears of it. Internal: recheck it
    // after a framework upgrade (LeavingWhileAScriptStartsFlowTests covers it).
    document.addEventListener('DOMContentLoaded', function () {
        var inputFile = window.Blazor && window.Blazor._internal && window.Blazor._internal.InputFile;
        if (!inputFile || !inputFile.init) return;
        var init = inputFile.init;
        inputFile.init = function (callbacks, element) {
            if (element) return init.apply(this, arguments);
        };
    });

    // A windowed grid's markup arrives with spacers of height 0 (the server can't know the row height), so the page
    // is too short to scroll until VirtualizedGrid.razor.js has loaded and measured. Reuse the spacer heights and
    // scroll position that module saved last time instead; it still re-measures and corrects both when it starts.
    // Returns the saved position, or 0 when there is nothing to reuse.
    function sizeGridEarly(leading) {
        try {
            // Markup left over from the previous page (another actor's grid, kept in place until the circuit re-renders
            // it) must not restore that page's position here. An empty grid's module may never start.
            if (decodePath(location.pathname) !== decodePath(leading.getAttribute('data-active-path'))) return 0;
            if (!Number(leading.getAttribute('data-total-count'))) return 0;
            // Opened with a new list, which the saved position doesn't belong to.
            if (leading.hasAttribute('data-start-at-top')) return 0;
            var key = leading.getAttribute('data-scroll-storage-key');
            var saved = Number(sessionStorage.getItem(key));
            var spacers = JSON.parse(sessionStorage.getItem(key + ':spacers'));
            if (!saved || !spacers || String(spacers.windowStart) !== leading.getAttribute('data-window-start')) return 0;
            var trailing = leading.parentElement.querySelector(':scope > .virtualized-grid-spacer:last-child');
            if (!trailing || trailing === leading) return 0; // Still being parsed.
            leading.style.height = spacers.leading;
            trailing.style.height = spacers.trailing;
            return saved;
        } catch (e) { return 0; }
    }

    function decodePath(path) {
        path = path.replace(/\/+$/, '');
        try { return decodeURIComponent(path); } catch (e) { return path; }
    }

    // A link to a part of the page goes there instead of to the saved position (VirtualizedGrid.razor.js does the same,
    // and then drops the hash, so going back to the page restores the position as usual).
    function hasHashTarget() {
        return location.hash.length > 1 && !!document.getElementById(location.hash.slice(1));
    }

    // A back-navigation: go back to the saved position before the page is painted. data-scroll-restoring (app.css)
    // keeps scroll anchoring from moving the page while the circuit re-renders it; the grid's module clears it.
    function restoreGridScrollEarly() {
        var root = document.documentElement;
        root.removeAttribute('data-scroll-restoring');
        var leading = document.querySelector('.virtualized-grid-spacer[data-scroll-storage-key]');
        // A navigation within the page (a search in the header) keeps the grid, which already is where it should be.
        if (leading && leading.hasAttribute('data-grid-running')) return;
        var saved = leading ? sizeGridEarly(leading) : 0;
        if (!saved || hasHashTarget()) return;
        root.setAttribute('data-scroll-restoring', '');
        window.scrollTo({ top: saved, behavior: 'instant' });
    }

    // The same for a grid that is inserted later: by the parser on a page load (so a reload scrolled down the page has
    // the height to go back to), and by the circuit when it starts and replaces the server-rendered grid with its own,
    // which would otherwise collapse the page until the module has measured it. Runs before the next paint.
    new MutationObserver(function (records) {
        for (var i = 0; i < records.length; i++) {
            for (var j = 0; j < records[i].addedNodes.length; j++) {
                var node = records[i].addedNodes[j];
                if (node.nodeType !== 1 || !node.isConnected) continue;
                var spacer = node.matches('.virtualized-grid-spacer') ? node : node.querySelector('.virtualized-grid-spacer');
                var leading = spacer && spacer.parentElement.querySelector(':scope > .virtualized-grid-spacer[data-scroll-storage-key]');
                if (!leading || leading.style.height) continue;
                var saved = sizeGridEarly(leading);
                if (!saved) continue;
                // A page load goes back to the saved position too (the module restores it on every start).
                if (document.readyState === 'loading' && !location.hash) document.documentElement.setAttribute('data-scroll-restoring', '');
                if (document.documentElement.hasAttribute('data-scroll-restoring')) {
                    window.scrollTo({ top: saved, behavior: 'instant' });
                }
            }
        }
    }).observe(document, { childList: true, subtree: true });
})();
