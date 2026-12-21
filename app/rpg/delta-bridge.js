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
function hash(data) { return crypto.createHash('sha256').update(data).digest(); }
function dimensions(w,h) {
    check(Number.isInteger(w) && Number.isInteger(h) && w>0 && h>0 && w<=65536 && h<=65536 && w*h*4<=MAX, 'invalid dimensions');
}
function decode(base, p, w, h) {
    dimensions(w,h);
    var size=w*h*4, columns=Math.ceil(w/32), tiles=columns*Math.ceil(h/32);
    check(base.length===size && p.length>=108 && p.length<=MAX+1310720+112, 'invalid lengths');
    check(p.toString('latin1',0,8)==='CGTDELTA' && p[8]===1 && p.readUInt16LE(10)===32, 'invalid header');
    function len(i) { check(!p.readUInt32LE(i+4),'oversized length'); return p.readUInt32LE(i); }
    var mode=p[9], body=len(28), packed=len(36);
    check(p.readUInt32LE(12)===w && p.readUInt32LE(16)===h && len(20)===size && packed===p.length-108,'size mismatch');
    check(hash(base).equals(p.slice(44,76)), 'wrong base SHA-256');
    if (mode===2) {
        check(!body && !packed && p.slice(44,76).equals(p.slice(76,108)), 'invalid identical image');
        return B.from(base);
    }
    check(packed && ((mode===0 && body===size) || (mode===1 && body>4 && body<=size+4*tiles+4)), 'bad mode/body');
    var stream=zlib.inflateSync(p.slice(108), {maxOutputLength:body,info:true});
    var raw=stream.engine ? stream.buffer : stream;
    check(raw.length===body && (!stream.engine || stream.engine.bytesWritten===undefined || stream.engine.bytesWritten===packed), 'invalid compressed stream');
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
    check(hash(result).equals(p.slice(76,108)), 'wrong target SHA-256');
    return result;
}
function readFile(file) {
    return new Promise(function(resolve,reject){raw.async.call(fs,file,function(e,b){if(e)reject(e);else resolve(b);});});
}
function json(file) { return JSON.parse(raw.sync.call(fs,file,'utf8').replace(/^\uFEFF/,'')); }
function encrypted(name) {return /\.(rpgmvp|png_)$/i.test(name);}
function create(web, pngRoot) {
    web=path.resolve(web);
    var PNG=require(path.join(pngRoot || path.join(web,'js'),'cgt-png/png.js')).PNG;
    var index=json(path.join(web,'js/cgt-index.json')), entries=new Map(), key;
    var hits=Object.create(null), errors=[], cache=new Map(), pending=new Map(), used=0;
    var stats={decoded:0,baseReads:0,cacheHits:0,bytes:0};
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
    function baseId(r){return 'b:'+r.width+'x'+r.height+':'+r.base;}
    function unpackBase(r,b){
        if(b.slice(0,16).equals(header)) b=B.concat([B.from('89504e470d0a1a0a0000000d49484452','hex'),b.slice(32)]);
        check(b.length>=33 && b.readUInt32BE(16)===r.width && b.readUInt32BE(20)===r.height,'base dimensions');
        var pos=8;while(pos+12<=b.length){var n=b.readUInt32BE(pos),tag=b.toString('ascii',pos+4,pos+8);pos+=12+n;if(tag==='IEND'){b=b.slice(0,pos);break;}}
        var im=PNG.sync.read(b);check(im.width===r.width && im.height===r.height,'PNG size');return im.data;
    }
    function loadBase(r) {
        return memo(baseId(r),function(){
            stats.baseReads++;
            return readFile(path.join(web,r.base)).then(function(b){return unpackBase(r,b);});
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
    function render(r,base,delta){
        var pixels=decode(base,delta,r.width,r.height);stats.decoded++;
        var png=PNG.sync.write({width:r.width,height:r.height,data:pixels},{filterType:0,deflateLevel:1,deflateStrategy:0});
        return r.color?B.concat([png.slice(0,33),B.from(r.color,'base64'),png.slice(33)]):png;
    }
    function read(name) {
        var r=entries.get(String(name).toLowerCase());
        if(!r)return Promise.reject(new Error('CGT: unindexed image '+name));
        return memo('d:'+r.name,function(){return schedule(function(){
            return Promise.all([loadBase(r),readFile(path.join(web,r.name+deltaSuffix))]).then(function(pair){
                return render(r,pair[0],pair[1]);
            });
        });}).then(function(b){hits[r.name]=(hits[r.name]||0)+1;return b;},function(e){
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
            var pixels=cache.get(base);
            if(!pixels){
                stats.baseReads++;
                pixels=unpackBase(r,raw.sync.call(fs,path.join(web,r.base)));remember(base,pixels);
            }
            png=render(r,pixels,raw.sync.call(fs,path.join(web,r.name+deltaSuffix)));remember(id,png);
        }
        hits[r.name]=(hits[r.name]||0)+1;
        return wrap(r.name,png);
    }
    return {web:web,version:index.version,wireSync:wireSync,read:read,wire:wire,hits:hits,errors:errors,stats:stats,find:function(n){return entries.get(n.toLowerCase());}};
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
function attach(win, pngRoot) {
    var dir=decodeURIComponent(win.location.pathname.replace(/^\/(?=[A-Za-z]:)/,''));
    var appRoot=process.env.DIFFCUT_NW_ROOT || path.dirname(process.execPath);
    var web=win.location.protocol==='file:' ? path.dirname(dir) : path.join(appRoot,/^\/?www\//i.test(dir)?'www':'');
    return install(win,create(web,pngRoot));
}
if(typeof module!=='undefined' && module.exports && typeof __filename==='string' && path.basename(__filename)==='delta-bridge.js') {
    module.exports={decode:decode,create:create,install:install,attach:function(win){return attach(win,__dirname);}};
} else if(typeof window!=='undefined' && window.document) attach(window);
else if(typeof module!=='undefined')module.exports={decode:decode,create:create,install:install};
})();
