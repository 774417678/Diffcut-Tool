// Appended to the engine core. MZ may load its core after window.load.
(function () {
    'use strict';
    var B=window.Bitmap, U=window.Utils, D=window.Decrypter;
    if (!B || !U || !window.ImageData || !window.fetch) return;
    var mv=U.RPGMAKER_NAME==='MV' && /^1\.6\./.test(U.RPGMAKER_VERSION) && D;
    var mz=U.RPGMAKER_NAME==='MZ' && /^1\.[789]\./.test(U.RPGMAKER_VERSION);
    if (!mv && !mz) return;
    var p=B.prototype, root=new URL('.',location.href), frames=new Set();
    var stats=window.DiffcutDirect={success:0,fallback:0};
    // Only plain, metadata-free entries from the already validated native index.
    fetch(new URL('__diffcut/frames.json',root)).then(function(r) {
        if (!r.ok) throw new Error('index'); return r.json();
    }).then(function(names) {
        names.forEach(function(name){frames.add(name.toLowerCase());});
    }).catch(function(){});
    function locate(url) {
        if (!frames.size || !url) return;
        try {
            if (mz ? U.hasEncryptedImages() : D.hasEncryptedImages) return;
            var u=new URL(url,root);
            if (u.search || u.hash || !u.href.startsWith(root.href)) return;
            var name=decodeURIComponent(u.href.slice(root.href.length));
            if (frames.has(name.toLowerCase()))
                return new URL('__diffcut/rgba/'+name.split('/').map(encodeURIComponent).join('/'),root);
        } catch (_) {}
    }
    function load(b,url,target,finish,retry) {
        var token=b._diffcutPixelToken={};
        function current(){return b._diffcutPixelToken===token && b._url===url;}
        function fallback(){
            if (!current()) return;
            stats.fallback++; b._diffcutPixelToken=null; retry();
        }
        Promise.resolve().then(function(){return fetch(target);}).then(function(r){
            var size=/^(\d+)x(\d+)$/.exec(r.headers.get('X-Diffcut-Size') || '');
            if (!r.ok || !size) throw new Error('RGBA unavailable');
            return r.arrayBuffer().then(function(bytes){
                var w=+size[1],h=+size[2];
                if (!w || !h || bytes.byteLength!==w*h*4 || bytes.byteLength>16*1024*1024) throw new Error('RGBA length');
                if (!current()) return;
                var source=document.createElement('canvas');
                source.width=w; source.height=h;
                source.getContext('2d').putImageData(new ImageData(new Uint8ClampedArray(bytes),w,h),0,0);
                return source;
            });
        }).then(function(source){
            if (!source || !current()) return;
            b._diffcutPixelToken=null;
            if (++stats.success===1) console.info('Diffcut '+U.RPGMAKER_NAME+' direct RGBA active');
            finish(source);
        },fallback);
    }
    if (mz) {
        var start=p._startLoading, destroy=p.destroy;
        if ([start,destroy,p._onLoad,p._createBaseTexture,p._callLoadListeners,U.hasEncryptedImages].some(function(f){return typeof f!=='function';})) return;
        p.destroy=function(){this._diffcutPixelToken=null;return destroy.apply(this,arguments);};
        p._startLoading=function(){
            var b=this,url=b._url;
            b._diffcutPixelToken=null;
            var target=!b._canvas && !b._baseTexture && !b._image && locate(url);
            if (!target) return start.apply(b,arguments);
            b._loadingState='loading';
            load(b,url,target,function(source){
                // Keep MZ's texture creation, smoothing and listener semantics.
                if (b._canvas || b._baseTexture || b._image || U.hasEncryptedImages()) {
                    stats.success--;stats.fallback++;start.call(b);return;
                }
                b._image=source;b._onLoad();
            },function(){start.call(b);});
        };
        return;
    }
    window.addEventListener('load',function(){
        var request=p._requestImage,decode=p.decode,clear=p._clearImgInstance,sources=new WeakSet();
        if ([request,decode,clear,p._createCanvas,p._createBaseTexture,p._callLoadListeners].some(function(f){return typeof f!=='function';})) return;
        p.decode=function(){
            if (this._diffcutPixelToken){this._decodeAfterRequest=true;return;}
            return decode.apply(this,arguments);
        };
        p._clearImgInstance=function(){
            this._diffcutPixelToken=null;
            if (!this._image || !sources.has(this._image)) return clear.apply(this,arguments);
            this._image=this._loadListener=this._errorListener=null;
        };
        p._requestImage=function(url){
            var b=this;
            b._diffcutPixelToken=null;
            var target=b._decodeAfterRequest && !b.__canvas && !b.__baseTexture && !b._image && locate(url);
            if (!target) return request.apply(b,arguments);
            b._url=url;b._loadingState='requesting';
            load(b,url,target,function(source){
                sources.add(source);b._image=source;b._loadingState='loaded';b._callLoadListeners();
            },function(){request.call(b,url);});
        };
    },{capture:true,once:true});
})();
