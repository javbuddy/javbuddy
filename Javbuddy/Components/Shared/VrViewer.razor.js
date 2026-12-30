// Owns the client-side behaviour of the players' VR 2D view: it draws one eye of a
// VR <video> onto a WebGL canvas through a virtual camera, so the
// fisheye/equirectangular warp is undone and dragging looks around. It runs entirely in the browser;
// a redraw per pointer move over SignalR would lag.
//
// Assumptions (best-effort by design): a 180° frame is left-eye | right-eye (fisheye: the image circle
// fills the eye's box; equirectangular: the eye box spans 180° x 180°), and a 360° one is equirectangular
// with one eye above the other, each spanning 360° x 180°. A 3D film is a flat picture per eye at its full size,
// above or next to the other's: one eye is shown as it is, whole and without looking around. Other layouts
// and fisheye lenses wider than 180° are not handled.
//
// The video is Javbuddy's own same-origin stream, so WebGL can sample its frames directly.

import { isShortcutBlocked } from './ScrubBar.razor.js';

const VERTICAL_FOV_DEGREES = 75;
const DRAG_THRESHOLD_PX = 4;
// The strip at the bottom of the <video> where the browser draws its native controls, if it has them;
// presses there are left to the browser instead of starting a drag.
const CONTROLS_STRIP_PX = 56;
const MAX_DEVICE_PIXEL_RATIO = 2;

// The projections of the VR view menu: how far the eye's picture reaches to each side, and which half of the frame
// is the eye that's drawn (left, or top).
const PROJECTIONS = {
    equirect: { fisheye: false, halfYaw: Math.PI / 2, topBottom: false },
    fisheye: { fisheye: true, halfYaw: Math.PI / 2, topBottom: false },
    'equirect360-tb': { fisheye: false, halfYaw: Math.PI, topBottom: true },
    'flat-tb': { flat: true, topBottom: true },
    'flat-sbs': { flat: true, topBottom: false },
};

// Keyed by a per-component string, not the root element: the component is disposed after its element has left
// the DOM (e.g. enhanced navigation with the player open), where Blazor can no longer resolve the ElementReference,
// so a lookup by root would find nothing and leave the window listener and the frame loop running.
const instances = new Map();

const VERTEX_SHADER = `
attribute vec2 aPos;
varying vec2 vNdc;
void main() {
    vNdc = aPos;
    gl_Position = vec4(aPos, 0.0, 1.0);
}`;

// For each output pixel: build the camera ray, rotate it by the look direction (pitch, then yaw
// about the world's up axis), then find where that ray lands in the eye's image.
const FRAGMENT_SHADER = `
precision highp float;
varying vec2 vNdc;
uniform sampler2D uVideo;
uniform vec2 uLook;        // yaw, pitch in radians (positive = right, up)
uniform vec2 uTanHalfFov;  // tan of the half field of view, horizontal and vertical
uniform float uProjection; // 0 = fisheye, 1 = equirectangular, 2 = flat
uniform float uHalfYaw;    // how far an equirectangular eye reaches to each side, in radians
uniform vec2 uFlatSize;    // the share of the canvas's width and height that a flat picture fills
uniform vec2 uEyeSize;     // the eye's share of the texture's width and height: 1 = all of it
const float PI = 3.14159265359;

void main() {
    vec3 ray = normalize(vec3(vNdc * uTanHalfFov, 1.0));
    float cp = cos(uLook.y), sp = sin(uLook.y);
    ray = vec3(ray.x, ray.y * cp + ray.z * sp, -ray.y * sp + ray.z * cp);
    float cy = cos(uLook.x), sy = sin(uLook.x);
    ray = vec3(ray.x * cy + ray.z * sy, ray.y, -ray.x * sy + ray.z * cy);

    // e = position within the eye's box, -1..1 on both axes.
    vec2 e;
    if (uProjection > 1.5) {
        e = vNdc / uFlatSize;
    } else if (uProjection < 0.5) {
        // Equidistant fisheye: distance from the image centre is proportional to the angle off-axis.
        float theta = acos(clamp(ray.z, -1.0, 1.0));
        vec2 dir = length(ray.xy) > 0.0 ? normalize(ray.xy) : vec2(0.0);
        e = dir * (theta / (PI * 0.5));
    } else {
        e = vec2(atan(ray.x, ray.z) / uHalfYaw, asin(clamp(ray.y, -1.0, 1.0)) / (PI * 0.5));
    }

    // Outside the eye's picture. The margin keeps rounding from drawing a black line where a 360° picture's sides meet.
    if (abs(e.x) > 1.0001 || abs(e.y) > 1.0001 || (uProjection < 0.5 && length(e) > 1.0)) {
        gl_FragColor = vec4(0.0, 0.0, 0.0, 1.0);
        return;
    }
    // The eye starts at the texture's top left; texture row 0 is the top of the video.
    gl_FragColor = texture2D(uVideo, (0.5 + vec2(e.x, -e.y) * 0.5) * uEyeSize);
}`;

