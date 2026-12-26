// MV + PIXI 4: uploading a whole IconSet taller than MAX_TEXTURE_SIZE turns
// all event icons (including transparent index zero) into opaque black squares.
// Use MV's own frame-sized canvas path, without resizing the original atlas.
(function () {
    'use strict';
    if (!window.Sprite || !window.Graphics || !window.PIXI || !/^4\./.test(PIXI.VERSION)) return;
    var proto = Sprite.prototype, needsTint = proto._needsTint, limit, context;
    if (!needsTint || !proto._createTinter || !proto._executeTint) return;
    proto._needsTint = function () {
        if (needsTint.apply(this, arguments)) return true;
        var b = this._bitmap, frame = this._realFrame;
        if (!b || !frame) return false;
        var gl = Graphics._renderer && Graphics._renderer.gl;
        if (!gl) return false;
        if (!limit || context !== gl) {
            context = gl;
            limit = Math.min(8192, gl.getParameter(gl.MAX_TEXTURE_SIZE));
            if (!limit) return false;
            console.info('Diffcut atlas frame limit: ' + limit);
        }
        return Math.max(b.width, b.height) > limit && Math.max(frame.width, frame.height) <= limit;
    };
})();
