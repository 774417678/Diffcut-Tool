// Keep Scene_Boot in charge of setupNewGame, plugins, fonts and scene changes.
(function (dm) {
    'use strict';
    if (!dm || typeof dm.loadDataFile !== 'function') return;
    // Some plugins preload pictures during script evaluation, before System.json
    // sets the image format. Return the bitmap immediately so listeners attach.
    if (window.Bitmap && typeof Bitmap.load === 'function' && window.Decrypter &&
        typeof dm.onLoad === 'function') {
        var pending = [], original = Bitmap.load, onLoad = dm.onLoad;
        // In Gecko, a burst of plugin image XHRs during setup can occupy all
        // same-origin slots before selectSavefileForNewGame reads the save index
        // synchronously. Start these requests only after setup returns.
        var setup = dm.setupNewGame, queue = null, waitingImages = new WeakSet();
        var decode = Bitmap.prototype.decode;
        if (typeof decode === 'function') Bitmap.prototype.decode = function () {
            if (waitingImages.has(this)) return; // no HTMLImageElement until dispatch
            return decode.apply(this, arguments);
        };
        function dispatch(b) {
            waitingImages.delete(b);
            b._requestImage(b._url);
        }
        if (typeof setup === 'function') dm.setupNewGame = function () {
            if (queue) return setup.apply(this, arguments);
            queue = [];
            try { return setup.apply(this, arguments); }
            finally {
                var burst = queue;
                queue = null;
                if (burst.length) setTimeout(function () {
                    console.log('Diffcut MV deferred startup images: '+burst.length);
                    burst.forEach(dispatch);
                }, 0);
            }
        };
        Bitmap.load = function (url) {
            var waiting = queue || (!window.$dataSystem && pending);
            if (!waiting || !(queue ? /^img\// : /^img\/(pictures|system)\//).test(url))
                return original.apply(this, arguments);
            var bitmap = Object.create(Bitmap.prototype);
            bitmap._defer = true;
            bitmap.initialize();
            bitmap._decodeAfterRequest = true;
            bitmap._url = url;
            bitmap._loadingState = 'requesting';
            waitingImages.add(bitmap); waiting.push(bitmap);
            return bitmap;
        };
        dm.onLoad = function (data) {
            var result = onLoad.apply(this, arguments);
            if (pending && data && data === window.$dataSystem) {
                var list = pending;
                pending = null;
                list.forEach(dispatch);
            }
            return result;
        };
    }
    var load = dm.loadDataFile;
    dm.loadDataFile = function (name, src) {
        if (!Array.isArray(this._databaseFiles) ||
            !this._databaseFiles.some(function (file) { return file && file.name === name && file.src === src; }))
            return load.apply(this, arguments);
        var url = 'data/' + src;
        window[name] = null;
        fetch(url, {cache:'no-store'}).then(function (response) {
            if (!response.ok) throw new Error('database ' + response.status);
            return response.json();
        }).then(function (data) {
            window[name] = data;
            dm.onLoad(data);
        }).catch(function (error) {
            dm._errorUrl = dm._errorUrl || url;
            console.error(error);
        });
    };
})(window.DataManager);

