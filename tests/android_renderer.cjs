const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const source = name => fs.readFileSync(__dirname + '/../android/app/src/main/assets/' + name + '.js', 'utf8');

function run(mv, force, broken, missing) {
    const listeners = {};
    const gl = {
        NO_ERROR: 0, getError: () => 0, getParameter: () => 4096,
        getContextAttributes: () => ({stencil:true}), clearColor() {}, clear() {},
        readPixels(...args) { if (!broken) args.pop().set([255,0,255,255]); },
        isContextLost: () => false
    };
    const canvas = {style:{},width:640,height:480,getContext:() => gl};
    const Graphics = {
        _canvas: canvas, _rendererType:'auto', frameCount:10,
        _createRenderer() { this._renderer = missing ? null : {gl:this._rendererType==='canvas'?null:gl}; },
        _createPixiApp() { this._app = missing ? null : {renderer:{gl}}; }
    };
    const node = () => ({style:{setProperty(name,value,priority) {
        assert.equal(priority,'important'); this[name]=value;
    }}});
    const document = {
        documentElement:node(),body:mv?null:node(),
        createElement() { return canvas; }, getElementById() { return null; },
        addEventListener(name, callback) { listeners[name] = callback; }
    };
    const ctx = {Graphics, document, Date:{now:()=>100}, SceneManager:{_scene:new (class Scene_Boot {})()},
        addEventListener:document.addEventListener,
        removeEventListener(name) { delete listeners[name]; }};
    ctx.window = ctx;
    vm.runInNewContext(source('renderer').replace('__MV__',mv).replace('__CANVAS__',force),ctx);
    if (!document.body) document.body=node();
    if (mv) Graphics._createRenderer(); else Graphics._createPixiApp();
    for(const element of [document.documentElement,document.body]) {
        assert.equal(element.style.overflow,element===document.body?undefined:"hidden");
        assert.equal(element.style.touchAction,undefined);
    }
    assert.equal(canvas.style.touchAction,'none');
    assert.equal(document.documentElement.style.overscrollBehavior,'none');
    for (const target of [document.body,document.documentElement,canvas,node()]) {
        let blocked=false;
        listeners.touchmove({target,cancelable:true,preventDefault(){blocked=true;}});
        assert.equal(blocked,target===document.body || target===document.documentElement || target===canvas);
    }
    assert.equal(canvas.getContext('webgl'),gl);
    return {Graphics, ctx, listeners, state:ctx.DiffcutRenderState};
}

for (const mv of [true,false]) {
    const {Graphics, ctx, listeners, state} = run(mv,false,false,false);
    assert.equal(state()[0],'loading');
    assert.equal(state()[3],4096);
    listeners.webglcontextlost({target:{}});
    assert.equal(state()[0],'loading');
    let prevented=false;
    listeners.webglcontextlost({target:Graphics._canvas,cancelable:true,preventDefault(){prevented=true;}});
    assert.ok(prevented);
    assert.equal(state()[0],'recovering');
    assert.equal(ctx.DiffcutRenderInfo().losses,1);
    ctx.Date.now=()=>4101;
    assert.equal(state()[0],'gpu');
    listeners.webglcontextrestored({target:Graphics._canvas});
    assert.equal(ctx.DiffcutRenderInfo().restores,1);
    assert.equal(ctx.DiffcutRenderInfo().max,4096);
    ctx.SceneManager._scene = new (class Scene_Title {})();
    assert.equal(state()[0],'drawing');
    assert.equal(state()[5],true);
    ctx.SceneManager._scene = null;
    assert.equal(state()[0],'loading');
    assert.equal(state()[5],true);
    ctx.SceneManager._scene = {isStarted:() => false};
    assert.equal(state()[0],'loading');
    assert.equal(run(mv,false,false,true).state()[0],'gpu');
}
{
    const {ctx, listeners, state, Graphics} = run(true,false,false,false);
    ctx.document.getElementById = id => id === 'ErrorPrinter' ? {textContent:'Loading Error'} : null;
    assert.equal(state()[0],'error');
    assert.equal(state()[6],'resource');
    ctx.document.getElementById = () => null;
    listeners.error({target:{tagName:'IMG'}});
    assert.equal(state()[6],'');
    ctx.SceneManager._scene = new (class Scene_Title {})();
    assert.equal(state()[0],'drawing');
    vm.runInContext("addEventListener('test', function(){return window})",ctx);
    listeners.error({target:listeners.test(), filename:'https://local/js/plugins/example.js'});
    Graphics.frameCount++;
    assert.equal(state()[6],'plugin');
    assert.equal(listeners.error,undefined);
}
{
    const {listeners, state, Graphics} = run(false,false,false,false);
    listeners.error({target:{tagName:'SCRIPT'}});
    assert.equal(state()[6],'resource');
    Graphics._errorPrinter = {textContent:'Failed to load WebGL_support.js'};
    assert.equal(state()[0],'error');
}
assert.equal(run(true,false,true,false).Graphics._rendererType,'canvas');
assert.equal(run(true,true,false,false).Graphics._rendererType,'canvas');
assert.equal(run(false,true,false,false).Graphics._rendererType,'auto');
assert.equal(run(false,false,true,false).state()[0],'gpu');

