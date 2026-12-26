const vm=require('node:vm'), fs=require('node:fs'), assert=require('node:assert/strict');
const src=fs.readFileSync(__dirname+'/../android/app/src/main/assets/mv-delta-direct.js','utf8');
const flush=()=>new Promise(resolve=>setImmediate(resolve));
async function test(engine,version){
    let events={},responses=[],encrypted=false;
    function Bitmap(){this._decodeAfterRequest=true;this._url='img/A%20B.png';this.loaded=this.normal=0;}
    let p=Bitmap.prototype;
    p._createBaseTexture=p._createCanvas=p._clearImgInstance=p.decode=p.destroy=function(){};
    p._onLoad=function(){this._loadingState='loaded';this._callLoadListeners();};
    p._callLoadListeners=function(){this.loaded++};
    p._requestImage=p._startLoading=function(){this.normal++};
    const c={Bitmap,URL,location:{href:'http://game.localhost:42/index.html'},console,
        Utils:{RPGMAKER_NAME:engine,RPGMAKER_VERSION:version,hasEncryptedImages:()=>encrypted},
        Decrypter:{get hasEncryptedImages(){return encrypted;}},
        ImageData:class{constructor(bytes,w,h){this.data=bytes;this.width=w;this.height=h;}},
        document:{createElement(){return {getContext(){return {putImageData:image=>this.image=image}}}}},
        addEventListener:(type,listener)=>events[type]=listener,
        fetch:async url=>{
            if(url.pathname==='/__diffcut/frames.json')return {ok:true,json:async()=>['img/A B.png']};
            assert.equal(url.pathname,'/__diffcut/rgba/img/A%20B.png');
            return responses.shift()();
        }};
    c.window=c;vm.runInNewContext(src,c);if(events.load)events.load();await flush();
    const start=b=>engine==='MV'?b._requestImage(b._url):b._startLoading();
    const good=()=>({ok:true,headers:{get:()=> '2x1'},arrayBuffer:async()=>new Uint8Array([0,1,2,3,4,5,6,7]).buffer});
    const a=new Bitmap(); responses.push(good);start(a);await flush();
    assert.equal(a.loaded,1);assert.equal(a.normal,0);assert.equal(a._image.width,2);assert.deepEqual([...a._image.image.data],[0,1,2,3,4,5,6,7]);
    for(const url of ['img/plain.png','https://other.test/img/A%20B.png','img/A%20B.png?v=1']){
        const other=new Bitmap();other._url=url;start(other);assert.equal(other.normal,1);
    }
    encrypted=true;const wrapped=new Bitmap();start(wrapped);assert.equal(wrapped.normal,1);encrypted=false;
    for(const fail of [()=>Promise.reject(Error('offline')),()=>({...good(),arrayBuffer:async()=>new ArrayBuffer(7)})]){
        let b=new Bitmap();responses.push(fail);start(b);await flush();assert.equal(b.normal,1);assert.equal(b.loaded,0);
    }
    for(const retry of [false,true]){
        let b=new Bitmap(),complete;
        responses.push(()=>new Promise(r=>complete=r));start(b);await flush();
        if(retry){responses.push(good);start(b);}else if(engine==='MV')b._clearImgInstance();else b.destroy();
        complete(good());await flush();assert.equal(b.loaded,retry?1:0);assert.equal(b.normal,0);
    }
    assert.equal(c.DiffcutDirect.success,2);assert.equal(c.DiffcutDirect.fallback,2);
}
(async()=>{await test('MV','1.6.2');await test('MZ','1.7.0');await test('MZ','1.8.1');await test('MZ','1.9.0');console.log('Direct RGBA + fallback + stale result checks passed');})().catch(err=>{console.error(err);process.exitCode=1});
