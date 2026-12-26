/* Counts displayed animation frames without changing the page's rAF contract. */
(function () {
    if (window.__diffcutFpsInstalled) return;
    window.__diffcutFpsInstalled = true;
    var raf = window.requestAnimationFrame;
    if (typeof raf !== 'function') return;
    var frames = 0;
    var since = performance.now();
    var value = 0;
    var lastFrame = -1;
    window.requestAnimationFrame = function (callback) {
        return raf.call(window, function (ts) {
            var now = performance.now();
            var frame = typeof ts === 'number' ? ts : now;
            if (frame !== lastFrame) {
                frames++;
                lastFrame = frame;
            }
            var elapsed = now - since;
            if (elapsed >= 500) {
                value = frames * 1000 / elapsed;
                frames = 0;
                since = now;
            }
            return callback(ts);
        });
    };
    window.DiffcutFps = function () {
        var now = performance.now();
        var elapsed = now - since;
        if (elapsed <= 0) return value;
        if (elapsed >= 500) {
            value = frames * 1000 / elapsed;
            frames = 0;
            since = now;
        }
        return value;
    };
})();
