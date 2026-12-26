// Appended to the core, before SceneManager initializes PIXI.
(function (mv, forceCanvas) {
    'use strict';
    var g = window.Graphics, limit = 0, failed = false, entered = false;
    if (!g || window.DiffcutRenderState) return;

    // Gecko desktop mode may expose a visual viewport wider than the initial
    // containing block. Stock MV/MZ center via auto margins and zero insets.
    // Shift the insets, NOT a transform: pageToCanvas uses offsetLeft/Top.
    var adjusted = new WeakMap(), pendingLayout = false;
    function gameLayers() {
        return [g._canvas, g._upperCanvas, g._video, window.Video && window.Video._element];
    }
    function alignViewport() {
        pendingLayout = false;
        var root = document.documentElement, view = window.visualViewport;
        if (!root || !root.style) return;
        root.style.overscrollBehavior = 'none';
        root.style.overflow = 'hidden';
        var dx = Math.max(0, (view ? view.width : window.innerWidth) - root.clientWidth);
        var dy = Math.max(0, (view ? view.height : window.innerHeight) - root.clientHeight);
        gameLayers().forEach(function (node) {
            if (!node || !node.style) return;
            var style = node.style;
            style.touchAction = 'none';
            if (style.position !== 'absolute' || style.margin !== 'auto' || style.transform ||
                parseFloat(style.right) !== 0 || parseFloat(style.bottom) !== 0) return;
            var old = adjusted.get(node);
            if ((parseFloat(style.left) !== 0 && (!old || style.left !== old.left)) ||
                (parseFloat(style.top) !== 0 && (!old || style.top !== old.top))) return;
            if (!old && !(dx > 1 || dy > 1)) return;
            style.left = (dx > 1 ? dx : 0) + 'px';
            style.top = (dy > 1 ? dy : 0) + 'px';
            adjusted.set(node,{left:style.left,top:style.top});
        });
    }
    function queueLayout() {
        if (!pendingLayout && window.requestAnimationFrame) {
            pendingLayout = true;
            window.requestAnimationFrame(alignViewport);
        }
    }
    window.addEventListener('resize',queueLayout);
    if (window.visualViewport) window.visualViewport.addEventListener('resize',queueLayout);
    if (typeof g._updateAllElements === 'function') {
        var updateElements = g._updateAllElements;
        g._updateAllElements = function () {
            var result = updateElements.apply(this,arguments);
            queueLayout();
            return result;
        };
    }
    // Native pan must not start on the transparent video above the game either.
    // Engine events still bubble; forms and scrolling plugin panels are untouched.
    document.addEventListener('touchmove', function (event) {
        var target = event.target;
        if (event.cancelable && (target === document.documentElement || target === document.body ||
            target === g._canvas || target === g._upperCanvas || target === g._video ||
            (window.Video && target === window.Video._element))) event.preventDefault();
    }, {passive:false,capture:true});

    // PlaybackQuality is batched on Android. It is not a video frame identifier.
    var texture = mv && window.PIXI && PIXI.glCore && PIXI.glCore.GLTexture;
    var videoSample = null;
    if (texture && typeof texture.prototype.upload === 'function' && window.HTMLVideoElement) {
        var uploaded = new WeakMap(), clocks = new WeakMap();
        var upload = texture.prototype.upload;
        function clockFor(video) {
            var clock = clocks.get(video);
            if (clock) return clock;
            clock = {serial:0, tick:-Infinity};
            clocks.set(video,clock);
            if (typeof video.requestVideoFrameCallback === 'function') {
                function next() {
                    clock.serial++;
                    clock.tick = performance.now();
                    if (!video.ended && !video.paused) video.requestVideoFrameCallback(next);
                    else clocks.delete(video);
                }
                video.requestVideoFrameCallback(next);
            }
            return clock;
        }
        function measure(clock,now,ms,callback) {
            if (!clock.start || now-clock.last>1000) {
                clock.start=now; clock.count=clock.total=clock.gap=0; clock.reports=0;
            }
            if (clock.last && now-clock.last<1000) clock.gap=Math.max(clock.gap,now-clock.last);
            clock.last=now;
            clock.count++; clock.total+=ms;
            if (now-clock.start>=3000) {
                var rate=(clock.count*1000/(now-clock.start)).toFixed(1);
                var cost=(clock.total/clock.count).toFixed(1);
                videoSample={at:now,rate:rate,cost:cost,gap:Math.round(clock.gap)};
                if (clock.reports++<5) console.log('Diffcut video uploads/s='+rate+' avgMs='+cost+' maxGapMs='+videoSample.gap+' callback='+callback);
                clock.count=clock.total=clock.gap=0; clock.start=now;
            }
        }
        texture.prototype.upload = function (video) {
            if (!(video instanceof HTMLVideoElement) || video.readyState<2 || video.seeking || video.paused) {
                uploaded.delete(this);
                return upload.apply(this, arguments);
            }
            var now=performance.now(), clock=clockFor(video), last=uploaded.get(this);
            var callback=now-clock.tick<120;
            // Detached videos on some WebViews receive no callbacks. Fall back to
            // the media clock, not the decoder's coarse totalVideoFrames counter.
            var frame=callback ? clock.serial : Math.floor(video.currentTime*30);
            if (last && last.clock===clock && last.callback===callback && last.frame===frame &&
                last.gl===this.gl && last.handle===this.texture && last.src===video.currentSrc &&
                last.width===video.videoWidth && last.height===video.videoHeight) return;
            var gl=this.gl, result;
            // Chromium can import a decoder surface via texImage2D; the same-size
            // texSubImage2D path in pixi-gl-core 4 often performs a CPU copy.
            if (location.protocol==='https:' && gl && this.format===gl.RGBA && this.type===gl.UNSIGNED_BYTE &&
                    typeof this.bind==='function' && video.videoWidth && video.videoHeight) {
                this.bind();
                gl.pixelStorei(gl.UNPACK_PREMULTIPLY_ALPHA_WEBGL,this.premultiplyAlpha);
                gl.texImage2D(gl.TEXTURE_2D,0,this.format,this.format,this.type,video);
                this.width=video.videoWidth; this.height=video.videoHeight;
            } else result=upload.apply(this,arguments);
            uploaded.set(this,{clock:clock,callback:callback,frame:frame,gl:gl,handle:this.texture,
                src:video.currentSrc,width:video.videoWidth,height:video.videoHeight});
            measure(clock,now,performance.now()-now,callback);
            return result;
        };
    }

    // Record only the failure class. A plugin exception need not stop the game loop.
    var issue = '', previousFrame = null;
    function record(event) {
        var script = event.target && event.target.tagName === 'SCRIPT';
        if (issue || (!script && event.target !== window)) return;
        if (script) issue = 'resource';
        else if (/\/js\/plugins\//i.test(event.filename || '')) issue = 'plugin';
        else issue = 'script';
    }
    window.addEventListener('error', record, true);
    window.addEventListener('unhandledrejection', record);

    function probe() {
        var gl;
        try {
            var canvas = document.createElement('canvas');
            canvas.width = canvas.height = 2;
            gl = canvas.getContext('webgl', {stencil:true}) ||
                canvas.getContext('experimental-webgl', {stencil:true});
            if (!gl || !gl.getContextAttributes().stencil) return false;
            limit = gl.getParameter(gl.MAX_TEXTURE_SIZE);
            var pixel = new Uint8Array(4);
            gl.clearColor(1, 0, 1, 1);
            gl.clear(gl.COLOR_BUFFER_BIT);
            gl.readPixels(0, 0, 1, 1, gl.RGBA, gl.UNSIGNED_BYTE, pixel);
            return limit > 0 && gl.getError() === gl.NO_ERROR &&
                pixel[0] === 255 && pixel[1] === 0 && pixel[2] === 255 && pixel[3] === 255;
        } catch (_) {
            return false;
        } finally {
            try { gl.getExtension('WEBGL_lose_context').loseContext(); } catch (_) {}
        }
    }
    var canvasMode = mv && forceCanvas;
    if (!canvasMode && !probe()) {
        canvasMode = mv;
        failed = !mv;
    }
    // Select MV's built-in renderer without disabling WebGL on plugin canvases.
    var create = mv ? '_createRenderer' : '_createPixiApp';
    if (typeof g[create] === 'function') {
        var original = g[create];
        g[create] = function () {
            if (canvasMode) this._rendererType = 'canvas';
            try {
                return original.apply(this, arguments);
            } finally {
                alignViewport();
                queueLayout();
                if (window.visualViewport && g._canvas && g._canvas.getBoundingClientRect) {
                    window.setTimeout(function () {
                        var root=document.documentElement, view=window.visualViewport, rect=g._canvas.getBoundingClientRect();
                        console.log('Diffcut viewport '+[root.clientWidth,root.clientHeight,window.innerWidth,window.innerHeight,
                            view.width,view.height,view.scale,view.offsetLeft,view.offsetTop,rect.left,rect.top,rect.width,rect.height].map(Math.round).join(','));
                    },1500);
                }
                // Stock MV and MZ catch PIXI construction failures internally.
                if (!(mv ? this._renderer : this._app && this._app.renderer)) failed = true;
            }
        };
    }
    // Do not tear down a game for a brief GPU reset. PIXI owns texture restoration.
    var lostAt = null, losses = 0, restores = 0;
    document.addEventListener('webglcontextlost', function (event) {
        if (event.target !== g._canvas) return;
        if (event.cancelable) event.preventDefault();
        if (lostAt === null) { lostAt = Date.now(); losses++; }
    }, true);
    document.addEventListener('webglcontextrestored', function (event) {
        if (event.target !== g._canvas || lostAt === null) return;
        lostAt = null; restores++; previousFrame = null;
    }, true);

    window.DiffcutRenderState = function () {
        var manager = window.SceneManager;
        var scene = manager && manager._scene;
        var name = scene && scene.constructor.name || '';
        var renderer = mv ? g._renderer : g._app && g._app.renderer;
        var gl = renderer && renderer.gl;
        var el = g._errorPrinter || document.getElementById('ErrorPrinter') || document.getElementById('errorPrinter');
        var message = el && el.textContent.trim() || '';
        var started = name && name !== 'Scene_Boot' && manager._sceneStarted !== false &&
            (typeof scene.isStarted !== 'function' || scene.isStarted());
        if (started && renderer) entered = true;
        var state = 'loading';
        var problem = issue;
        if (/Loading Error|Failed to load/i.test(message)) problem = 'resource';
        if (lostAt !== null) state = Date.now()-lostAt < 4000 ? 'recovering' : 'gpu';
        else if (failed || (gl && gl.isContextLost())) state = 'gpu';
        else if (message || (manager && manager._stopped)) {
            state = !problem && /webgl|shader|canvasrenderer|context lost/i.test(message) ? 'gpu' : 'error';
        } else if (started && renderer && g._canvas && g._canvas.width && g._canvas.height) state = 'drawing';
        var frame = Number(g.frameCount) || 0;
        if (state === 'drawing' && previousFrame !== null && frame > previousFrame) {
            window.removeEventListener('error', record, true);
            window.removeEventListener('unhandledrejection', record);
        }
        previousFrame = state === 'drawing' ? frame : null;
        return [state, name.slice(0,48), frame, limit, !!(canvasMode || (mv && renderer && !gl)), entered, problem];
    };
    // No background polling once startup is confirmed. Read real engine state on demand.
    window.DiffcutRenderInfo = function () {
        var state = window.DiffcutRenderState(), direct = window.DiffcutDirect;
        var renderer = mv ? g._renderer : g._app && g._app.renderer;
        var gl = renderer && renderer.gl, canvas = g._canvas;
        var backend = !renderer ? '-' : !gl ? 'Canvas' :
            typeof WebGL2RenderingContext !== 'undefined' && gl instanceof WebGL2RenderingContext ? 'WebGL 2' : 'WebGL 1';
        return {video:videoSample && performance.now()-videoSample.at<5000 ? videoSample : null,
            scrollX:window.scrollX || 0, scrollY:window.scrollY || 0,
            state:state[0], scene:state[1], frame:state[2], issue:state[6], backend:backend,
            engine:String(window.Utils && Utils.RPGMAKER_VERSION || '-').slice(0,16),
            pixi:String(window.PIXI && PIXI.VERSION || '-').slice(0,16),
            width:canvas && canvas.width, height:canvas && canvas.height,
            max:gl && !gl.isContextLost() ? gl.getParameter(gl.MAX_TEXTURE_SIZE) : 0,
            losses:losses, restores:restores, direct:direct ? direct.success : -1,
            fallback:direct ? direct.fallback : 0};
    };
})(__MV__, __CANVAS__);