export function init(root, videoSelector, key) {
    dispose(key);

    const video = document.querySelector(videoSelector);
    const canvas = root?.querySelector('.vr-viewer-canvas');
    const errorBox = root?.querySelector('.vr-viewer-error');
    if (!video || !canvas || !errorBox) return;

    const showError = (message) => {
        errorBox.textContent = message;
        errorBox.hidden = false;
    };

    // preserveDrawingBuffer keeps the last drawn frame readable after it is presented (a redraw only
    // happens when the video frame or the view changes), e.g. for screenshots and the E2E test.
    const gl = canvas.getContext('webgl', { alpha: false, antialias: false, preserveDrawingBuffer: true });
    const program = gl && createProgram(gl);
    if (!program) {
        showError('WebGL is not available in this browser, so the video cannot be shown in VR 2D.');
        return;
    }
    gl.useProgram(program);

    const buffer = gl.createBuffer();
    gl.bindBuffer(gl.ARRAY_BUFFER, buffer);
    gl.bufferData(gl.ARRAY_BUFFER, new Float32Array([-1, -1, 3, -1, -1, 3]), gl.STATIC_DRAW);
    const position = gl.getAttribLocation(program, 'aPos');
    gl.enableVertexAttribArray(position);
    gl.vertexAttribPointer(position, 2, gl.FLOAT, false, 0, 0);

    const texture = gl.createTexture();
    gl.bindTexture(gl.TEXTURE_2D, texture);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.LINEAR);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, gl.LINEAR);

    const uLook = gl.getUniformLocation(program, 'uLook');
    const uTanHalfFov = gl.getUniformLocation(program, 'uTanHalfFov');
    const uProjection = gl.getUniformLocation(program, 'uProjection');
    const uHalfYaw = gl.getUniformLocation(program, 'uHalfYaw');
    const uFlatSize = gl.getUniformLocation(program, 'uFlatSize');
    const uEyeSize = gl.getUniformLocation(program, 'uEyeSize');

    let yaw = 0;
    let pitch = 0;
    let projection = null;
    let projectionName = null;
    let hasFrame = false;
    // The projection the texture was uploaded for, the eye's share of it, and the shape of the whole frame: the video's own
    // size is 0 while its next source loads, when the last frame may still be redrawn.
    let uploaded = null;
    let canCrop = cropsFrames(gl);
    // Set whenever the video may have a new frame to upload. `currentTime` is no signal for that: a
    // seek moves it immediately, before the frame at the new position exists.
    let frameStale = true;
    let dirty = true;
    let stopped = false;
    let frameRequest = 0;

    const tanHalfFovY = Math.tan((VERTICAL_FOV_DEGREES * Math.PI) / 360);
    const aspect = () => (canvas.height > 0 ? canvas.width / canvas.height : 1);

    // Keep the view inside what the eye covers, so a drag can't scroll off into black. A 360° picture has no
    // sides: the view turns all the way around.
    const clampLook = () => {
        // A flat picture has no direction to look in; the one from before is kept for the next projection.
        if (!projection || projection.flat) return;
        // Full turns look the same but would clamp to a side when a narrower projection is picked.
        yaw -= 2 * Math.PI * Math.round(yaw / (2 * Math.PI));
        const maxYaw = projection.halfYaw >= Math.PI ? Infinity : Math.max(0, projection.halfYaw - Math.atan(tanHalfFovY * aspect()));
        const maxPitch = Math.max(0, Math.PI / 2 - Math.atan(tanHalfFovY));
        yaw = Math.min(Math.max(yaw, -maxYaw), maxYaw);
        pitch = Math.min(Math.max(pitch, -maxPitch), maxPitch);
    };

    // The part of the canvas that one eye's flat picture fills without being stretched or cut off.
    const flatSize = () => {
        const relative = (uploaded.frameAspect * (uploaded.projection.topBottom ? 2 : 0.5)) / aspect();
        return relative > 1 ? [1, 1 / relative] : [relative, 1];
    };

    const resize = () => {
        const ratio = Math.min(window.devicePixelRatio || 1, MAX_DEVICE_PIXEL_RATIO);
        const width = Math.max(1, Math.round(canvas.clientWidth * ratio));
        const height = Math.max(1, Math.round(canvas.clientHeight * ratio));
        // Assigning width/height clears the canvas even to the same value, so only touch them on
        // a real change (ResizeObserver also fires once right after observe()).
        if (canvas.width === width && canvas.height === height) return;
        canvas.width = width;
        canvas.height = height;
        clampLook();
        dirty = true;
    };
    const resizeObserver = new ResizeObserver(resize);
    resizeObserver.observe(canvas);
    resize();

    const markFrameStale = () => { frameStale = true; };
    const canTrackFrames = typeof video.requestVideoFrameCallback === 'function';
    let videoFrameRequest = 0;
    const onVideoFrame = () => {
        frameStale = true;
        videoFrameRequest = video.requestVideoFrameCallback(onVideoFrame);
    };
    if (canTrackFrames) {
        videoFrameRequest = video.requestVideoFrameCallback(onVideoFrame);
    }
    // While paused no frames are presented, but a seek or a fresh load still produces one.
    const staleEvents = ['seeked', 'loadeddata', 'canplay'];
    staleEvents.forEach((name) => video.addEventListener(name, markFrameStale));

    const stop = () => {
        stopped = true;
        cancelAnimationFrame(frameRequest);
        if (canTrackFrames) video.cancelVideoFrameCallback(videoFrameRequest);
        staleEvents.forEach((name) => video.removeEventListener(name, markFrameStale));
    };

    const upload = (source) => gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, gl.RGBA, gl.UNSIGNED_BYTE, source);

    // Only one eye is drawn, so only that half is uploaded: an 8K frame is over 100 MB as RGBA. A browser
    // that can't crop gets the whole frame, from then on.
    const uploadFrame = () => {
        const frameAspect = video.videoWidth / video.videoHeight;
        if (canCrop) {
            try {
                uploaded = { projection, frameAspect, eyeSize: uploadEye(video, projection.topBottom, upload) };
                return;
            } catch (error) {
                // InvalidStateError: the video has no frame to crop yet, which passes. Anything else won't.
                if (error?.name !== 'InvalidStateError') canCrop = false;
            }
        }
        upload(video);
        uploaded = { projection, frameAspect, eyeSize: projection.topBottom ? [1, 0.5] : [0.5, 1] };
    };

    const render = () => {
        if (stopped) return;
        // Its element left the DOM without dispose reaching us: stop rather than render forever.
        if (!canvas.isConnected) {
            dispose(key);
            return;
        }
        frameRequest = requestAnimationFrame(render);

        if (projectionName !== root.dataset.projection) {
            projectionName = root.dataset.projection;
            projection = PROJECTIONS[projectionName] ?? PROJECTIONS.equirect;
            clampLook();
            // Another projection may draw another half of the frame, so upload it again, which also redraws.
            frameStale = true;
        }

        // Without requestVideoFrameCallback, re-upload every animation frame while playing.
        if ((frameStale || (!canTrackFrames && !video.paused)) && video.readyState >= 2 && video.videoWidth > 0) {
            try {
                uploadFrame();
            } catch {
                stop();
                showError('This video cannot be shown in VR 2D: the browser blocked reading its frames. Set the VR view to Off to keep watching normally.');
                return;
            }
            frameStale = false;
            hasFrame = true;
            dirty = true;
        }

        if (!dirty || !hasFrame) return;
        dirty = false;
        gl.viewport(0, 0, canvas.width, canvas.height);
        gl.uniform2f(uLook, yaw, pitch);
        gl.uniform2f(uTanHalfFov, tanHalfFovY * aspect(), tanHalfFovY);
        if (uploaded.projection.flat) {
            gl.uniform1f(uProjection, 2);
            gl.uniform2f(uFlatSize, ...flatSize());
        } else {
            gl.uniform1f(uProjection, uploaded.projection.fisheye ? 0 : 1);
            gl.uniform1f(uHalfYaw, uploaded.projection.halfYaw);
        }
        gl.uniform2f(uEyeSize, ...uploaded.eyeSize);
        gl.drawArrays(gl.TRIANGLES, 0, 3);
    };

    // A video that fails is the VideoPlayerColumn's to report: it hears every error, while this script often isn't
    // loaded yet when the video fails. Drawing goes on, for when the same video loads after all.

    // Dragging on the video pans the view. It is listened for on the <video> itself, not the
    // canvas, so hovering still reveals the native controls and a plain click still toggles
    // playback; a drag's trailing click is swallowed so it doesn't also pause the video.
    const inControlsStrip = (event) => video.controls && event.clientY > video.getBoundingClientRect().bottom - CONTROLS_STRIP_PX;
    let drag = null;
    let swallowClick = false;
    const onPointerDown = (event) => {
        if (event.button !== 0 || !event.isPrimary || projection?.flat) return;
        if (inControlsStrip(event)) return;
        drag = { id: event.pointerId, x: event.clientX, y: event.clientY, moved: false };
    };
    const onPointerMove = (event) => {
        if (!drag || event.pointerId !== drag.id) return;
        const dx = event.clientX - drag.x;
        const dy = event.clientY - drag.y;
        if (!drag.moved) {
            if (Math.hypot(dx, dy) < DRAG_THRESHOLD_PX) return;
            drag.moved = true;
            video.setPointerCapture(event.pointerId);
        }
        // Grab-style: the scene follows the pointer, so the camera moves the opposite way.
        const radiansPerPixel = (2 * Math.atan(tanHalfFovY)) / Math.max(canvas.clientHeight, 1);
        yaw -= dx * radiansPerPixel;
        pitch += dy * radiansPerPixel;
        clampLook();
        dirty = true;
        drag.x = event.clientX;
        drag.y = event.clientY;
    };
    const onPointerEnd = (event) => {
        if (!drag || event.pointerId !== drag.id) return;
        if (drag.moved) {
            swallowClick = true;
            setTimeout(() => { swallowClick = false; }, 0);
        }
        drag = null;
    };
    const onClickCapture = (event) => {
        if (!swallowClick) return;
        event.stopImmediatePropagation();
        event.preventDefault();
    };

    // Not bindFullscreen (ScrubBar.razor.js): that also moves focus into the column, resumes fullscreen
    // across a re-render and toggles a class, none of which this viewer did, and on teardown it
    // arms a resume where this viewer exits fullscreen. Only the F key, the double-click and the video's own request go to the column here.
    // The player column includes the area plus the optional scrub bar, so fullscreening it keeps
    // all player controls visible. The viewer is rendered inside .video-player-area.
    const container = root.closest('.video-player-column') || root.parentElement || video.parentElement || video;
    // The scrub bar and the clip controls bind F and the double-click themselves (bindFullscreen). Handling them here
    // too would toggle twice, so this viewer does it only for a player without either.
    const columnHasFullscreen = () => container.querySelector('.scrub-bar-fullscreen, .clip-controls-fullscreen') !== null;
    const isFullscreen = () => document.fullscreenElement === container;

    const toggleFullscreen = () => {
        if (isFullscreen()) {
            if (document.exitFullscreen) {
                document.exitFullscreen().catch(() => {});
            }
        } else {
            const req = container.requestFullscreen || container.webkitRequestFullscreen;
            if (req) {
                req.call(container).catch(() => {});
            }
        }
    };

    const onDblClick = (event) => {
        if (columnHasFullscreen() || inControlsStrip(event)) return;
        toggleFullscreen();
    };
    video.addEventListener('dblclick', onDblClick);

    const onKeyDown = (event) => {
        if (event.key === 'f' || event.key === 'F') {
            if (columnHasFullscreen() || isShortcutBlocked(event)) return;
            event.preventDefault();
            toggleFullscreen();
        }
    };
    window.addEventListener('keydown', onKeyDown);

    const originalRequestFullscreen = video.requestFullscreen;
    video.requestFullscreen = function(options) {
        const req = container.requestFullscreen || container.webkitRequestFullscreen;
        return req ? req.call(container, options) : originalRequestFullscreen.call(video, options);
    };
    const originalWebkitRequestFullscreen = video.webkitRequestFullscreen;
    if (typeof video.webkitRequestFullscreen === 'function') {
        video.webkitRequestFullscreen = function(options) {
            const req = container.requestFullscreen || container.webkitRequestFullscreen;
            return req ? req.call(container, options) : originalWebkitRequestFullscreen.call(video, options);
        };
    }

    video.addEventListener('click', onClickCapture, true);
    video.addEventListener('pointerdown', onPointerDown);
    video.addEventListener('pointermove', onPointerMove);
    video.addEventListener('pointerup', onPointerEnd);
    video.addEventListener('pointercancel', onPointerEnd);

    frameRequest = requestAnimationFrame(render);

    instances.set(key, () => {
        stop();
        resizeObserver.disconnect();
        video.removeEventListener('click', onClickCapture, true);
        video.removeEventListener('pointerdown', onPointerDown);
        video.removeEventListener('pointermove', onPointerMove);
        video.removeEventListener('pointerup', onPointerEnd);
        video.removeEventListener('pointercancel', onPointerEnd);
        video.removeEventListener('dblclick', onDblClick);
        window.removeEventListener('keydown', onKeyDown);
        video.requestFullscreen = originalRequestFullscreen;
        if (originalWebkitRequestFullscreen) {
            video.webkitRequestFullscreen = originalWebkitRequestFullscreen;
        }
        // With the column's own controls, fullscreen isn't this viewer's to end: a playlist's next clip replaces the viewer.
        if (!columnHasFullscreen() && isFullscreen() && document.exitFullscreen) {
            document.exitFullscreen().catch(() => {});
        }
        gl.getExtension('WEBGL_lose_context')?.loseContext();
    });
}