(async () => {
    let map = false;
    const ctx = {
        DataManager: {
            _databaseFiles:[{name:'$dataSystem',src:'System.json'}],
            loadDataFile() { map = true; }, onLoad(data) { this.loaded = data; }
        },
        fetch:async url => ({ok:url==='data/System.json',json:async () => ({id:1})}),
        SceneManager:{goto() { throw Error('Premature scene change'); }}
    };
    ctx.window = ctx;
    vm.runInNewContext(source('mv-database'),ctx);
    ctx.DataManager.loadDataFile('$dataSystem','System.json');
    ctx.DataManager.loadDataFile('$dataMap','Map001.json');
    await new Promise(resolve => setImmediate(resolve));
    assert.equal(ctx.DataManager.loaded.id,1);
    assert.equal(ctx.DataManager._errorUrl,undefined);
    assert.ok(map);
    console.log('Android renderer and MV database OK');
})()
// Android decoder counters can remain unchanged across several presented frames.
// Exercise the actual PIXI interception point, not only Graphics.frameCount.
for (const protocol of ['https:', 'http:']) {
    let now=100, pending, uploads=0, native=0;
    class Video {
        constructor() { Object.assign(this,{readyState:4,videoWidth:1440,videoHeight:900,currentTime:0,currentSrc:'blob:local'}); }
        requestVideoFrameCallback(fn) { assert(!pending); pending=fn; }
        getVideoPlaybackQuality() { return {totalVideoFrames:5}; }
    }
    const gl={RGBA:6408,UNSIGNED_BYTE:5121,pixelStorei(){},texImage2D(t,l,f,fmt,type,src){assert(src instanceof Video);uploads++;}};
    class GLTexture {
        constructor() { Object.assign(this,{gl,format:gl.RGBA,type:gl.UNSIGNED_BYTE,texture:{}}); }
        bind() {}
        upload() { native++; }
    }
    const ctx={Graphics:{}, HTMLVideoElement:Video, performance:{now:()=>now}, location:{protocol},
        PIXI:{glCore:{GLTexture}},document:{addEventListener(){},getElementById(){}},addEventListener(){},
        console:{log(){}}};ctx.window=ctx;
    vm.runInNewContext(source('renderer').replace('__MV__','true').replace('__CANVAS__','true'),ctx);
    const video=new Video(), t=new GLTexture(), count=()=>uploads+native;
    t.upload(video);t.upload(video);assert.equal(count(),1);
    for(let i=1;i<=92;i++) {
        now+=1000/30;video.currentTime=i/30;
        const present=pending;pending=null;present();
        t.upload(video); t.upload(video); t.upload(video);
        assert.equal(count(),i+1);
    }
    assert.equal(protocol==='https:'?uploads:native,93);
    const sample=ctx.DiffcutRenderInfo().video;assert(Math.abs(Number(sample.rate)-30)<1);
    t.texture={}; t.upload(video);assert.equal(count(),94);
    video.currentSrc='blob:new'; t.upload(video);assert.equal(count(),95);
    video.paused=true;t.upload(video);video.paused=false;t.upload(video);assert.equal(count(),97);
    video.seeking=true;t.upload(video);video.seeking=false;t.upload(video);assert.equal(count(),99);
    now+=500;video.currentTime+=0.5;t.upload(video);t.upload(video);assert.equal(count(),100);
    video.currentTime+=0.05;t.upload(video);assert.equal(count(),101);
    now+=6000;assert.equal(ctx.DiffcutRenderInfo().video,null);
    t.upload({});assert.equal(count(),102);
}
{
    const starts=[],scheduled=[];
    class Bitmap {
        initialize() {}
        decode() { if(!this.sent) throw Error('decode before request'); }
        _requestImage(url) { this.sent=true; starts.push(url); }
        static load(url) {const b=new Bitmap();b._requestImage(url);return b;}
    }
    const dm={loadDataFile(){},onLoad(){},setupNewGame(){
        for(let i=0;i<122;i++)Bitmap.load('img/Menu__layer/'+i+'.png').decode();
        assert.equal(starts.length,1,'synchronous save index must run before the burst');
        return 7;
    }};
    const ctx={Bitmap,DataManager:dm,Decrypter:{},setTimeout:fn=>scheduled.push(fn),console};ctx.window=ctx;
    vm.runInNewContext(source('mv-database'),ctx);
    const early=Bitmap.load('img/system/test.png');early.decode();assert.equal(starts.length,0);
    dm.onLoad(ctx.$dataSystem={});early.decode();assert.equal(starts.length,1);
    assert.equal(dm.setupNewGame(),7);assert.equal(scheduled.length,1);assert.equal(starts.length,1);
    scheduled.shift()();assert.equal(starts.length,123);assert.equal(new Set(starts).size,123);
    Bitmap.load('img/pictures/live.png'); assert.equal(starts.length,124);
}

// Display cutout compensation is native. The CSS correction must use viewport
// geometry, not device-specific pixel constants, and must not drift on resize.
for(const mv of [true,false]) {
    const {ctx,Graphics,listeners}=run(mv,false,false,false);
    const style=()=>({position:'absolute',margin:'auto',left:'0px',top:'0px',right:'0px',bottom:'0px'});
    Object.assign(ctx.document.documentElement,{clientWidth:980,clientHeight:463});
    ctx.visualViewport={width:1066,height:504};
    const video={style:style()};
    if(mv)Graphics._video=video;else ctx.Video={_element:video};
    Graphics._canvas.style=style();
    Graphics._upperCanvas={style:{...style(),left:'50px'}};
    let tick;ctx.requestAnimationFrame=f=>{tick=f;};
    for(const delta of [86,86,0]) {
        ctx.visualViewport.width=980+delta;ctx.visualViewport.height=463+(delta?41:0);
        listeners.resize();tick();
        for(const el of [Graphics._canvas,video]){
            assert.equal(el.style.left,delta+'px');
            assert.equal(el.style.top,delta?'41px':'0px');
            assert.equal(el.style.touchAction,'none');
        }
        assert.equal(Graphics._upperCanvas.style.left,'50px');
    }
    let blocked=false;listeners.touchmove({target:video,cancelable:true,preventDefault(){blocked=true;}});
    assert.ok(blocked);
}
