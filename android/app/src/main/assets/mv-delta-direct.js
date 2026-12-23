// MV 1.6 lazy Bitmap source. Leave writable canvas and base texture to MV.
(function () {
    'use strict';
    var root = new URL('.', location.href), frames = new Set(), ready = false;
    fetch(new URL('js/cgt-index.json', root)).then(function (r) {
        if (!r.ok) throw new Error('index'); return r.json();
    }).then(function (index) {
        if (index.version !== 2) return;
        index.files.forEach(function (f) { frames.add(f.name.toLowerCase()); }); ready = true;
    }).catch(function () {});
    window.addEventListener('load', function () {
        var B = window.Bitmap, U = window.Utils, D = window.Decrypter;
        if (!B || !U || U.RPGMAKER_NAME !== 'MV' || !/^1\.6\./.test(U.RPGMAKER_VERSION) || !D || !window.ImageData) return;
        var p = B.prototype, request = p._requestImage, decode = p.decode, clear = p._clearImgInstance;
        if ([request, decode, clear, p._createCanvas, p._createBaseTexture, p._callLoadListeners].some(function (f) { return typeof f !== 'function'; })) return;
        var stats = window.DiffcutDirect = {success:0, fallback:0}, sources = new WeakSet();
        function locate(url) {
            if (!ready) return;
            try {
                var u = new URL(url, root);
                if (u.search || u.hash || !u.href.startsWith(root.href)) return;
                var name = decodeURIComponent(u.href.slice(root.href.length));
                if (D.hasEncryptedImages && !D.checkImgIgnore(url)) name = name.replace(/\.png$/i, '.rpgmvp');
                if (frames.has(name.toLowerCase())) return new URL('__diffcut/rgba/' + name.split('/').map(encodeURIComponent).join('/'), root);
            } catch (_) {}
        }
        p.decode = function () {
            if (this._diffcutPixelToken) { this._decodeAfterRequest = true; return; }
            return decode.apply(this, arguments);
        };
        p._clearImgInstance = function () {
            this._diffcutPixelToken = null;
            if (!this._image || !sources.has(this._image)) return clear.apply(this, arguments);
            this._image = this._loadListener = this._errorListener = null;
        };
        p._requestImage = function (url) {
            var b = this;
            b._diffcutPixelToken = null;
            var target = b._decodeAfterRequest && !b.__canvas && !b.__baseTexture && !b._image && locate(url);
            if (!target) return request.apply(b, arguments);
            var token = {};
            b._diffcutPixelToken = token;
            b._url = url;
            b._loadingState = 'requesting';
            function fallback() {
                if (b._diffcutPixelToken !== token) return;
                stats.fallback++;
                b._diffcutPixelToken = null;
                request.call(b, url);
            }
            fetch(target).then(function (r) {
                var size = /^(\d+)x(\d+)$/.exec(r.headers.get('X-Diffcut-Size') || '');
                if (!r.ok || !size) throw new Error('RGBA unavailable');
                return r.arrayBuffer().then(function (bytes) {
                    var w = +size[1], h = +size[2];
                    if (!w || !h || bytes.byteLength !== w*h*4 || bytes.byteLength > 16*1024*1024) throw new Error('RGBA length');
                    if (b._diffcutPixelToken !== token) return;
                    var source = document.createElement('canvas');
                    source.width = w; source.height = h;
                    source.getContext('2d').putImageData(new ImageData(new Uint8ClampedArray(bytes),w,h),0,0);
                    return source;
                });
            }).then(function (source) {
                if (!source || b._diffcutPixelToken !== token) return;
                sources.add(source);
                b._image = source;
                b._diffcutPixelToken = null;
                b._loadingState = 'loaded';
                if (++stats.success === 1) console.info('Diffcut MV direct RGBA active');
                b._callLoadListeners();
            }, fallback);
        };
    }, {capture:true, once:true});
})();