export function dispose(key) {
    const teardown = instances.get(key);
    if (teardown) {
        teardown();
        instances.delete(key);
    }
}

// Whether a cropped VideoFrame uploads as only its crop. Safari's keeps the crop as a note and uploads the whole frame,
// without an error, so both eyes would be drawn as one: tried once with a frame that is black on the left and white on
// the right. Firefox crops, but by copying the whole frame first, which may cost more than it saves.
function cropsFrames(gl) {
    if (typeof VideoFrame !== 'function' || navigator.userAgent.includes('Firefox')) return false;
    const picture = document.createElement('canvas');
    picture.width = 32;
    picture.height = 16;
    const context = picture.getContext('2d');
    context.fillRect(0, 0, 16, 16);
    context.fillStyle = '#fff';
    context.fillRect(16, 0, 16, 16);

    const viewerTexture = gl.getParameter(gl.TEXTURE_BINDING_2D);
    const texture = gl.createTexture();
    const framebuffer = gl.createFramebuffer();
    let whole = null;
    let half = null;
    try {
        whole = new VideoFrame(picture, { timestamp: 0 });
        half = new VideoFrame(whole, { visibleRect: { x: 0, y: 0, width: 16, height: 16 } });
        gl.bindTexture(gl.TEXTURE_2D, texture);
        gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, gl.RGBA, gl.UNSIGNED_BYTE, half);
        gl.bindFramebuffer(gl.FRAMEBUFFER, framebuffer);
        gl.framebufferTexture2D(gl.FRAMEBUFFER, gl.COLOR_ATTACHMENT0, gl.TEXTURE_2D, texture, 0);
        // Column 12 is black in the crop. Uploaded whole, the texture is 32 wide, or squeezed into 16 and white there.
        const pixel = new Uint8Array(4);
        gl.readPixels(12, 8, 1, 1, gl.RGBA, gl.UNSIGNED_BYTE, pixel);
        const squeezed = pixel[3] !== 255 || pixel[0] > 127;
        gl.readPixels(24, 8, 1, 1, gl.RGBA, gl.UNSIGNED_BYTE, pixel.fill(0));
        return !squeezed && pixel[0] === 0 && gl.getError() === gl.NO_ERROR;
    } catch {
        return false;
    } finally {
        half?.close();
        whole?.close();
        gl.bindFramebuffer(gl.FRAMEBUFFER, null);
        gl.bindTexture(gl.TEXTURE_2D, viewerTexture);
        gl.deleteFramebuffer(framebuffer);
        gl.deleteTexture(texture);
    }
}

