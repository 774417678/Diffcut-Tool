// SPDX-License-Identifier: MIT
// Offline video adapter. Keep the original texture source and its event listeners.
(function () {
    'use strict';
    if (typeof HTMLVideoElement === 'undefined') return;
    console.log('Diffcut player loaded');
    const proto = HTMLVideoElement.prototype;
    const src = Object.getOwnPropertyDescriptor(HTMLMediaElement.prototype, 'src');
    const {play, pause, load} = proto;
    const pending = new WeakMap();
    const suspended = new Set();
    addEventListener('diffcut-preview-end', () => {
        for (const video of suspended) {
            if (pending.has(video)) play.call(video).catch(() => {});
        }
        suspended.clear();
    });
    const limit = 12 * 1024 * 1024;
    let reserved = 0;

    function clear(video) {
        const state = pending.get(video);
        if (!state) return;
        suspended.delete(video);
        pending.delete(video);
        state.controller.abort();
        if (state.url) URL.revokeObjectURL(state.url);
        reserved -= state.bytes;
    }

    async function prepare(video, state) {
        try {
            const response = await fetch(state.source, {signal: state.controller.signal});
            const bytes = Number(response.headers.get('X-Diffcut-Video-Length') || response.headers.get('Content-Length'));
            if (response.status !== 200 || !Number.isSafeInteger(bytes) || bytes <= 0 ||
                bytes > limit - reserved) {
                state.controller.abort();
                throw new Error('stream '+response.status+' bytes='+bytes+' reserved='+reserved);
            }
            state.bytes = bytes;
            reserved += bytes;
            const blob = await response.blob();
            if (pending.get(video) !== state) return;
            if (blob.size !== bytes) throw new Error('incomplete');
            state.url = URL.createObjectURL(blob);
            src.set.call(video, state.url);
        } catch (error) {
            if (pending.get(video) !== state) return;
            console.log('Diffcut fallback '+error.message);
            clear(video);
            src.set.call(video, state.source);
        }
    }

    proto.remove = function () { clear(this); Element.prototype.remove.call(this); };
    const append = Node.prototype.appendChild;
    proto.appendChild = function (child) {
        // PIXI 4 uses a single detached source followed by load().
        if (child instanceof HTMLSourceElement && !this.firstElementChild && !this.hasAttribute('src')
                && !this.isConnected && child.src && /\.(webm|mp4)(\?|$)/i.test(child.src)
                && new URL(child.src).origin===location.origin && this.canPlayType(child.type || 'video/webm')) {
            start(this,child.src);
            return child;
        }
        return append.call(this,child);
    };
    function start(video,source) {
        pause.call(video);
        const state = {source, bytes: 0, controller: new AbortController()};
        pending.set(video, state);
        addEventListener('diffcut-preview-start', () => {
            if (!video.paused && !video.ended) {
                suspended.add(video);
                pause.call(video);
            }
        }, {signal: state.controller.signal});
        state.ready = prepare(video, state);
        let prev=0, loops=0;
        const report=event=>{
            if(pending.get(video)!==state) return;
            if(prev-video.currentTime>0.5) loops++;
            prev=video.currentTime;
            if(event.type!=='timeupdate'||loops>state.lastLoop) {
                console.log('Diffcut player '+event.type+' '+video.currentSrc.split(':')[0]+' t='+prev.toFixed(2)+' duration='+video.duration+' loops='+loops+' frames='+video.getVideoPlaybackQuality().totalVideoFrames);
                state.lastLoop=loops;
            }
        };
        for(const e of ['playing','timeupdate','seeked','error','ended'])video.addEventListener(e,report,{signal:state.controller.signal});
    }
    Object.defineProperty(proto, 'src', {
        configurable: true, enumerable: true,
        get() {
            const state = pending.get(this);
            return state ? state.source : src.get.call(this);
        },
        set(value) {
            clear(this);
            let url;
            try { url = new URL(value, document.baseURI); } catch (_) {}
            if (!url || url.origin !== location.origin || !/\.(mp4|webm|m4v)$/i.test(url.pathname)
                || this.srcObject || (!this.loop && !this.muted)) {
                src.set.call(this, value);
                return;
            }
            start(this,url.href);
        }
    });
    proto.play = function () {
        const state = pending.get(this);
        if (!state || state.url) return play.call(this);
        state.paused = false;
        return state.ready.then(() => {
            const current = pending.get(this);
            if (state.paused || (current && current !== state) || this.src !== state.source)
                throw new DOMException('Source changed', 'AbortError');
            return play.call(this);
        });
    };
    proto.pause = function () {
        const state = pending.get(this);
        suspended.delete(this);
        if (state) state.paused = true;
        return pause.call(this);
    };
    proto.removeAttribute = function (name) {
        if (String(name).toLowerCase() === 'src') clear(this);
        return Element.prototype.removeAttribute.call(this, name);
    };
    proto.load = function () {
        const state = pending.get(this);
        if (!state || state.url) return load.call(this);
    };
})();
