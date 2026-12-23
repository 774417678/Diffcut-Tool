'use strict';
const assert=require('assert'),path=require('path'),{Worker,isMainThread,parentPort,workerData}=require('worker_threads');
const file=path.resolve(isMainThread ? process.argv[2]||path.join(__dirname,'../app/rpg/cgt-png/cgt-png-native.node') : workerData);
const addon=require(file),{PNG}=require('../app/rpg/cgt-png/png.js');
function check(){
 const crypto=require('crypto');
 for(const n of [0,1,55,56,64,65,4096,1048576]){
  const input=crypto.randomBytes(n);
  assert.deepStrictEqual(addon.sha256(input),crypto.createHash('sha256').update(input).digest());
 }
 assert.throws(()=>addon.sha256('not a buffer'),/buffer/i);
 const w=77,h=61,rgba=Buffer.alloc(w*h*4);
 for(let i=0;i<rgba.length;i++)rgba[i]=(i%16===3?0:(i*13+(i>>>8))&255);
 const options={filterType:0,deflateLevel:1,deflateStrategy:0};
 const encoded=addon.encode(rgba,w,h);
 assert(Buffer.isBuffer(encoded));assert.deepStrictEqual(PNG.sync.read(encoded).data,rgba);
 assert.deepStrictEqual(addon.decode(PNG.sync.write({width:w,height:h,data:rgba},options),w,h),rgba);
 assert.deepStrictEqual(addon.decode(encoded,w,h),rgba);
 let types=[];for(let p=8;p<encoded.length;p+=12+encoded.readUInt32BE(p))types.push(encoded.toString('ascii',p+4,p+8));
 assert(types.length>=3 && types[0]==='IHDR' && types.at(-1)==='IEND');
 assert(types.every(x=>['IHDR','IDAT','IEND'].includes(x)));
 assert.throws(()=>addon.decode(encoded,w+1,h),/dimensions/i);
 assert.throws(()=>addon.decode(encoded.subarray(0,25),w,h),/PNG/);
 assert.throws(()=>addon.encode(rgba,w,NaN),/dimensions/i);
 assert.throws(()=>addon.encode(rgba,65536,65536),/dimensions/i);
 assert.throws(()=>addon.encode(rgba.subarray(0,3),w,h),/length/i);
 assert.throws(()=>addon.decode(null,w,h),/Buffer/);
 assert.throws(()=>addon.encode(rgba,w,h,1),/Expected/);
}
check();
if(!isMainThread)parentPort.postMessage('ok');
else Promise.all(Array.from({length:2},()=>new Promise((resolve,reject)=>{
 const w=new Worker(__filename,{workerData:file});let ok=false;
 w.on('message',m=>{ok=m==='ok';});w.on('error',reject);w.on('exit',code=>code||!ok?reject(new Error('Worker failed')):resolve());
}))).then(()=>console.log('Native PNG parity, metadata, invalid inputs and two Workers passed'),e=>{console.error(e);process.exitCode=1;});
