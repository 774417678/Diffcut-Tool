/* CGT image delta payload v1, indexes v1 (sidecar) and v2 (original path). Inject synchronously before the MV/MZ core scripts. */
(function () {
'use strict';
var fs = require('fs'), path = require('path'), zlib = require('zlib');
var crypto = require('crypto'), B = require('buffer').Buffer;
var header = B.from('5250474d560000000003010000000000', 'hex');
var MAX = 64 * 1024 * 1024;
// Never feed a reconstructed file back into the delta decoder, even after a page reload.
var rawKey=Symbol.for('cgt.rawFiles.v2');
var raw=fs[rawKey] || {sync:fs.readFileSync,async:fs.readFile,promise:fs.promises && fs.promises.readFile};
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
    check(base.length===size && p.length>=108 && p.length<=MAX+1310720+112, 'invalid lengths');
    check(p.toString('latin1',0,8)==='CGTDELTA' && p[8]===1 && p.readUInt16LE(10)===32, 'invalid header');
    function len(i) { check(!p.readUInt32LE(i+4),'oversized length'); return p.readUInt32LE(i); }
    var mode=p[9], body=len(28), packed=len(36);
    check(p.readUInt32LE(12)===w && p.readUInt32LE(16)===h && len(20)===size && packed===p.length-108,'size mismatch');
    check((verifiedBases.get(base) || hash(base,codec)).equals(p.slice(44,76)), 'wrong base SHA-256');start=mark('verify',start);
    if (mode===2) {
        check(!body && !packed && p.slice(44,76).equals(p.slice(76,108)), 'invalid identical image');
        return B.from(base);
    }
    check(packed && ((mode===0 && body===size) || (mode===1 && body>4 && body<=size+4*tiles+4)), 'bad mode/body');
    var stream=zlib.inflateSync(p.slice(108), {maxOutputLength:body,info:true});
    var raw=stream.engine ? stream.buffer : stream;
    check(raw.length===body && (!stream.engine || stream.engine.bytesWritten===undefined || stream.engine.bytesWritten===packed), 'invalid compressed stream');
    start=mark('inflate',start);
    var result=B.from(base), i, cursor=0;
    if (mode===0) {
        for (i=0;i<size;i++) result[i]^=raw[i];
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
        try {var addon=require(path.join(dir,'cgt-png-native.node'));if(typeof addon.decode==='function' && typeof addon.encode==='function')return addon;}catch(e){}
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
    var im=PNG.sync.read(b);check(im.width===r.width && im.height===r.height,'PNG size');
    verifiedBases.set(im.data,hash(im.data,codec));return im.data;
}
function render(PNG,r,base,delta,mark,codec,counts,pixelsOnly){
    var pixels=decodeWithCodec(base,delta,r.width,r.height,mark,codec), start=mark(), png;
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
            var start=mark(), b=unpackBase(PNG,r,pair[0],codec,pair[1].subarray(44,76),counts);mark('basePng',start);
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
function workerPool(file,options,stats){
    var env=process.env.DCTOOL_DELTA_WORKERS, limit=/^[0-4]$/.test(env || '')?Number(env):2;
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
function create(web, pngRoot, workerFile) {
    web=path.resolve(web);
    pngRoot=pngRoot || path.join(web,'js');
    var pngFile=path.join(pngRoot,'cgt-png/png.js');
    var PNG=require(pngFile).PNG, codec=nativeCodec(pngRoot);
    var index=json(path.join(web,'js/cgt-index.json')), entries=new Map(), key;
    var hits=Object.create(null), errors=[], cache=new Map(), pending=new Map(), used=0;
    var stats={decoded:0,baseReads:0,cacheHits:0,bytes:0,workers:0,peakWorkers:0,workerFallbacks:0,nativeDecode:0,nativeEncode:0,nativeFallback:0};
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
    pool=workerPool(workerFile,{cgtDeltaWorker:1,web:web,pngFile:pngFile,pngRoot:pngRoot,suffix:deltaSuffix,profile:!!stats.stageMs},stats);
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
        if(b.length<=MAX){
            while(used+b.length>MAX && cache.size){var k=cache.keys().next().value;used-=cache.get(k).length;cache.delete(k);}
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
    function readBase(r,b,delta){var start=mark(), data=unpackBase(PNG,r,b,codec,delta.subarray(44,76),stats);mark('basePng',start);return data;}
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
    function read(name,pixels) {
        var r=entries.get(String(name).toLowerCase());
        if(!r)return Promise.reject(new Error('CGT: unindexed image '+name));
        function work(){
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
    function wire(name){return read(name).then(function(b){return wrap(name,b);});}
    function wireSync(r){
        var id='d:'+r.name,base=baseId(r),png=cache.get(id);
        if(png)stats.cacheHits++;
        else {
            var tick=mark(), delta=raw.sync.call(fs,path.join(web,r.name+deltaSuffix));mark('deltaRead',tick);
            var pixels=cache.get(base);
            if(!pixels){
                stats.baseReads++;var start=mark(), data=raw.sync.call(fs,path.join(web,r.base));mark('baseRead',start);
                pixels=readBase(r,data,delta);remember(base,pixels);
            }
            png=renderLocal(r,pixels,delta);remember(id,png);
        }
        hits[r.name]=(hits[r.name]||0)+1;
        return wrap(r.name,png);
    }
    function close(){if(pool){var current=pool;pool=null;current.close();}}
    return {web:web,version:index.version,wireSync:wireSync,read:function(n){return read(n,false);},readPixels:function(n){return read(n,true);},wire:wire,hits:hits,errors:errors,stats:stats,close:close,find:function(n){return entries.get(n.toLowerCase());}};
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
    installFiles(api);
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
function installDirect(win,api){
    if(process.env.DCTOOL_DELTA_DIRECT!=='1')return;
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
                return api.find(n) || (decrypter.hasEncryptedImages && !decrypter.checkImgIgnore(url) && api.find(n.replace(/\.png$/i,'.rpgmvp')));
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
        p.decode=function(){
            if(this._cgtPixelToken){this._decodeAfterRequest=true;return;}
            return decodeImage.apply(this,arguments);
        };
        p._requestImage=function(url){
            this._cgtPixelToken=null;
            var b=this,r=b._decodeAfterRequest && locate(url);
            if(!r)return request.apply(b,arguments);
            if(!eligible(r)){count.profileFallback++;return request.apply(b,arguments);}
            // A reused Bitmap can already have a texture or writable surface; defer to MV.
            if(b.__canvas || b.__baseTexture || b._image)return request.apply(b,arguments);
            var token={};b._cgtPixelToken=token;b._url=url;b._loadingState='requesting';
            function fallback(){
                if(b._cgtPixelToken!==token)return;
                count.unexpectedFallback++;b._cgtPixelToken=null;request.call(b,url);
            }
            api.readPixels(r.name).then(function(data){
                if(b._cgtPixelToken!==token)return;
                try {
                    var source=win.document.createElement('canvas');source.width=r.width;source.height=r.height;
                    var pixels=new Uint8ClampedArray(data.buffer,data.byteOffset,data.byteLength);
                    source.getContext('2d').putImageData(new win.ImageData(pixels,r.width,r.height),0,0);
                    source._cgtSource=true;b._image=source;
                    // Leave __canvas and __baseTexture to the original MV lazy getters.
                } catch(e){fallback();return;}
                count.success++;b._cgtPixelToken=null;b._loadingState='loaded';b._callLoadListeners();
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
    var api=install(win,create(web,pngRoot,workerFile || path.join(web,'js/cgt-delta.js')));
    installDirect(win,api);
    win.addEventListener('pagehide',api.close,{once:true});return api;
}
if(workerThreads && !workerThreads.isMainThread && workerThreads.workerData && workerThreads.workerData.cgtDeltaWorker===1) {
    workerMain(workerThreads.parentPort,workerThreads.workerData);
} else if(typeof module!=='undefined' && module.exports && typeof __filename==='string' && path.basename(__filename)==='delta-bridge.js') {
    module.exports={decode:decode,create:function(web,pngRoot){return create(web,pngRoot,__filename);},install:install,attach:function(win){return attach(win,__dirname,__filename);}};
} else if(typeof window!=='undefined' && window.document) attach(window);
else if(typeof module!=='undefined')module.exports={decode:decode,create:create,install:install};
})();