// Uploads the left or top half of the video's current frame and returns the eye's share of the width and height of
// what was uploaded. Throws when the browser can't. The frames are closed right away: an open one holds on to a decoder's buffer.
function uploadEye(video, topBottom, upload) {
    const frame = new VideoFrame(video);
    try {
        // The crop would be in the picture's unrotated pixels.
        if (frame.rotation) throw new Error('rotated video');
        // In the frame's own pixels, which differ from videoWidth when the pixels aren't square.
        const { x, y, width, height } = frame.visibleRect;
        // An even size, as chroma is stored per two pixels; rounded up, so none of the eye is lost.
        const half = (size) => Math.ceil(size / 4) * 2;
        const crop = topBottom ? { x, y, width, height: half(height) } : { x, y, width: half(width), height };
        const eye = new VideoFrame(frame, { visibleRect: crop });
        try {
            upload(eye);
        } finally {
            eye.close();
        }
        return topBottom ? [1, height / 2 / crop.height] : [width / 2 / crop.width, 1];
    } finally {
        frame.close();
    }
}

function createProgram(gl) {
    const compile = (type, source) => {
        const shader = gl.createShader(type);
        gl.shaderSource(shader, source);
        gl.compileShader(shader);
        return gl.getShaderParameter(shader, gl.COMPILE_STATUS) ? shader : null;
    };
    const vertex = compile(gl.VERTEX_SHADER, VERTEX_SHADER);
    const fragment = compile(gl.FRAGMENT_SHADER, FRAGMENT_SHADER);
    if (!vertex || !fragment) return null;

    const program = gl.createProgram();
    gl.attachShader(program, vertex);
    gl.attachShader(program, fragment);
    gl.linkProgram(program);
    return gl.getProgramParameter(program, gl.LINK_STATUS) ? program : null;
}
