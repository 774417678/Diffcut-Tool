/* CGT image delta payload v1, indexes v1 (sidecar) and v2 (original path). Inject synchronously before the MV/MZ core scripts. */
(function () {
'use strict';
var fs = require('fs'), path = require('path'), zlib = require('zlib');
var crypto = require('crypto'), B = require('buffer').Buffer;
var header = B.from('5250474d560000000003010000000000', 'hex');
var MAX = 64 * 1024 * 1024; // Single-image and worker limits are independent of the LRU.
var CACHE_LIMIT = 256 * 1024 * 1024;
// Never feed a reconstructed file back into the delta decoder, even after a page reload.
var rawKey=Symbol.for('cgt.rawFiles.v2');
// Android MTool exposes a NodeWeb fs proxy, not a mutable Node fs object.
// Its property bridge rejects Symbols. Only consider a local, profiled game.
function nodeWebRoot(){
    if(typeof window==='undefined' || !window.location || process.platform!=='linux' ||
       !/^https?:$/.test(window.location.protocol) || !/^(127\.0\.0\.1|localhost|\[::1\])$/.test(window.location.hostname))return;
    var cwd=process.cwd();
    for(var dir of [cwd,path.join(cwd,'www')]){
        if(fs.existsSync(path.join(dir,'js/cgt-mtool-host.json')) &&
           fs.existsSync(path.join(dir,'index.html')))return dir;
    }
}
var mobileRoot=nodeWebRoot();
var raw=(!mobileRoot && fs[rawKey]) || {sync:fs.readFileSync,async:fs.readFile,promise:fs.promises && fs.promises.readFile};
function check(ok, reason) { if (!ok) throw new Error('CGT: ' + reason); }
function hash(data,codec) {
    if(codec && typeof codec.sha256==='function') {
        try {
            var digest=codec.sha256(data);
            if(B.isBuffer(digest) && digest.length===32)return digest;
        } catch(e) { /* Legacy hosts can still verify with Node. */ }
    }
    return crypto.createHash('sha256').update(data).digest();
}
// Only private, immutable buffers returned by unpackBase are eligible.
// Public decode() inputs are caller-owned; never memoize their digest.
var verifiedBases = new WeakMap();
function dimensions(w,h) {
    check(Number.isInteger(w) && Number.isInteger(h) && w>0 && h>0 && w<=65536 && h<=65536 && w*h*4<=MAX, 'invalid dimensions');
}
function clock() { var t=process.hrtime();return t[0]*1000+t[1]/1000000; }
function timer(profile) {
    return profile ? function(name,start){var now=clock();if(start!==undefined)profile[name]=(profile[name]||0)+now-start;return now;} : function(){};
}
function decode(base,p,w,h,mark){return decodeWithCodec(base,p,w,h,mark,null);}
function decodeWithCodec(base, p, w, h, mark, codec) {
    mark=mark || timer(null);var start=mark();
    dimensions(w,h);
    var size=w*h*4, columns=Math.ceil(w/32), tiles=columns*Math.ceil(h/32);
    check(base.length===size && p.length>=108 && p.length<=MAX+MAX/32+1048576+108, 'invalid lengths');
    check(p.toString('latin1',0,8)==='CGTDELTA' && p[8]===1 && p.readUInt16LE(10)===32, 'invalid header');
    function len(i) { check(!p.readUInt32LE(i+4),'oversized length'); return p.readUInt32LE(i); }
    var mode=p[9], body=len(28), packed=len(36);
    check(p.readUInt32LE(12)===w && p.readUInt32LE(16)===h && len(20)===size && packed===p.length-108,'size mismatch');
    check((verifiedBases.get(base) || hash(base,codec)).equals(p.slice(44,76)), 'wrong base SHA-256');start=mark('verify',start);
    if (mode===2) {
        check(!body && !packed && p.slice(44,76).equals(p.slice(76,108)), 'invalid identical image');
        return B.from(base);
    }
    var masks=Math.ceil(size/32);
    check(packed && ((mode===3 && body>masks && body<=size+masks && !((body-masks)%4)) || (mode===0 && body===size) || (mode===1 && body>4 && body<=size+4*tiles+4)), 'bad mode/body');
    var stream=zlib.inflateSync(p.slice(108), {maxOutputLength:body,info:true});
    var raw=stream.engine ? stream.buffer : stream;
    check(raw.length===body && (!stream.engine || stream.engine.bytesWritten===undefined || stream.engine.bytesWritten===packed), 'invalid compressed stream');
    start=mark('inflate',start);
    var result=B.from(base), i, cursor=0;
    if (mode===0) {
        for (i=0;i<size;i++) result[i]^=raw[i];
    } else if (mode===3) {
        var length=(body-masks)/4, a=masks+length, b=a+length, c=b+length;
        // Skip zero bytes, then consume set bits in ascending pixel order.
        for (i=0;i<masks;i++) {
            for(var bits=raw[i];bits;bits&=bits-1) {
                var pos=i*32+4*(31-Math.clz32(bits & -bits));
                if(pos>=size || cursor>=length)throw new Error('CGT: invalid planar mask');
                result[pos]=raw[masks+cursor];result[pos+1]=raw[a+cursor];
                result[pos+2]=raw[b+cursor];result[pos+3]=raw[c+cursor];cursor++;
            }
        }
        check(cursor===length,'invalid planar count');
    } else {
        var count=raw.readUInt32LE(0), prev=-1;
        check(count>0 && count<=tiles,'invalid tile count');cursor=4;
        for (i=0;i<count;i++) {
            var id=raw.readUInt32LE(cursor);cursor+=4;
            check(id>prev && id<tiles,'invalid tile index');prev=id;
            var x=(id%columns)*32, y=Math.floor(id/columns)*32;
            var width=Math.min(32,w-x)*4, end=Math.min(h,y+32), changed=0;
            check(cursor+width*(end-y)<=body,'short tile');
            for (;y<end;y++) {
                var offset=4*(y*w+x);
                for (var j=0;j<width;j++) { var v=raw[cursor++];changed|=v;result[offset+j]^=v; }
            }
            check(changed,'empty tile');
        }
        check(cursor===body,'extra tile data');
    }
    start=mark('xor',start);
    check(hash(result,codec).equals(p.slice(76,108)), 'wrong target SHA-256');mark('verify',start);
    return result;
}
function readFile(file) {
    return new Promise(function(resolve,reject){raw.async.call(fs,file,function(e,b){if(e)reject(e);else resolve(b);});});
}
function json(file) { return JSON.parse(raw.sync.call(fs,file,'utf8').replace(/^\uFEFF/,'')); }
function encrypted(name) {return /\.(rpgmvp|png_)$/i.test(name);}
function baseId(r){return 'b:'+r.width+'x'+r.height+':'+r.base;}
function nativeCodec(root){
    if(process.env.DCTOOL_PNG_NATIVE==='0')return null; // Reproducible comparison with the old path.
    var home=process.env.DCTOOL_PNG_HOME;
    root=home && path.isAbsolute(home)?home:root;
    for(var dir of [root,path.join(root,'cgt-png')]){
        try {var addon=require(path.join(dir,process.arch==='ia32'?'cgt-png-ia32.node':'cgt-png-native.node'));if(typeof addon.decode==='function' && typeof addon.encode==='function')return addon;}catch(e){}
    }
    return null;
}
function unpackBase(PNG,r,b,codec,expected,counts){
    if(b.slice(0,16).equals(header)) b=B.concat([B.from('89504e470d0a1a0a0000000d49484452','hex'),b.slice(32)]);
    check(b.length>=33 && b.readUInt32BE(16)===r.width && b.readUInt32BE(20)===r.height,'base dimensions');
    var pos=8;while(pos+12<=b.length){var n=b.readUInt32BE(pos),tag=b.toString('ascii',pos+4,pos+8);pos+=12+n;if(tag==='IEND'){b=b.slice(0,pos);break;}}
    if(codec && expected){
        try {
            var native=codec.decode(b,r.width,r.height);
            var digest=B.isBuffer(native) && native.length===r.width*r.height*4 && hash(native,codec);
            if(digest && digest.equals(expected)){
                verifiedBases.set(native,digest);
                counts.nativeDecode++;return native;
            }
        } catch(e) {}
        counts.nativeFallback++;
    }
    var im=PNG.sync.read(b,mobileRoot?{diffcutPublicInflate:true}:undefined);check(im.width===r.width && im.height===r.height,'PNG size');
    verifiedBases.set(im.data,hash(im.data,codec));return im.data;
}
// Atlas files are ordinary RGBA PNGs. Bitmap consumers use browser decoding;
// byte consumers still receive a reconstructed PNG, with exact hidden RGB.
function expectedBase(r,delta){
    return r.atlas ? B.from(r.atlas.baseRaw,'hex') : delta.subarray(44,76);
}
function atlasCheck(r,data){
    var a=r.atlas,w=a.size[0],h=a.size[1],left=r.width*r.height;
    dimensions(w,h);
    check(Array.isArray(a.rects) && a.rects.length>0 && a.rects.length<=256,'atlas count');
    a.rects.forEach(function(t){
        check(Array.isArray(t)&&t.length===6&&t.every(function(n){return Number.isInteger(n)&&n>=0&&n<=65536;}),'atlas row');
        var x=t[0],y=t[1],dx=t[2],dy=t[3],u=t[4],v=t[5];
        left-=dx*dy;
        check(dx&&dy&&left>=0&&x+dx<=r.width&&y+dy<=r.height&&u+dx<=w&&v+dy<=h,'atlas bounds');
    });
    if(/^webp(-lossy)?$/.test(a.format||'')){
        check(data.length>=20 && data.length<=80*1024*1024 && data.toString('ascii',0,4)==='RIFF' &&
            data.toString('ascii',8,12)==='WEBP' && data.readUInt32LE(4)+8===data.length,'atlas WebP');
    }else check(data.length>=33 && data.length<=80*1024*1024 &&
        data.slice(0,8).equals(B.from('89504e470d0a1a0a','hex')) && data.readUInt32BE(16)===w &&
        data.readUInt32BE(20)===h && data[24]===8 && data[25]===6,'atlas dimensions');
    check(crypto.createHash('sha256').update(JSON.stringify(a.rects)).update(data).digest('hex')===a.signature,'atlas integrity');
}
function atlasRestore(PNG,r,base,data,codec){
    atlasCheck(r,data);
    var a=r.atlas, d, out=B.from(base);
    if(/^webp(-lossy)?$/.test(a.format||'')){
        check(codec && codec.decodeWebP,'missing WebP decoder');
        d={width:a.size[0],height:a.size[1],data:codec.decodeWebP(data,a.size[0],a.size[1])};
    }else d=PNG.sync.read(data,mobileRoot?{diffcutPublicInflate:true}:undefined);
    check(hash(base).toString('hex')===a.baseRaw && d.width===a.size[0] && d.height===a.size[1],'atlas base');
    a.rects.forEach(function(t){
        for(var j=0;j<t[3];j++){
            var offset=((t[5]+j)*d.width+t[4])*4;
            d.data.copy(out,((t[1]+j)*r.width+t[0])*4,offset,offset+t[2]*4);
        }
    });
    check(hash(out).toString('hex')===a.target,'atlas target');
    return out;
}
function browserImage(win,parts,w,h,type){
    return new Promise(function(resolve,reject){
        var image=new win.Image(), url=win.URL.createObjectURL(new win.Blob(parts,{type:type||'image/png'}));
        function end(ok){
            image.onload=image.onerror=null;win.URL.revokeObjectURL(url);
            if(ok && (!w || (image.naturalWidth===w && image.naturalHeight===h)))resolve(image);
            else reject(new Error('CGT: atlas browser decode'));
        }
        image.onload=function(){end(true);};image.onerror=function(){end(false);};
        image.src=url;
    });
}
// Runtime WebP compensation. No changes to stored image bytes.
var alphaPipelines=new WeakMap();
function straightReader(win){
    var gl=win.document.createElement('canvas').getContext('webgl',{premultipliedAlpha:false,antialias:false});
    if(!gl)throw Error('No straight-alpha WebGL path');
    var tex=gl.createTexture(),fb=gl.createFramebuffer(),limit=gl.getParameter(gl.MAX_TEXTURE_SIZE);
    gl.bindTexture(gl.TEXTURE_2D,tex);
    gl.pixelStorei(gl.UNPACK_PREMULTIPLY_ALPHA_WEBGL,false);
    gl.pixelStorei(gl.UNPACK_COLORSPACE_CONVERSION_WEBGL,gl.NONE);
    gl.bindFramebuffer(gl.FRAMEBUFFER,fb);
    return function(image){
        var w=image.naturalWidth,h=image.naturalHeight;
        dimensions(w,h);
        if(w>limit||h>limit||gl.isContextLost())throw Error('WebGL cannot load this patch');
        gl.texImage2D(gl.TEXTURE_2D,0,gl.RGBA,gl.RGBA,gl.UNSIGNED_BYTE,image);
        gl.framebufferTexture2D(gl.FRAMEBUFFER,gl.COLOR_ATTACHMENT0,gl.TEXTURE_2D,tex,0);
        if(gl.checkFramebufferStatus(gl.FRAMEBUFFER)!==gl.FRAMEBUFFER_COMPLETE)throw Error('Invalid image framebuffer');
        var bytes=new Uint8Array(w*h*4);
        gl.readPixels(0,0,w,h,gl.RGBA,gl.UNSIGNED_BYTE,bytes);
        if(gl.getError()!==gl.NO_ERROR||gl.isContextLost())throw Error('Straight RGBA unavailable');
        return {straight:new win.ImageData(new Uint8ClampedArray(bytes.buffer),w,h)};
    };
}
function alphaBlit(ctx,patch,t){
    if(patch.straight){
        // putImageData takes straight alpha; Canvas does the PNG-style multiply once.
        ctx.putImageData(patch.straight,t[0]-t[4],t[1]-t[5],t[4],t[5],t[2],t[3]);
    }else{
        ctx.clearRect(t[0],t[1],t[2],t[3]);
        ctx.drawImage(patch,t[4],t[5],t[2],t[3],t[0],t[1],t[2],t[3]);
    }
}
async function chooseAlpha(win){
    // 66-byte lossless WebP: x=gray and y=alpha. Verify every combination on black.
    var grid=B.from('UklGRjoAAABXRUJQVlA4TC4AAAAv/8A/EM1VIKL/ATJpm86/+J2JmIDsvC//+c9//vOf//znP//5z3/+85///Ncw','base64');
    async function bitmap(data,w,h){
        var im=await win.createImageBitmap(new win.Blob([data],{type:'image/webp'}),
            {premultiplyAlpha:'none',colorSpaceConversion:'none'});
        try{dimensions(im.width,im.height);if(w && (im.width!==w||im.height!==h))throw Error('Bitmap dimensions');}
        catch(e){im.close();throw e;}
        return im;
    }
    async function correct(fn){
        var p=await fn(grid,256,256),c=win.document.createElement('canvas');
        c.width=c.height=256;
        var ctx=c.getContext('2d');ctx.fillRect(0,0,256,256);
        if(p.straight){
            var tmp=win.document.createElement('canvas');tmp.width=tmp.height=256;
            tmp.getContext('2d').putImageData(p.straight,0,0);ctx.drawImage(tmp,0,0);
        }else{ctx.drawImage(p,0,0);p.close();}
        var a=ctx.getImageData(0,0,256,256).data;
        for(var i=0;i<65536;i++)if(a[4*i]!==Math.floor(((i&255)*(i>>>8)+127)/255))return false;
        return true;
    }
    try{if(await correct(bitmap))return {name:'bitmap',decode:bitmap};}catch(e){}
    var read=straightReader(win);
    async function transfer(data,w,h){return read(await browserImage(win,[data],w,h,'image/webp'));}
    if(!await correct(transfer))throw Error('Incompatible Canvas premultiplication');
    return {name:'readback',decode:transfer};
}
async function exactWebP(win,data,w,h,stats){
    if(!alphaPipelines.has(win))alphaPipelines.set(win,chooseAlpha(win));
    var route=await alphaPipelines.get(win), patch=await route.decode(data,w,h);
    stats.webpRoute=route.name;
    return patch;
}


function canCompensateWebP(data){
    return data.length>=20 && data.length<=80*1024*1024 && data.toString('ascii',0,4)==='RIFF' &&
        data.toString('ascii',8,12)==='WEBP' && data.readUInt32LE(4)+8===data.length &&
        (data.toString('ascii',12,16)!=='VP8X' || (data.length>=30 && !(data[20]&0x22)));
}
function looseWebP(win,web,stats,compensate){
    var names=new Map(), containers=false;
    if(compensate){
        try {
            var meta=json(path.join(web,'js/cgt-webp.json'));
            if(meta.version===1 && Array.isArray(meta.files))meta.files.forEach(function(n){
                if(typeof n==='string' && /^img\/.+\.(?:png|rpgmvp)$/i.test(n) && !/[\\:\x00]/.test(n) &&
                    !n.split('/').some(function(p){return !p || /[ .]$/.test(p);})){
                    names.set(n.toLowerCase(),n);
                    if(/\.rpgmvp$/i.test(n))containers=true;
                }
            });
        } catch(e) { /* Copies with only atlases do not need a loose image list. */ }
    }
    async function render(data){
        var patch=await exactWebP(win,data,0,0,stats);
        try {
            var c=win.document.createElement('canvas');
            c.width=patch.straight?patch.straight.width:patch.width;
            c.height=patch.straight?patch.straight.height:patch.height;
            alphaBlit(c.getContext('2d'),patch,[0,0,c.width,c.height,0,0]);
            return c;
        } finally {if(patch.close)patch.close();}
    }
    return {has:names.size>0,containers:containers,find:function(n){return names.get(n.toLowerCase());},
        read:async function(name){
            var data=await readFile(path.join(web,name));
            if(!canCompensateWebP(data))throw Error('Unsupported WebP format');
            return render(data);
        },
        // MV owns container I/O, loading, and URL lifetime. Only use the browser image
        // that MV has already loaded; never read the container as a raw WebP file.
        fromImage:async function(image){
            var response=await win.fetch(image.src);
            if(!response.ok)throw Error('Unavailable MV image');
            if(Number(response.headers.get('Content-Length'))>80*1024*1024)return null;
            var data=B.from(await response.arrayBuffer());
            if(!canCompensateWebP(data))return null;
            return render(data);
        }};
}

function canvasImage(win,r,base,patch){
    var canvas=win.document.createElement('canvas');
    canvas.width=r.width;canvas.height=r.height;
    var ctx=canvas.getContext('2d');
    ctx.drawImage(base,0,0);ctx.imageSmoothingEnabled=false;
    try {r.atlas.rects.forEach(function(t){alphaBlit(ctx,patch,t);});}
    finally {if(patch.close)patch.close();}
    return canvas;
}


function render(PNG,r,base,delta,mark,codec,counts,pixelsOnly){
    var pixels=r.atlas?atlasRestore(PNG,r,base,delta,codec):decodeWithCodec(base,delta,r.width,r.height,mark,codec), start=mark(), png;
    if(pixelsOnly)return pixels;
    if(codec){
        try {png=codec.encode(pixels,r.width,r.height);if(!B.isBuffer(png) || png.length<33)png=null;}catch(e){}
        if(png)counts.nativeEncode++;else counts.nativeFallback++;
    }
    if(!png)png=PNG.sync.write({width:r.width,height:r.height,data:pixels},{filterType:0,deflateLevel:1,deflateStrategy:0});
    mark('pngEncode',start);
    return r.color?B.concat([png.slice(0,33),B.from(r.color,'base64'),png.slice(33)]):png;
}
function timedRead(file,stage,mark){
    var start=mark();return readFile(file).then(function(b){mark(stage,start);return b;});
}
function workerMain(port,options){
    var PNG=require(options.pngFile).PNG, codec=nativeCodec(options.pngRoot), bases=new Map(), used=0;
    port.on('message',function(job){
        var r=job.record, counts={nativeDecode:0,nativeEncode:0,nativeFallback:0};
        var stages=options.profile?{}:null, mark=timer(stages), id=baseId(r), cached=bases.get(id);
        if(cached){bases.delete(id);bases.set(id,cached);}
        var delta=timedRead(path.join(options.web,r.name+options.suffix),'deltaRead',mark);
        var base=cached ? Promise.resolve(cached) : Promise.all([timedRead(path.join(options.web,r.base),'baseRead',mark),delta]).then(function(pair){
            var start=mark(), b=unpackBase(PNG,r,pair[0],codec,expectedBase(r,pair[1]),counts);mark('basePng',start);
            if(b.length<=options.budget){
                while(used+b.length>options.budget){var oldest=bases.keys().next().value;used-=bases.get(oldest).length;bases.delete(oldest);}
                bases.set(id,b);used+=b.length;
            }
            return b;
        });
        Promise.all([base,delta]).then(function(pair){
            var png=render(PNG,r,pair[0],pair[1],mark,codec,counts,job.pixels);
            // Transfer a dedicated buffer, not a view into a Node Buffer pool.
            var out=new Uint8Array(png.length);out.set(png);
            port.postMessage({png:out.buffer,stages:stages,baseHit:!!cached,counts:counts},[out.buffer]);
        }).catch(function(e){port.postMessage({error:e.message,code:e.code});});
    });
}
var workerThreads;
try { workerThreads=require('worker_threads'); } catch(e) {} // Older NW.js: keep the original bridge.
function workerPool(file,options,stats,workers){
    var limit=workers;
    if(!workerThreads || !workerThreads.Worker || !file || !limit)return null;
    var lanes=[], queue=[], disabled=false, idle;
    options.budget=Math.floor(MAX/limit);
    function unavailable(){var e=new Error('CGT: worker unavailable');e.workerUnavailable=true;return e;}
    function stop(){
        clearTimeout(idle);
        var old=lanes;lanes=[];stats.workers=0;
        old.forEach(function(l){l.closed=true;if(l.job)l.job.reject(unavailable());l.worker.terminate();});
    }
    function close(){disabled=true;stop();while(queue.length)queue.shift().reject(unavailable());}
    function spawn(){
        var w=new workerThreads.Worker(file,{workerData:options}), l={worker:w,job:null,last:null,closed:false};
        function failed(){if(!l.closed)close();}
        w.on('error',failed);w.on('messageerror',failed);w.on('exit',failed);
        w.on('message',function(m){
            if(l.closed || !l.job)return;
            var job=l.job;l.job=null;w.unref();
            if(m.error){var e=new Error(m.error);if(m.code)e.code=m.code;job.reject(e);}
            else job.resolve(m);
            pump();
        });
        lanes.push(l);stats.workers=lanes.length;stats.peakWorkers=Math.max(stats.peakWorkers,lanes.length);return l;
    }
    function pump(){
        if(disabled)return;
        clearTimeout(idle);
        while(queue.length){
            var job=queue[0], id=baseId(job.record);
            var lane=lanes.find(function(l){return l.last===id;});
            if(lane && lane.job){
                // Prefer shared bases, but allow unrelated queued jobs to use other lanes.
                var i=queue.findIndex(function(j){return !lanes.some(function(l){return l.job && l.last===baseId(j.record);});});
                if(i<0)return;
                job=queue[i];id=baseId(job.record);lane=lanes.find(function(l){return !l.job && l.last===id;});
            }
            lane=lane || lanes.find(function(l){return !l.job;});
            if(!lane && lanes.length>=limit)return;
            try {
                lane=lane || spawn();queue.splice(queue.indexOf(job),1);
                lane.last=id;lane.job=job;lane.worker.ref();lane.worker.postMessage({record:job.record,pixels:job.pixels});
            } catch(e){close();return;}
        }
        if(!lanes.some(function(l){return l.job;})){
            idle=setTimeout(stop,30000);if(idle.unref)idle.unref();
        }
    }
    return {close:close,run:function(record,pixels){return new Promise(function(resolve,reject){
        if(disabled)return reject(unavailable());
        queue.push({record:record,pixels:pixels,resolve:resolve,reject:reject});pump();
    });}};
}
// A standalone export carries only bounded playback options. Never mutate the
// NW.js process environment or load a module path from this file.
function launchOptions(web) {
    var env=process.env, workers=env.DCTOOL_DELTA_WORKERS;
    var defaults={workers:/^[0-4]$/.test(workers || '')?Number(workers):2,
        reuse:env.DCTOOL_DELTA_REUSE!=='0',direct:env.DCTOOL_DELTA_DIRECT==='1',compensate:env.DCTOOL_WEBP_COMPENSATION==='1'};
    if(workers!==undefined || env.DIFFCUT_RPG_HOME || env.DIFFCUT_NW_ROOT ||
       env.DCTOOL_DELTA_REUSE!==undefined || env.DCTOOL_DELTA_DIRECT!==undefined || env.DCTOOL_WEBP_COMPENSATION!==undefined)return defaults;
    var file=path.join(web,'js/cgt-mtool-host.json');
    if(!fs.existsSync(file))return defaults;
    check(fs.statSync(file).size<=512,'invalid MTool profile');
    var cfg=json(file);
    check(cfg && cfg.schema===1 && cfg.tool==='Diffcut Tool' && typeof cfg.direct==='boolean' &&
        (cfg.reuse===undefined || typeof cfg.reuse==='boolean') && typeof cfg.compensate==='boolean' && Number.isInteger(cfg.workers) && cfg.workers>=0 && cfg.workers<=4,
        'invalid MTool options');
    return {reuse:cfg.reuse!==false,direct:cfg.direct,workers:cfg.workers,compensate:cfg.compensate,mtool:true};
}
// NodeWeb: no Node RPC inside the pixel loop. One Web Worker owns its LRU;
// only compressed files enter it, and a validated transferable buffer comes out.
function mobileDecodeWorker(){
    'use strict';
    const MAX=64*1024*1024, bases=new Map(), verifiedBases=new WeakMap();let used=0;
    function check(ok,msg){if(!ok)throw Error(msg)}
    function dimensions(w,h){check(Number.isInteger(w)&&Number.isInteger(h)&&w>0&&h>0&&w<=65536&&h<=65536&&w*h*4<=MAX,'dimensions')}
    const hash=async b=>new Uint8Array(await self.crypto.subtle.digest('SHA-256',b));
    const same=(a,b)=>a.length===b.length&&a.every((v,i)=>v===b[i]);
    const table=Uint32Array.from({length:256},(_,x)=>{for(let j=0;j<8;j++)x=(x>>>1)^((x&1)?0xedb88320:0);return x});
    function crc(b,i,end){let c=0xffffffff;for(;i<end;i++)c=(c>>>8)^table[(c^b[i])&255];return (~c)>>>0}
    async function inflate(parts,n){
        check(n>0&&n<=MAX+MAX/32+65536,'inflate limit');
        const stream=new Blob(parts).stream().pipeThrough(new DecompressionStream('deflate')).getReader();
        const buf=new Uint8Array(n);let i=0;
        try{for(;;){const {value,done}=await stream.read();if(done)break;check(i+value.length<=n,'inflate size');buf.set(value,i);i+=value.length}}
        catch(e){stream.cancel().catch(()=>{});throw e}
        check(i===n,'short inflate');return buf;
    }
    async function basePNG(b,w,h){
        dimensions(w,h);
        if(same(b.subarray(0,16),new Uint8Array([82,80,71,77,86,0,0,0,0,3,1,0,0,0,0,0]))){b=b.subarray(16);b.set([137,80,78,71,13,10,26,10,0,0,0,13,73,72,68,82])}
        const dv=new DataView(b.buffer,b.byteOffset,b.byteLength),u=i=>dv.getUint32(i);
        check(u(0)===0x89504e47&&u(4)===0x0d0a1a0a&&u(8)===13&&u(12)===0x49484452&&u(16)===w&&u(20)===h,'PNG header');
        check(b[24]===8&&[2,6].includes(b[25])&&!b[26]&&!b[27]&&!b[28],'PNG variant');
        const stride=b[25]===6?4:3,row=w*stride,parts=[];let end=false;
        for(let i=8;i+12<=b.length;){const n=u(i),tag=u(i+4);check(i+12+n<=b.length&&crc(b,i+4,i+8+n)===u(i+8+n),'PNG CRC');
            if(tag===0x49444154)parts.push(b.subarray(i+8,i+8+n));
            if(tag===0x49454e44){end=true;break}check(tag!==0x74524e53,'PNG tRNS');i+=n+12;
        }
        check(end&&parts.length,'PNG chunks');const data=await inflate(parts,(row+1)*h),out=new Uint8Array(w*h*4);
        for(let y=0,p=0;y<h;y++){
            const filter=data[p++];check(filter<=4,'PNG filter');
            if(filter)for(let x=0;x<row;x++){
                const j=p+x,a=x>=stride?data[j-stride]:0,b=y?data[j-row-1]:0,c=y&&x>=stride?data[j-row-1-stride]:0;
                if(filter===1)data[j]+=a;else if(filter===2)data[j]+=b;else if(filter===3)data[j]+=(a+b)>>>1;
                else{const pa=Math.abs(b-c),pb=Math.abs(a-c),pc=Math.abs(a+b-c-c);data[j]+=pa<=pb&&pa<=pc?a:pb<=pc?b:c}
            }
            if(stride===4)out.set(data.subarray(p,p+row),y*row);
            else for(let x=p,j=y*w*4;x<p+row;x+=3){out[j++]=data[x];out[j++]=data[x+1];out[j++]=data[x+2];out[j++]=255}
            p+=row;
        }
        verifiedBases.set(out,await hash(out));return out;
    }
    // The bounded tile/planar loop is generated from the shipping bridge.
    async function restore(base,p,w,h){
    const view=new DataView(p.buffer,p.byteOffset,p.byteLength),u=i=>view.getUint32(i,true);
    dimensions(w,h);
    var size=w*h*4, columns=Math.ceil(w/32), tiles=columns*Math.ceil(h/32);
    check(base.length===size && p.length>=108 && p.length<=MAX+MAX/32+1048576+108, 'invalid lengths');
    check(String.fromCharCode(...p.subarray(0,8))==='CGTDELTA' && p[8]===1 && view.getUint16(10,true)===32, 'invalid header');
    function len(i) { check(!u(i+4),'oversized length'); return u(i); }
    var mode=p[9], body=len(28), packed=len(36);
    check(u(12)===w && u(16)===h && len(20)===size && packed===p.length-108,'size mismatch');
    check(same(verifiedBases.get(base),p.subarray(44,76)), 'wrong base SHA-256');
    if (mode===2) {
        check(!body && !packed && same(p.subarray(44,76),p.subarray(76,108)), 'invalid identical image');
        return base.slice();
    }
    var masks=Math.ceil(size/32);
    check(packed && ((mode===3 && body>masks && body<=size+masks && !((body-masks)%4)) || (mode===0 && body===size) || (mode===1 && body>4 && body<=size+4*tiles+4)), 'bad mode/body');
    const raw=await inflate([p.subarray(108)],body),rawView=new DataView(raw.buffer);
    var result=base.slice(), i, cursor=0;
    if (mode===0) {
        for (i=0;i<size;i++) result[i]^=raw[i];
    } else if (mode===3) {
        var length=(body-masks)/4, a=masks+length, b=a+length, c=b+length;
        // Skip zero bytes, then consume set bits in ascending pixel order.
        for (i=0;i<masks;i++) {
            for(var bits=raw[i];bits;bits&=bits-1) {
                var pos=i*32+4*(31-Math.clz32(bits & -bits));
                if(pos>=size || cursor>=length)throw new Error('CGT: invalid planar mask');
                result[pos]=raw[masks+cursor];result[pos+1]=raw[a+cursor];
                result[pos+2]=raw[b+cursor];result[pos+3]=raw[c+cursor];cursor++;
            }
        }
        check(cursor===length,'invalid planar count');
    } else {
        var count=rawView.getUint32(0,true), prev=-1;
        check(count>0 && count<=tiles,'invalid tile count');cursor=4;
        for (i=0;i<count;i++) {
            var id=rawView.getUint32(cursor,true);cursor+=4;
            check(id>prev && id<tiles,'invalid tile index');prev=id;
            var x=(id%columns)*32, y=Math.floor(id/columns)*32;
            var width=Math.min(32,w-x)*4, end=Math.min(h,y+32), changed=0;
            check(cursor+width*(end-y)<=body,'short tile');
            for (;y<end;y++) {
                var offset=4*(y*w+x);
                for (var j=0;j<width;j++) { var v=raw[cursor++];changed|=v;result[offset+j]^=v; }
            }
            check(changed,'empty tile');
        }
        check(cursor===body,'extra tile data');
    }
    
    check(same(await hash(result),p.subarray(76,108)), 'wrong target SHA-256');
    return result;
}

    // Raw-byte consumers need a PNG, including its original color chunks.
    // Deflate in the browser worker, not via the NodeWeb main-thread proxy.
    async function pngBytes(pixels,w,h,color){
        const row=w*4,scan=new Uint8Array((row+1)*h);
        for(let y=0;y<h;y++)scan.set(pixels.subarray(y*row,(y+1)*row),y*(row+1)+1);
        const stream=new Blob([scan]).stream().pipeThrough(new CompressionStream('deflate'));
        const z=new Uint8Array(await new Response(stream).arrayBuffer());
        const head=new Uint8Array(13),hv=new DataView(head.buffer);hv.setUint32(0,w);hv.setUint32(4,h);head[8]=8;head[9]=6;
        const extra=color?Uint8Array.from(atob(color),s=>s.charCodeAt(0)):new Uint8Array();
        const out=new Uint8Array(57+extra.length+z.length),v=new DataView(out.buffer);let i=8;
        out.set([137,80,78,71,13,10,26,10]);
        function chunk(type,data){v.setUint32(i,data.length);v.setUint32(i+4,type);out.set(data,i+8);v.setUint32(i+8+data.length,crc(out,i+4,i+8+data.length));i+=12+data.length}
        chunk(0x49484452,head);out.set(extra,i);i+=extra.length;chunk(0x49444154,z);chunk(0x49454e44,[]);
        check(i===out.length,'PNG size');return out;
    }

    self.onmessage=async function(e){
        try{
            const {key,w,h,base,delta}=e.data,stamp=performance.now();let b=bases.get(key);
            if(!b){check(base,'missing base');b=await basePNG(base,w,h);
                while(used+b.length>MAX&&bases.size){const k=bases.keys().next().value;used-=bases.get(k).length;bases.delete(k)}
                used+=b.length;
            }else bases.delete(key);
            bases.set(key,b);const middle=performance.now(),rgba=await restore(b,delta,w,h),decoded=performance.now();
            const pixels=e.data.encode?await pngBytes(rgba,w,h,e.data.color):rgba;
            self.postMessage({pixels,keys:[...bases.keys()],used,baseMs:middle-stamp,restoreMs:decoded-middle,encodeMs:performance.now()-decoded},[pixels.buffer]);
        }catch(err){self.postMessage({error:String(err.message).slice(0,100)})}
    };
}
function createMobileLane(win,web,stats,suffix){
    if(!win.Worker||!win.DecompressionStream||!win.crypto||!win.crypto.subtle)return null;
    let worker,closed=false,rejectActive,keys=new Set(),tail=Promise.resolve();
    function close(){closed=true;if(worker)worker.terminate();worker=null;keys.clear();stats.mobileWorkers=0;if(rejectActive)rejectActive(Error('worker closed'))}
    function start(){
        const url=win.URL.createObjectURL(new win.Blob(['('+mobileDecodeWorker.toString()+')()'],{type:'text/javascript'}));
        try{worker=new win.Worker(url);stats.mobileWorkers=1}finally{win.URL.revokeObjectURL(url)}
        worker.onerror=e=>{if(e.preventDefault)e.preventDefault();close()};worker.onmessageerror=close;
    }
    async function bytes(name){const b=await readFile(path.join(web,name));check(b.length<=80*1024*1024,'asset limit');return new Uint8Array(b.buffer,b.byteOffset,b.byteLength).slice()}
    async function run(r,encode){
        if(closed)throw Error('closed');if(!worker){try{start()}catch(e){close();throw e}}
        const key=baseId(r),hit=keys.has(key),startAt=win.performance.now();
        const [base,delta]=await Promise.all([hit?null:bytes(r.base),bytes(r.name+suffix)]);
        const t=win.performance.now();if(closed)throw Error('closed');
        const result=await new Promise((resolve,reject)=>{
            const timeout=win.setTimeout(close,12000);
            function finish(fn,x){win.clearTimeout(timeout);rejectActive=null;fn(x)}
            rejectActive=e=>finish(reject,e);worker.onmessage=e=>finish(resolve,e.data);
            try{worker.postMessage({key,w:r.width,h:r.height,base,delta,encode,color:encode?r.color:null},base?[base.buffer,delta.buffer]:[delta.buffer])}catch(e){finish(reject,e)}
        });
        if(result.error){keys.clear();throw Error(result.error)}
        keys=new Set(result.keys);stats.mobileBytes=result.used;
        stats.mobileReadMs=(stats.mobileReadMs||0)+t-startAt;
        stats.mobileBaseMs=(stats.mobileBaseMs||0)+result.baseMs;stats.mobileRestoreMs=(stats.mobileRestoreMs||0)+result.restoreMs;
        if(hit)stats.cacheHits++;else stats.baseReads++;stats.mobileDecoded=(stats.mobileDecoded||0)+1;
        if(encode){stats.mobileEncoded=(stats.mobileEncoded||0)+1;stats.mobileEncodeMs=(stats.mobileEncodeMs||0)+result.encodeMs;return B.from(result.pixels.buffer)}
        return result.pixels;
    }
    return {close,available:()=>!closed,read(r,encode){const p=tail.then(()=>run(r,encode));tail=p.catch(()=>{});return p}};
}

function create(web, pngRoot, workerFile, opts) {
    opts=opts || launchOptions(web);
    web=path.resolve(web);
    pngRoot=pngRoot || path.join(web,'js');
    var pngFile=path.join(pngRoot,'cgt-png/png.js');
    var PNG=require(pngFile).PNG, codec=mobileRoot?null:nativeCodec(pngRoot);
    var index=json(path.join(web,'js/cgt-index.json')), entries=new Map(), key;
    var hits=Object.create(null), errors=[], cache=new Map(), pending=new Map(), used=0;
    var stats={cacheLimit:CACHE_LIMIT,decoded:0,baseReads:0,cacheHits:0,bytes:0,workers:0,peakWorkers:0,workerFallbacks:0,nativeDecode:0,nativeEncode:0,nativeFallback:0};
    if(process.env.DCTOOL_DELTA_PROFILE==='1')stats.stageMs={};
    var mark=timer(stats.stageMs), pool;
    function validate(name) {
        check(typeof name==='string' && /^img\//i.test(name) && !/[\\:\x00]/.test(name) && !name.split('/').some(function(p){return !p || /[ .]$/.test(p);}), 'bad asset path');
    }
    check((index.version===1 || index.version===2) && Array.isArray(index.files),'bad index');
    var deltaSuffix=index.version===1 ? '.cgtd' : '';
    index.files.forEach(function(r){
        validate(r.name);validate(r.base);dimensions(r.width,r.height);
        var id=r.name.toLowerCase();check(!entries.has(id),'duplicate image');entries.set(id,r);
    });
    entries.forEach(function(r){check(!entries.has(r.base.toLowerCase()),'chained delta');});
    pool=workerPool(workerFile,{cgtDeltaWorker:1,web:web,pngFile:pngFile,pngRoot:pngRoot,suffix:deltaSuffix,profile:!!stats.stageMs},stats,opts.workers);
    function crypt(data) {
        if (!key) {
            var text=json(path.join(web,'data/System.json')).encryptionKey;
            check(typeof text==='string' && /^[a-f0-9]{32}$/i.test(text),'invalid image key');key=B.from(text,'hex');
        }
        check(data.length>=16,'invalid encrypted PNG');
        for(var i=0;i<16;i++)data[i]^=key[i];return data;
    }
    function remember(id,b) {
        if(cache.has(id)){used-=cache.get(id).length;cache.delete(id);}
        if(b.length<=CACHE_LIMIT){
            while(used+b.length>CACHE_LIMIT && cache.size){var k=cache.keys().next().value;used-=cache.get(k).length;cache.delete(k);}
            cache.set(id,b);used+=b.length;stats.bytes=used;
        }
    }
    function memo(id, loader) {
        if(cache.has(id)){
            var value=cache.get(id);cache.delete(id);cache.set(id,value);stats.cacheHits++;return Promise.resolve(value);
        }
        if(pending.has(id))return pending.get(id);
        var promise=Promise.resolve().then(loader).then(function(b){
            pending.delete(id);
            remember(id,b);
            return b;
        },function(e){pending.delete(id);throw e;});
        pending.set(id,promise);return promise;
    }
    function readBase(r,b,delta){var start=mark(), data=unpackBase(PNG,r,b,codec,expectedBase(r,delta),stats);mark('basePng',start);return data;}
    function loadBase(r,delta) {
        return memo(baseId(r),function(){
            stats.baseReads++;
            return Promise.all([timedRead(path.join(web,r.base),'baseRead',mark),delta]).then(function(b){return readBase(r,b[0],b[1]);});
        });
    }
    var queue=[],running=0;
    function pump(){
        while(running<2 && queue.length){running++;queue.shift()();}
    }
    function schedule(fn){
        return new Promise(function(resolve,reject){
            queue.push(function(){Promise.resolve().then(fn).then(resolve,reject).then(function(){running--;pump();});});pump();
        });
    }
    function renderLocal(r,base,delta,pixels){var png=render(PNG,r,base,delta,mark,codec,stats,pixels);stats.decoded++;return png;}
    function readLocal(r,pixels){
        return schedule(function(){
            var delta=timedRead(path.join(web,r.name+deltaSuffix),'deltaRead',mark);
            return Promise.all([loadBase(r,delta),delta]).then(function(pair){
                return renderLocal(r,pair[0],pair[1],pixels);
            });
        });
    }
    // Only whole-file calls may receive bytes with a wrapper. RGBA and bare PNG stay separate.
    function reusable(r){return opts.reuse!==false && r && !r.atlas && r.exactFile;}
    function readExact(r){
        return schedule(function(){
            return Promise.all([readFile(path.join(web,r.base)),readFile(path.join(web,r.name+deltaSuffix))])
                .then(function(pair){return exactFile(r,pair[0],pair[1]);});
        });
    }
    function exactFile(r,b,d) {
        var at=r.prefix?32:16;
        check(Array.isArray(r.exactFile) && r.exactFile.length===2 && d.length===108 &&
            d.toString('latin1',0,8)==='CGTDELTA' && d[8]===1 && d[9]===2 && d.readUInt16LE(10)===32 &&
            d.readUInt32LE(12)===r.width && d.readUInt32LE(16)===r.height && d.readUInt32LE(20)===r.width*r.height*4 &&
            d.slice(24,44).equals(B.alloc(20)) && d.slice(44,76).equals(d.slice(76,108)) &&
            (r.prefix ? b.slice(0,16).equals(header) && b.slice(0,32).toString('hex')===r.prefix :
                b.slice(0,16).toString('hex')==='89504e470d0a1a0a0000000d49484452') &&
            hash(d,codec).toString('hex')===r.exactFile[1] &&
            hash(b,codec).toString('hex')===r.exactFile[0] &&
            b.length>=at+17 && b.readUInt32BE(at)===r.width && b.readUInt32BE(at+4)===r.height,
            'identical PNG mismatch');
        stats.exactFiles=(stats.exactFiles||0)+1;
        return b;
    }
    var lane=mobileRoot && opts.mobileFast && createMobileLane(window,web,stats,deltaSuffix);
    function read(name,pixels) {
        var r=entries.get(String(name).toLowerCase());
        if(!r)return Promise.reject(new Error('CGT: unindexed image '+name));
        function work(){
            if(!pixels && !r.prefix && reusable(r))return readExact(r);
            if(lane && lane.available() && !r.atlas && (pixels || window.CompressionStream)){
                return lane.read(r,!pixels).then(function(data){stats.decoded++;return data;},function(e){
                    stats.mobileFallback=(stats.mobileFallback||0)+1;stats.mobileLastError=String(e.message).slice(0,100);
                    return readLocal(r,pixels);
                });
            }
            if(!pool)return readLocal(r,pixels);
            return pool.run(r,pixels).then(function(m){
                stats.decoded++;if(m.baseHit)stats.cacheHits++;else stats.baseReads++;
                if(m.stages)Object.keys(m.stages).forEach(function(k){stats.stageMs[k]=(stats.stageMs[k]||0)+m.stages[k];});
                Object.keys(m.counts).forEach(function(k){stats[k]+=m.counts[k];});
                return B.from(m.png);
            },function(e){
                if(!e.workerUnavailable)throw e;
                stats.workerFallbacks++;pool=null;return readLocal(r,pixels);
            });
        }
        // RGBA is consumed once by the renderer; do not keep a second decoded cache.
        return (pixels?work():memo('d:'+r.name,work)).then(function(b){hits[r.name]=(hits[r.name]||0)+1;return b;},function(e){
            if(errors.length>=100)errors.shift();errors.push(r.name+': '+e.message);throw e;
        });
    }
    function wrap(name,b){
        var r=entries.get(name.toLowerCase());
        if(typeof r.prefix==='string'){
            if(!r.prefix)return b;
            check(/^[a-f0-9]{64}$/i.test(r.prefix),'invalid wrapper');
            return B.concat([B.from(r.prefix,'hex'),b.slice(16)]);
        }
        // Legacy v1.1.0 indexes have no wrapper field.
        return encrypted(name)?B.concat([header,crypt(B.from(b))]):b;
    }
    function wire(name){
        var r=entries.get(name.toLowerCase());
        if(!reusable(r) || !r.prefix)return read(name).then(function(b){return wrap(name,b);});
        return memo('file:'+r.name,function(){return readExact(r);}).then(function(b){
            hits[r.name]=(hits[r.name]||0)+1;return b;
        });
    }
    function wireSync(r){
        var whole=reusable(r) && r.prefix;
        var id=(whole?'file:':'d:')+r.name,base=baseId(r),png=cache.get(id);
        if(png)stats.cacheHits++;
        else if(reusable(r)){
            png=exactFile(r,raw.sync.call(fs,path.join(web,r.base)),raw.sync.call(fs,path.join(web,r.name+deltaSuffix)));
            remember(id,png);
        } else {
            var tick=mark(), delta=raw.sync.call(fs,path.join(web,r.name+deltaSuffix));mark('deltaRead',tick);
            var pixels=cache.get(base);
            if(!pixels){
                stats.baseReads++;var start=mark(), data=raw.sync.call(fs,path.join(web,r.base));mark('baseRead',start);
                pixels=readBase(r,data,delta);remember(base,pixels);
            }
            png=renderLocal(r,pixels,delta);remember(id,png);
        }
        hits[r.name]=(hits[r.name]||0)+1;
        return whole?png:wrap(r.name,png);
    }
    function readCanvas(win,r){
        return schedule(function(){
            var a=r.atlas;
            var base=memo('canvas:'+r.base+':'+a.baseFile,function(){
                stats.baseReads++;
                return readFile(path.join(web,r.base)).then(function(data){
                    check(hash(data).toString('hex')===a.baseFile,'atlas base file');
                    if(data.slice(0,16).equals(header))data=B.concat([B.from('89504e470d0a1a0a0000000d49484452','hex'),data.slice(32)]);
                    check(data.length>=33 && data.readUInt32BE(16)===r.width && data.readUInt32BE(20)===r.height,'atlas base dimensions');
                    return browserImage(win,[data],r.width,r.height);
                }).then(function(img){return {length:r.width*r.height*4,image:img};});
            });
            var patch=readFile(path.join(web,r.name)).then(function(data){
                atlasCheck(r,data);
                if(/^webp(-lossy)?$/.test(a.format||'')){
                    function original(){return browserImage(win,[data],a.size[0],a.size[1],'image/webp');}
                    if(opts.compensate && !r.color && canCompensateWebP(data))
                        return exactWebP(win,data,a.size[0],a.size[1],stats).then(function(patch){
                            stats.webpCompensated=(stats.webpCompensated||0)+1;return patch;
                        },function(){stats.webpFallback=(stats.webpFallback||0)+1;return original();});
                    return original();
                }
                var parts=r.color?[data.slice(0,33),B.from(r.color,'base64'),data.slice(33)]:[data];
                return browserImage(win,parts,a.size[0],a.size[1]);
            });
            return Promise.all([base,patch]).then(function(pair){
                var c=canvasImage(win,r,pair[0].image,pair[1]);
                hits[r.name]=(hits[r.name]||0)+1;stats.decoded++;stats.canvas=(stats.canvas||0)+1;
                return c;
            });
        });
    }
    function close(){if(lane)lane.close();if(pool){var current=pool;pool=null;current.close();}}
    return {web:web,readCanvas:readCanvas,hasAtlas:index.files.some(function(r){return !!r.atlas;}),version:index.version,wireSync:wireSync,read:function(n){return read(n,false);},readPixels:function(n){return read(n,true);},wire:wire,hits:hits,errors:errors,stats:stats,close:close,find:function(n){return entries.get(n.toLowerCase());}};
}
// v2 already preserves exists/stat/listing on disk. Adapt only whole-file reads of indexed paths.
function installFiles(api){
    if(api.version!==2)return;
    if(!fs[rawKey])Object.defineProperty(fs,rawKey,{value:raw});
    var url=require('url');
    function lookup(file,opt){
        if(opt && typeof opt==='object' && opt.flag!=null && opt.flag!=='r' && opt.flag!==0)return;
        try{
            if(B.isBuffer(file))file=file.toString();
            if(file && typeof file==='object' && file.protocol==='file:')file=url.fileURLToPath(file.href);
            if(typeof file!=='string')return;
            var rel=path.relative(api.web,path.resolve(file)).split(path.sep).join('/');
            if(/^img\//i.test(rel))return api.find(rel);
        }catch(e){}
    }
    function format(data,opt){
        var enc=typeof opt==='string'?opt:opt && opt.encoding;
        return enc?data.toString(enc):B.from(data);
    }
    function load(r,opt){
        function checkSignal(){
            if(opt && opt.signal && opt.signal.aborted){
                var e=new Error('The operation was aborted');e.name='AbortError';e.code='ABORT_ERR';throw e;
            }
        }
        return Promise.resolve().then(function(){checkSignal();return api.wire(r.name);})
            .then(function(b){checkSignal();return format(b,opt);});
    }
    fs.readFileSync=function(file,opt){
        var r=lookup(file,opt);if(!r)return raw.sync.apply(this,arguments);
        return format(api.wireSync(r),opt);
    };
    fs.readFile=function(file,opt,cb){
        if(typeof opt==='function'){cb=opt;opt=undefined;}
        var r=lookup(file,opt);if(!r || typeof cb!=='function')return raw.async.apply(this,arguments);
        load(r,opt).then(function(b){process.nextTick(cb,null,b);},function(e){process.nextTick(cb,e);});
    };
    if(raw.promise)fs.promises.readFile=function(file,opt){
        var r=lookup(file,opt);return r?load(r,opt):raw.promise.apply(this,arguments);
    };
}
function install(win,api) {
    if(!mobileRoot)installFiles(api);
    var root=new win.URL('.',win.location.href).href;
    function local(value){
        try {
            var u=new win.URL(value,root);u.search='';u.hash='';
            if(u.href.slice(0,root.length).toLowerCase()!==root.toLowerCase())return;
            return api.find(decodeURIComponent(u.href.slice(root.length)));
        } catch(e){return;}
    }
    var xp=win.XMLHttpRequest.prototype, open=xp.open,send=xp.send,abort=xp.abort,requests=new WeakMap();
    xp.open=function(method,url,async){
        requests.delete(this);
        var r=async!==false && String(method).toUpperCase()==='GET' && local(url);
        if(r)requests.set(this,{r:r});return open.apply(this,arguments);
    };
    xp.abort=function(){requests.delete(this);return abort.apply(this,arguments);};
    xp.send=function(){
        var xhr=this,token=requests.get(xhr);if(!token)return send.apply(xhr,arguments);
        check(!token.sent,'already sent');token.sent=true;
        api.wire(token.r.name).then(function(data){
            if(requests.get(xhr)!==token)return;
            var responseType=xhr.responseType;
            var url=win.URL.createObjectURL(new win.Blob([data],{type:encrypted(token.r.name)?'application/octet-stream':'image/png'}));
            function release(){win.URL.revokeObjectURL(url);xhr.removeEventListener('loadend',release);}
            try{open.call(xhr,'GET',url,true);xhr.responseType=responseType;xhr.addEventListener('loadend',release);send.call(xhr);requests.delete(xhr);}
            catch(e){release();throw e;}
        }).catch(function(){if(requests.get(xhr)===token){requests.delete(xhr);xhr.dispatchEvent(new win.Event('error'));xhr.dispatchEvent(new win.Event('loadend'));}});
    };
    var ip=win.HTMLImageElement.prototype,src=Object.getOwnPropertyDescriptor(ip,'src'),images=new WeakMap();
    Object.defineProperty(ip,'src',{configurable:src.configurable,enumerable:src.enumerable,get:src.get,set:function(url){
        var img=this,r=local(url),old=images.get(img);if(old && old.release)old.release();images.delete(img);
        if(!r)return src.set.call(img,url);
        var token={};images.set(img,token);
        api.read(r.name).then(function(data){
            if(images.get(img)!==token)return;
            var blob=win.URL.createObjectURL(new win.Blob([data],{type:'image/png'}));
            function release(){img.removeEventListener('load',release);img.removeEventListener('error',release);win.URL.revokeObjectURL(blob);images.delete(img);}
            token.release=release;img.addEventListener('load',release);img.addEventListener('error',release);src.set.call(img,blob);
        }).catch(function(){if(images.get(img)===token){if(token.release)token.release();images.delete(img);img.dispatchEvent(new win.Event('error'));}});
    }});
    if(win.fetch){
        var fetch=win.fetch;
        win.fetch=function(input,init){
            var method=(init && init.method)||(input && input.method)||'GET';
            var r=String(method).toUpperCase()==='GET' && local(input && input.url || input);
            if(!r)return fetch.apply(this,arguments);
            return api.wire(r.name).then(function(data){return new win.Response(data,{headers:{'Content-Type':encrypted(r.name)?'application/octet-stream':'image/png'}});});
        };
    }
    win.CgtDelta=api;return api;
}
// MV 1.6 Bitmap already lazily copies _image when a writable canvas is requested.
// Keep just the immutable source initially so bltImage does not read modified pixels.
function installDirect(win,api,opts){
    var direct=opts.direct;
    var loose=looseWebP(win,api.web,api.stats,opts.compensate);
    if(!direct && !api.hasAtlas && !loose.has)return;
    function setup(){
        var Bitmap=win.Bitmap, Utils=win.Utils, decrypter=win.Decrypter;
        if(!Bitmap || !Utils || Utils.RPGMAKER_NAME!=='MV' || !/^1\.6\./.test(Utils.RPGMAKER_VERSION) || !decrypter || !win.ImageData)return;
        var p=Bitmap.prototype, request=p._requestImage, decodeImage=p.decode, clear=p._clearImgInstance;
        if(typeof request!=='function' || typeof decodeImage!=='function' || typeof clear!=='function' || typeof p._createCanvas!=='function' || typeof p._createBaseTexture!=='function' || typeof p._callLoadListeners!=='function')return;
        var count=win.CgtDirect={success:0,profileFallback:0,unexpectedFallback:0};
        var root=new win.URL('.',win.location.href).href;
        function locate(url){
            try {
                var u=new win.URL(url,root);
                if(u.search || u.hash || u.href.slice(0,root.length)!==root)return;
                var n=decodeURIComponent(u.href.slice(root.length));
                var wrapped=decrypter.hasEncryptedImages && !decrypter.checkImgIgnore(url);
                var file=wrapped?n.replace(/\.png$/i,'.rpgmvp'):n;
                var entry=api.find(n) || (wrapped && api.find(file));
                if(entry)return entry; // An indexed delta/atlas always takes precedence.
                var listed=loose.find(file);
                if(listed && /\.rpgmvp$/i.test(listed)===!!wrapped)return {loose:listed,container:wrapped};
            } catch(e) {}
        }
        function eligible(r){
            if(!r.color)return true;
            var b=B.from(r.color,'base64');
            return b.length===13 && b.readUInt32BE(0)===1 && b.toString('ascii',4,8)==='sRGB' && b[8]<=3;
        }
        function isSource(image){return image instanceof win.HTMLCanvasElement && image._cgtSource===true;}
        p._clearImgInstance=function(){
            if(!isSource(this._image))return clear.apply(this,arguments);
            this._image=null;this._errorListener=this._loadListener=null;
        };
        // Let MV remove its image listeners and revoke its own blob URL in _onLoad.
        // Swap only at the subsequent decode boundary, before PIXI or listeners see it.
        var pending=new WeakMap(), onLoad=p._onLoad;
        if(loose.containers && typeof onLoad==='function')p._onLoad=function(event){
            var b=this, image=b._image, args=arguments;
            if(event && event.target && event.target!==image)return;
            var r=b._loadingState==='decrypting' && b._decodeAfterRequest && locate(b._url);
            if(!r || !r.container || !image || !/^blob:/.test(image.src))
                return onLoad.apply(b,args);
            if(pending.has(b))return;
            var job={image:image,url:image.src};pending.set(b,job);
            function complete(source){
                if(pending.get(b)!==job)return;
                if(b._image!==image || image.src!==job.url || b._loadingState!=='decrypting'){
                    pending.delete(b);return;
                }
                job.source=source;job.early=b.__baseTexture;
                try {onLoad.apply(b,args);} finally {if(pending.get(b)===job)pending.delete(b);}
            }
            loose.fromImage(image).then(function(source){
                if(!source)api.stats.webpSkipped=(api.stats.webpSkipped||0)+1;
                complete(source);
            },function(){
                api.stats.webpFallback=(api.stats.webpFallback||0)+1;
                complete(null); // Keep MV's already loaded image, without another request.
            });
        };
        p.decode=function(){
            if(this._cgtPixelToken){this._decodeAfterRequest=true;return;}
            var job=pending.get(this);
            if(job && job.source && job.image===this._image && this._loadingState==='decryptCompleted'){
                pending.delete(this);
                var source=job.source, early=this.__baseTexture, writable=this.__canvas;
                source._cgtSource=true;this._image=source;
                if(writable){
                    writable.width=source.width;writable.height=source.height;
                    this.__context.drawImage(source,0,0);
                }
                if(early && early.loadSource)early.loadSource(writable || source);
                // _renewCanvas may have replaced a texture already borrowed by a tilemap.
                if(job.early && job.early!==early && job.early.loadSource)job.early.loadSource(writable || source);
                count.success++;api.stats.webpCompensated=(api.stats.webpCompensated||0)+1;
                api.stats.webpContainers=(api.stats.webpContainers||0)+1;
            }
            return decodeImage.apply(this,arguments);
        };
        var createCanvas=p._createCanvas;
        p._createCanvas=function(){
            var borrowed=this._cgtPixelToken && this.__baseTexture;
            var result=createCanvas.apply(this,arguments);
            if(borrowed && this.__baseTexture!==borrowed && borrowed.loadSource){
                this.__baseTexture=borrowed;
                borrowed.loadSource(this.__canvas);
            }
            return result;
        };
        p._requestImage=function(url){
            var previous=pending.get(this);
            if(previous){pending.delete(this);win.URL.revokeObjectURL(previous.url);}
            this._cgtPixelToken=null;
            var b=this,r=b._decodeAfterRequest && locate(url);
            // A byte-identical source needs no RGBA reconstruction. MV will use
            // the ordinary Image / whole-file route, including its own decoder.
            if(!r || r.container || (opts.reuse!==false && r.exactFile && !r.atlas) ||
                (!direct && !r.atlas && !r.loose))return request.apply(b,arguments);
            if(!r.atlas && !eligible(r)){count.profileFallback++;return request.apply(b,arguments);}
            // A reused Bitmap can already have a texture or writable surface; defer to MV.
            if(b.__canvas || b.__baseTexture || b._image)return request.apply(b,arguments);
            var token={};b._cgtPixelToken=token;b._url=url;b._loadingState='requesting';
            // MV tilemaps may borrow a texture before any asynchronous source is ready.
            var placeholder=win.document.createElement('canvas');
            placeholder.width=placeholder.height=1;
            placeholder._cgtSource=true;b._image=placeholder;
            function fallback(){
                if(b._cgtPixelToken!==token)return;
                if(r.loose)api.stats.webpFallback=(api.stats.webpFallback||0)+1;
                else count.unexpectedFallback++;
                b._cgtPixelToken=null;
                if(b._image===placeholder)b._image=null;
                var early=b.__baseTexture;
                request.call(b,url);
                if(early && early.loadSource)b.addLoadListener(function(){
                    var source=b.__canvas || b._image;
                    if(source && early.source!==source)early.loadSource(source);
                });
            }
            (r.loose?loose.read(r.loose):r.atlas?api.readCanvas(win,r):api.readPixels(r.name)).then(function(data){
                if(b._cgtPixelToken!==token)return;
                try {
                    var source=data;
                    if(!r.atlas && !r.loose){
                        source=win.document.createElement('canvas');source.width=r.width;source.height=r.height;
                        var pixels=new Uint8ClampedArray(data.buffer,data.byteOffset,data.byteLength);
                        source.getContext('2d').putImageData(new win.ImageData(pixels,r.width,r.height),0,0);
                    }
                    source._cgtSource=true;b._image=source;
                    var early=b.__baseTexture;
                    var writable=b.__canvas;
                    if(writable){
                        writable.width=source.width;writable.height=source.height;
                        b.__context.drawImage(source,0,0);
                    }
                    if(early && early.loadSource)early.loadSource(writable || source);
                    b._setDirty();
                    // Leave unused writable canvases and textures to MV's lazy getters.
                } catch(e){fallback();return;}
                if(r.loose)api.stats.webpCompensated=(api.stats.webpCompensated||0)+1;
                if(!r.loose&&!r.atlas)api.stats.rgbaDirect=(api.stats.rgbaDirect||0)+1;count.success++;b._cgtPixelToken=null;b._loadingState='loaded';b._callLoadListeners();
            },fallback);
        };
    }
    // Game plugins may replace Bitmap._requestImage during startup.
    win.addEventListener('load',setup,true);
}
function attach(win, pngRoot, workerFile) {
    var dir=decodeURIComponent(win.location.pathname.replace(/^\/(?=[A-Za-z]:)/,''));
    var appRoot=process.env.DIFFCUT_NW_ROOT || path.dirname(process.execPath);
    var web=win.location.protocol==='file:' ? path.dirname(dir) : path.join(appRoot,/^\/?www\//i.test(dir)?'www':'');
    // Other NW.js hosts may use their own executable. Resolve only an actual
    // application entry next to a Diffcut profile, never a relative cwd guess.
    if(!process.env.DIFFCUT_NW_ROOT && win.location.protocol==='chrome-extension:'){
        var main=process.mainModule && process.mainModule.filename;
        if(main && path.isAbsolute(main) && /^index\.html$/i.test(path.basename(main)) &&
            fs.existsSync(path.join(path.dirname(main),'js/cgt-mtool-host.json')))web=path.dirname(main);
    }
    if(mobileRoot)web=mobileRoot;
    var opts=launchOptions(web);
    // NodeWeb serves assets through XHR/Image/fetch. No desktop addons or workers.
    if(mobileRoot){check(opts.mtool,'missing NodeWeb profile');opts.mobileFast=opts.workers>0;opts.workers=0;if(opts.mobileFast)opts.direct=true;}
    if(!fs.existsSync(path.join(web,'js/cgt-index.json')) && fs.existsSync(path.join(web,'js/cgt-webp.json'))){
        if(!opts.compensate)return;
        var loose={web:web,find:function(){},stats:{},close:function(){}};
        win.CgtDelta=loose;installDirect(win,loose,opts);return loose;
    }
    var api=install(win,create(web,pngRoot,workerFile || path.join(web,'js/cgt-delta.js'),opts));
    if(opts.mtool)api.mtool=opts;
    installDirect(win,api,opts);
    win.addEventListener('pagehide',api.close,{once:true});return api;
}
if(workerThreads && !workerThreads.isMainThread && workerThreads.workerData && workerThreads.workerData.cgtDeltaWorker===1) {
    workerMain(workerThreads.parentPort,workerThreads.workerData);
} else if(typeof module!=='undefined' && module.exports && typeof __filename==='string' && path.basename(__filename)==='delta-bridge.js') {
    module.exports={decode:decode,create:function(web,pngRoot){return create(web,pngRoot,__filename);},install:install,attach:function(win){return attach(win,__dirname,__filename);}};
} else if(typeof window!=='undefined' && window.document) attach(window);
else if(typeof module!=='undefined')module.exports={decode:decode,create:create,install:install};
})();
