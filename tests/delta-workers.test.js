'use strict';
const assert=require('assert'),fs=require('fs'),os=require('os'),path=require('path'),zlib=require('zlib'),crypto=require('crypto');
const source=path.resolve(__dirname,'../app/rpg'), bridge=require(path.join(source,'delta-bridge.js'));
const PNG=require(path.join(source,'cgt-png/png.js')).PNG;
const sha=b=>crypto.createHash('sha256').update(b).digest();
const read=(api,name)=>api.wire(name);
function payload(base,target){
    const packed=zlib.deflateSync(Buffer.from(base.map((v,i)=>v^target[i]))), head=Buffer.alloc(108);
    head.write('CGTDELTA');head[8]=1;head.writeUInt16LE(32,10);head.writeUInt32LE(2,12);head.writeUInt32LE(2,16);
    head.writeUInt32LE(16,20);head.writeUInt32LE(16,28);head.writeUInt32LE(packed.length,36);
    sha(base).copy(head,44);sha(target).copy(head,76);return Buffer.concat([head,packed]);
}
async function main(){
    const dir=fs.mkdtempSync(path.join(os.tmpdir(),'cgt-delta-workers-'));
    const apis=[];
    function make(){const a=bridge.create(dir,source);apis.push(a);return a;}
    try {
        fs.mkdirSync(path.join(dir,'js'));fs.mkdirSync(path.join(dir,'img'));
        const names=['img/a.png','img/b.png','img/c.png','img/bad.png'];
        const base=Buffer.from([0,255,128,0,4,5,6,255,8,9,10,0,12,13,14,255]);
        const targets=names.map((_,i)=>Buffer.from(base.map((v,j)=>v^(j%4===3?0:i+1))));
        const png=PNG.sync.write({width:2,height:2,data:base});
        for(let i=0;i<3;i++) fs.writeFileSync(path.join(dir,`img/base${i}.png`),png);
        const records=names.map((name,i)=>({name,base:`img/base${i%3}.png`,width:2,height:2,prefix:''}));
        for(const version of [1,2]){
            const suffix=version===1?'.cgtd':'';
            fs.writeFileSync(path.join(dir,'js/cgt-index.json'),JSON.stringify({version,files:records}));
            names.forEach((name,i)=>{
                const b=payload(base,targets[i]);if(i===3)b[76]^=255;fs.writeFileSync(path.join(dir,name+suffix),b);
            });
            process.env.DCTOOL_DELTA_WORKERS='0';process.env.DCTOOL_DELTA_PROFILE='1';
            const baseline=make(), expected=await Promise.all(names.slice(0,3).map(n=>read(baseline,n)));
            assert.equal(baseline.stats.peakWorkers,0);
            for(const n of [1,2,4]){
                process.env.DCTOOL_DELTA_WORKERS=String(n);
                const api=make(), got=await Promise.all([read(api,names[0]),read(api,names[0]),read(api,names[1]),read(api,names[2])]);
                assert.deepStrictEqual(got,[expected[0],...expected]);
                expected.forEach((b,i)=>assert.deepStrictEqual(PNG.sync.read(b).data,targets[i]));
                assert.equal(api.stats.decoded,3);assert.equal(api.stats.peakWorkers,Math.min(3,n));
                assert.equal(api.stats.workerFallbacks,0);assert(api.stats.stageMs.pngEncode>0);
                assert.deepStrictEqual(await api.readPixels(names[0]),targets[0]);
                assert.deepStrictEqual(await read(api,names[0]),expected[0]);
                assert.deepStrictEqual(api.wireSync(records[0]),expected[0]);
                const syncOnly=make();assert.deepStrictEqual(syncOnly.wireSync(records[1]),expected[1]);
                assert.equal(syncOnly.stats.peakWorkers,0);syncOnly.close();
                await assert.rejects(read(api,names[3]),/wrong target SHA-256/);
                assert.equal(api.stats.workerFallbacks,0);api.close();
            }
            // Simulate a runtime advertising Worker but failing at construction.
            const wt=require('worker_threads'), saved=wt.Worker;
            try {
                wt.Worker=function(){throw new Error('Worker unavailable');};
                const api=make();assert.deepStrictEqual(await read(api,names[0]),expected[0]);
                assert.equal(api.stats.workerFallbacks,1);assert.equal(api.stats.peakWorkers,0);
            } finally {wt.Worker=saved;}
            try {
                wt.Worker=function(){return new saved('process.exit(1)',{eval:true});};
                const api=make();assert.deepStrictEqual(await Promise.all(names.slice(0,3).map(n=>read(api,n))),expected);
                assert.equal(api.stats.workerFallbacks,3);assert.equal(api.stats.workers,0);
            } finally {wt.Worker=saved;}
        }
        console.log('Delta worker v1/v2, RGBA, profile, dedupe, validation and fallback passed');
    } finally {for(const a of apis)a.close();fs.rmSync(dir,{recursive:true,force:true});}
}
main().catch(e=>{console.error(e);process.exitCode=1;});
