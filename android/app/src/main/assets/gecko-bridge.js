/* Gecko runs in a separate process. MV saves must finish before StorageManager returns. */
(() => {
    'use strict';
    const fetch=window.fetch.bind(window);
    const parse=JSON.parse.bind(JSON);
    const encode=JSON.stringify.bind(JSON);
    const NativeXHR=XMLHttpRequest;
    const requestOpen=NativeXHR.prototype.open,requestSend=NativeXHR.prototype.send;
    const savePost=(body)=>{
        const xhr=new NativeXHR();
        requestOpen.call(xhr,'POST','/__dt/save',false);
        xhr.setRequestHeader('X-Diffcut','1');
        requestSend.call(xhr,body);
        return xhr.status===200 ? xhr.responseText : '!';
    };
    const delay=window.setTimeout.bind(window);
    const evaluate=window.eval;
    // A synchronous XHR may not set a non-zero timeout on the main thread.
    const sync=new WeakSet();
    NativeXHR.prototype.open=function(method,url,async) {
        if(async===false) sync.add(this);
        else sync.delete(this);
        return requestOpen.apply(this,arguments);
    };
    const timeout=Object.getOwnPropertyDescriptor(NativeXHR.prototype,'timeout');
    if(timeout?.configurable && timeout.set) {
        Object.defineProperty(NativeXHR.prototype,'timeout',{
            ...timeout, set(value) { timeout.set.call(this,sync.has(this)?0:value); }
        });
    }
    const headers = {'X-Diffcut': '1', 'Content-Type': 'text/plain;charset=UTF-8'};
    const post = (name, data = '') => fetch('/__dt/' + name, {method: 'POST', headers, body: data})
        .then(response => {
            if (!response.ok) throw new Error('Local bridge unavailable');
            return response.text();
        });
    window.DiffcutSaveFiles = Object.freeze({
        // Only MZ has a Promise-based storage API. Keep MV's synchronous contract.
        writeAsync(entry, data) { return post('save', encode(['write',entry,data])); },
        access(op, entry = '', data = '') {
            return savePost(encode([op,entry,data]));
        }
    });
    const autoPost=(body)=>{
        const xhr=new NativeXHR();
        requestOpen.call(xhr,'POST','/__dt/autosave',false);
        xhr.setRequestHeader('X-Diffcut','1');
        requestSend.call(xhr,body);
        return xhr.status===200 ? xhr.responseText : '!';
    };
    window.DiffcutAutoSave = Object.freeze({
        write(name, data) { return autoPost(encode(['write',name,data])); },
        read(name) { return autoPost(encode(['read',name,''])); },
        list() { return autoPost(encode(['list','',''])); },
        remove(name) { return autoPost(encode(['remove',name,''])); }
    });
    const info = console.log.bind(console);
    console.log = function (...args) {
        if (typeof args[0] === 'string' && args[0].startsWith('Diffcut '))
            post('log',args[0].slice(0,220)).catch(()=>{});
        info(...args);
    };
    addEventListener('error', e => {
        if (e.message) post('log', 'error '+e.message.slice(0,130)+' line '+e.lineno+' '+(e.filename||'').split('/').pop().split('?')[0]).catch(()=>{});
    });
    (async function listen() {
        while (true) {
            try {
                const request = await post('poll');
                if (!request) continue;
                const [id, script, respond] = parse(request);
                let result = null;
                try { result = evaluate(script); } catch (_) {}
                if (respond) await post('result',encode([id,encode(result) || 'null']));
            } catch (e) {
                if (document.visibilityState !== 'hidden') {
                    post('log','Bridge retry '+e.name).catch(()=>{});
                }
                await new Promise(resolve => delay(resolve, 700));
            }
        }
    })();
})();
