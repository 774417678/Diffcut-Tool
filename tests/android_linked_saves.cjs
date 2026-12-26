const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const script = fs.readFileSync('android/app/src/main/assets/linked-saves.js', 'utf8');
function fixture(mz, disk = {}, old = {}, forage = {}) {
    const archived = {}, writes = [], failures = new Set();
    const calls = [];
    const bridge = { access(op, k, v) {
        calls.push([op,k]);
        if (failures.has(op + ':' + k)) return '!';
        if (op === 'mvIndex') return JSON.stringify([disk['global.rpgsave'] ?? null,
            Object.keys(disk).map(name => /^file(\d+)\.rpgsave$/.exec(name)).filter(Boolean).map(m => +m[1])]);
        if (op === 'mode') return Object.keys(disk).length ? 'existing' : 'empty';
        if (op === 'archive') { archived[k] ??= v; return '+'; }
        if (op === 'seed') { disk[k] ??= v; return '+'; }
        if (op === 'write') { writes.push(k); disk[k] = v; return '+'; }
        if (op === 'read') return k in disk ? JSON.stringify(disk[k]) : '';
        if (op === 'exists') return k in disk ? '+' : '';
        if (op === 'remove') { delete disk[k]; return '+'; }
        throw new Error(op);
    }};
    const sm = {}, dm = {};
    if (mz) Object.assign(sm, {
        saveZip() {}, forageKey: n => 'rmmzsave.88.' + n, forageTestKey: () => 'test',
        saveObject(n, data) { return this.saveToForage(n, JSON.stringify(data)); },
    });
    else Object.assign(dm, {
        loadGlobalInfo() { return JSON.parse(sm.loadFromWebStorage(0) || '[]'); },
        saveGame(id) {
            try { sm.backup(id); sm.saveToWebStorage(id, 'new'); sm.saveToWebStorage(0, 'new-index'); return true; }
            catch (_) { sm.removeWebStorage(id); sm.restoreBackup(id); return false; }
        },
    });
    const context = { Scene_Load: class {}, Scene_Save: class {}, SceneManager: {goto() {}, onSceneStart() {}},
        performance: {now: () => 0}, StorageManager: sm, DataManager: dm, DiffcutSaveFiles: bridge,
        localStorage: { getItem: k => old[k] ?? null, setItem: (k,v) => { old[k] = v; }, key: i => Object.keys(old)[i], get length() { return Object.keys(old).length; } },
        localforage: {keys: async () => Object.keys(forage), getItem: async k => forage[k]},
        LZString: { compressToBase64: s => s, decompressFromBase64: s => s },
    };
    sm.exists = id => sm.webStorageExists(id);
    context.window = context;
    vm.runInNewContext(script, context);
    return {sm, dm, disk, old, archived, writes, failures, calls, context};
}
(async () => {
    const mv = fixture(false, {'file1.rpgsave':'PC','global.rpgsave':'[null,{"title":"older version"},{}]'}, {'RPG File1':'phone','RPG Global':'[null,{}]','RPG FileRPG drill_global':'legacy drill'});
    assert.equal(mv.sm.loadFromWebStorage(1), 'PC');
    assert.equal(mv.archived['file1.rpgsave'], 'phone');
    assert.equal(mv.archived['drill_global.rpgsave'], 'legacy drill');
    assert.equal(mv.dm.isThisGameFile(1), true);
    assert.equal(mv.dm.isThisGameFile(2), false);
    mv.failures.add('write:global.rpgsave');
    assert.equal(mv.dm.saveGame(1), false);
    assert.equal(mv.disk['file1.rpgsave'], 'PC');
    mv.failures.add('write:file1.rpgsave');
    assert.equal(mv.dm.saveGame(1), false);
    assert.equal(mv.disk['file1.rpgsave'], 'PC');
    mv.failures.clear();
    assert.equal(mv.dm.saveGame(1), true);
    assert.equal(mv.disk['file1.rpgsave'], 'new');
    mv.disk['file1.rpgsave'] = 'external edit';
    assert.equal(mv.sm.loadFromWebStorage(1), 'external edit');
    delete mv.disk['file1.rpgsave'];
    assert.equal(mv.sm.loadFromWebStorage(1), null);
    mv.sm.drill_COGS_saveToWebStorage = () => { throw new Error('not linked'); };
    mv.sm.drill_COGS_loadFromWebStorage = () => 'other';
    mv.context.DiffcutLinkDrill();
    const drill = {url_type:'当前游戏根目录',url_path:'save/',suffix:'rpgsave',name:'drill_global'};
    mv.sm.drill_COGS_saveToWebStorage(drill, 'updated drill');
    assert.equal(mv.sm.drill_COGS_loadFromWebStorage(drill), 'updated drill');
    assert.equal(mv.disk['drill_global.rpgsave'], 'updated drill');
    const many = fixture(false, {'global.rpgsave':'[null,{"timestamp":1},{}]', 'file1.rpgsave':'a'});
    const pluginLoad = many.dm.loadGlobalInfo;
    many.dm.loadGlobalInfo = function() {
        const info = pluginLoad();
        for (let n=1;n<=100;n++) if (!many.sm.exists(n)) delete info[n];
        return info;
    };
    many.context.SceneManager.goto(many.context.Scene_Load);
    for (let row=1;row<=100;row++) assert.equal(many.dm.isThisGameFile(row), row===1);
    assert.deepEqual(many.calls.filter(([op])=>op==='mvIndex'), [['mvIndex','refresh']]);
    assert.equal(many.calls.some(([op])=>op==='exists'),false);
    many.dm.loadGlobalInfo()[1].timestamp=90;
    assert.equal(many.dm.loadGlobalInfo()[1].timestamp,1);
    many.sm.saveToWebStorage(2,'b');
    assert.equal(many.dm.isThisGameFile(2),true);
    many.sm.removeWebStorage(1);
    assert.equal(many.dm.isThisGameFile(1),false);
    delete many.disk['file2.rpgsave'];
    await Promise.resolve();
    assert.equal(many.dm.isThisGameFile(2),false);
    many.disk['file1.rpgsave']='external';
    many.context.SceneManager.goto(many.context.Scene_Load);
    assert.equal(many.dm.isThisGameFile(1),true);
    assert.deepEqual(many.calls.at(-1),['mvIndex','refresh']);
    assert.equal(fixture(false).dm.isThisGameFile(1),false);
    const interrupted = fixture(false, {}, {'RPG File2':'two','RPG Global':'index'});
    interrupted.failures.add('seed:global.rpgsave');
    assert.throws(() => interrupted.sm.loadFromWebStorage(2), /operation failed/);
    assert.equal(interrupted.disk['file2.rpgsave'], 'two');
    interrupted.failures.clear();
    assert.equal(interrupted.sm.loadFromWebStorage(0), 'index');
    const mz = fixture(true, {}, {}, {'rmmzsave.88.file1':'phone mz','rmmzsave.99.file2':'other game','rmmzsave.88.global':'mz index'});
    await mz.sm.updateForageKeys();
    assert.equal(await mz.sm.loadFromForage('file1'), 'phone mz');
    assert.equal(mz.disk['global.rmmzsave'], 'mz index');
    assert.equal(mz.disk['file2.rmmzsave'], undefined);
    Object.assign(mz.dm, {makeSaveContents: () => ({progress: 2}), makeSavename: n => 'file'+n, makeSavefileInfo: () => ({timestamp:1}), _globalInfo: []});
    await mz.dm.saveGame(1);
    assert.deepEqual(mz.writes, ['file1.rmmzsave', 'global.rmmzsave']);
    assert.equal(await mz.sm.loadFromForage('file1'), '{"progress":2}');
    assert.equal(mz.archived['file1.rmmzsave'], 'phone mz');
    await assert.rejects(mz.sm.saveToForage('../callback', 'no'), /Unsupported/);
    await mz.sm.removeForage('file1');
    assert.equal(mz.sm.forageExists('file1'), false);
    // Real MZ snapshots state synchronously, then writes the slot and global
    // index asynchronously. Delay the first write across another map transfer.
    const queued = fixture(true);
    const q = queued.context, ops = [], state = {map: 3};
    q.JsonEx = {makeDeepCopy: v => JSON.parse(JSON.stringify(v))};
    Object.assign(queued.dm, {makeSaveContents: () => state, makeSavename: n => 'file'+n,
        makeSavefileInfo: () => ({map: state.map}), _globalInfo: []});
    let release;
    const block = new Promise(resolve => { release = resolve; });
    q.DiffcutSaveFiles.writeAsync = async (k,v) => {
        ops.push([k, JSON.parse(v)]);
        if (ops.length === 1) await block;
        return q.DiffcutSaveFiles.access('write', k, v);
    };
    const first = queued.dm.saveGame(0);
    state.map = 5;
    const next = queued.dm.saveGame(0);
    state.map = 9;
    const readAfter = queued.sm.loadFromForage('file0');
    await new Promise(resolve => setImmediate(resolve));
    assert.equal(q.DiffcutSaveState(),1);
    assert.deepEqual(ops,[['file0.rmmzsave',{map:3}]]);
    release();
    assert.deepEqual(await Promise.all([first,next]),[0,0]);
    assert.equal(await readAfter,'{"map":5}');
    assert.deepEqual(ops.slice(1), [['global.rmmzsave',[{map:3}]],['file0.rmmzsave',{map:5}],['global.rmmzsave',[{map:5}]]]);
    assert.equal(q.DiffcutSaveState(),0);
    queued.failures.add('write:global.rmmzsave');
    await assert.rejects(queued.dm.saveGame(0), /operation failed/);
    assert.equal(queued.dm._globalInfo[0].map,5);
    assert.equal(q.DiffcutSaveState(),-1);
    queued.failures.clear();
    delete q.DiffcutSaveFiles.writeAsync;
    q.setTimeout = setImmediate;
    let polls=0;
    q.DiffcutSaveFiles.startWrite = () => 8;
    q.DiffcutSaveFiles.writeStatus = id => {assert.equal(id,8);return ++polls%2===0 ? '+' : '';};
    await queued.dm.saveGame(1);
    assert.equal(polls,4);
    assert.equal(q.DiffcutSaveState(),0);
    q.DiffcutSaveFiles.writeStatus = () => '!';
    await assert.rejects(queued.dm.saveGame(2), /operation failed/);
    assert.equal(queued.dm._globalInfo[2],undefined);
    console.log('MV/MZ linked save tests passed');
})().catch(e => { console.error(e); process.exitCode = 1; });
