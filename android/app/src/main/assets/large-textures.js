// Fit image/canvas uploads to the current GPU without changing logical texture size or UVs.
(function () {
    'use strict';
    if (!window.PIXI) return;
    var limits = new WeakMap(), logged = false;
    function fit(gl, source) {
        // PIXI 5 ImageResource can pass a decoded bitmap instead of the DOM image.
        if (!(source instanceof HTMLImageElement || source instanceof HTMLCanvasElement ||
              (typeof ImageBitmap !== 'undefined' && source instanceof ImageBitmap) ||
              (typeof OffscreenCanvas !== 'undefined' && source instanceof OffscreenCanvas))) return source;
        var w = source.naturalWidth || source.width, h = source.naturalHeight || source.height;
        var limit = limits.get(gl);
        if (!limit) {
            limit = gl.getParameter(gl.MAX_TEXTURE_SIZE);
            if (!limit) return source;
            limits.set(gl, limit);
        }
        if (!w || !h || Math.max(w,h)<=limit) return source;
        // Also bound the temporary canvas on GPUs that advertise very large textures.
        var scale = Math.min(limit/Math.max(w,h),Math.sqrt(8388608/(w*h)));
        function dimension(n) {
            var scaled=Math.max(1,Math.floor(n*scale));
            // PIXI may request mipmaps/repeat for originally power-of-two textures on WebGL 1.
            return (n & (n-1))===0 ? Math.pow(2,Math.floor(Math.log2(scaled))) : scaled;
        }
        var canvas=document.createElement('canvas');
        canvas.width=dimension(w); canvas.height=dimension(h);
        var ctx=canvas.getContext('2d'); if (!ctx) return source;
        ctx.drawImage(source,0,0,canvas.width,canvas.height);
        if (!logged) {
            logged=true;
            console.info('Diffcut oversized texture: '+w+'x'+h+' -> '+canvas.width+'x'+canvas.height+' (GPU '+limit+')');
        }
        return canvas;
    }
    if (/^4\./.test(PIXI.VERSION) && PIXI.glCore && PIXI.glCore.GLTexture) {
        var mv=PIXI.glCore.GLTexture.prototype, upload=mv.upload;
        if (typeof upload==='function') mv.upload=function (source) {
            var fitted=fit(this.gl,source);
            return fitted===source?upload.apply(this,arguments):upload.call(this,fitted);
        };
    } else if (/^5\./.test(PIXI.VERSION) && PIXI.resources && PIXI.resources.BaseImageResource) {
        var mz=PIXI.resources.BaseImageResource.prototype, nativeUpload=mz.upload;
        if (typeof nativeUpload==='function') mz.upload=function (renderer,base,texture,source) {
            source=source || this.source;
            if (base.target!==renderer.gl.TEXTURE_2D || (base.resource && base.resource!==this)) return nativeUpload.apply(this,arguments);
            var gl=renderer.gl, fitted=fit(gl,source);
            if (fitted===source) return nativeUpload.apply(this,arguments);
            gl.pixelStorei(gl.UNPACK_PREMULTIPLY_ALPHA_WEBGL,base.alphaMode===PIXI.ALPHA_MODES.UNPACK);
            // Only the GPU allocation changes; BaseTexture geometry still describes the original.
            gl.texImage2D(base.target,0,base.format,base.format,base.type,fitted);
            texture.width=fitted.width; texture.height=fitted.height;
            return true;
        };
    }
})();
