(() => {
    'use strict';
    const bridge = window.DiffcutSaveFiles;
    if (!bridge || !window.StorageManager) return;
    const sm = StorageManager;
    let opening, batch;
    const call = (op, name = '', value = '') => {
        if (op === 'write' || op === 'remove' || op === 'seed') batch = null;
        if (opening) opening.calls++;
        const result = bridge.access(op, name, value);
        if (result == null || result === '!') throw new Error('Diffcut: save directory operation failed');
        return result;
    };
    const read = name => {
        const result = call('read', name);
        return result ? JSON.parse(result) : null;
    };
    const marker = 'diffcut-linked-saves-v1';
    const drillName = /^drill_global[A-Za-z0-9_]{0,40}$/;
    // Never delete the old origin's data. Archive all recognized entries first, with global last.
    function migrate(entries, global) {
        const state = localStorage.getItem(marker);
        if (state === '1') return;
        const seed = state === 'seed' || call('mode') === 'empty';
        entries.sort(([a], [b]) => (a === global) - (b === global));
        for (const [name, value] of entries) call('archive', name, value);
        if (seed) {
            localStorage.setItem(marker, 'seed');
            for (const [name, value] of entries) call('seed', name, value);
        }
        localStorage.setItem(marker, '1');
    }

    if (typeof sm.saveZip !== 'function') {
        const file = id => {
            if (!Number.isInteger(id) || id < -1 || id > 9999) throw new Error('Unsupported MV save slot');
            return (id === -1 ? 'config' : id === 0 ? 'global' : 'file' + id) + '.rpgsave';
        };
        const encode = data => LZString.compressToBase64(data);
        const decode = data => data === null ? null : LZString.decompressFromBase64(data);
        let ready = false;
        function prepare() {
            if (ready) return;
            if (localStorage.getItem(marker) !== '1') {
                const entries = [];
                for (let i = 0; i < localStorage.length; i++) {
                    const key = localStorage.key(i);
                    const slot = /^RPG File([1-9][0-9]{0,3})$/.exec(key);
                    // Stock MV's webStorageKey treats a string argument as a File suffix.
                    const drill = /^RPG (?:FileRPG |RPG )?(drill_global[A-Za-z0-9_]{0,40})$/.exec(key);
                    const name = slot ? file(Number(slot[1])) : drill ? drill[1] + '.rpgsave' :
                        key === 'RPG Global' ? file(0) : key === 'RPG Config' ? file(-1) : null;
                    const value = name && localStorage.getItem(key);
                    if (value) entries.push([name, value]);
                }
                migrate(entries, file(0));
            }
            ready = true;
        }
        // Override the browser storage backend, not Utils.isNwjs() or isLocalMode().
        sm.saveToWebStorage = function(id, json) { prepare(); call('write', file(id), encode(json)); };
        // MV repeatedly parses the global index and probes *every* slot for each row.
        // Share only immutable JSON + existence flags during this synchronous pass;
        // keep engine/plugin filtering, fresh parsed objects and actual save reads intact.
        let refresh = false;
        sm.loadFromWebStorage = function(id) {
            prepare();
            if (id !== 0) return decode(read(file(id)));
            if (!batch) {
                const [raw, ids] = JSON.parse(call('mvIndex', refresh ? 'refresh' : ''));
                const current = {json: decode(raw), ids: new Set(ids)};
                refresh = false;
                batch = current;
                Promise.resolve().then(() => { if (batch === current) batch = null; });
            }
            return batch.json;
        };
        sm.webStorageExists = function(id) {
            prepare();
            const name = file(id);
            if (batch && id > 0 && !batch.ids.has(-id)) return batch.ids.has(id);
            return !!call('exists', name);
        };
        const backups = new Map();
        const written = new Set();
        let inManualSave = false;
        const write = sm.saveToWebStorage;
        sm.saveToWebStorage = function(id, json) {
            write.call(this, id, json);
            if (inManualSave) written.add(id);
        };
        sm.removeWebStorage = function(id) {
            // Stock MV calls remove before restore even when backup/write failed. Do not remove a disk save in that case.
            if (!inManualSave || (written.has(id) && !backups.get(id))) { prepare(); call('remove', file(id)); }
        };
        sm.backup = function(id) { prepare(); backups.set(id, read(file(id))); };
        sm.backupExists = function(id) { return !!backups.get(id); };
        sm.cleanBackup = function(id) { backups.delete(id); };
        sm.loadFromWebStorageBackup = function(id) { return decode(backups.get(id) || null); };
        sm.restoreBackup = function(id) {
            const value = backups.get(id);
            if (value && (!inManualSave || written.has(id))) call('write', file(id), value);
            backups.delete(id);
        };
        // Time the menu transition separately from deserializing an actual save.
        if (window.SceneManager && SceneManager.goto && SceneManager.onSceneStart) {
            const go = SceneManager.goto, start = SceneManager.onSceneStart;
            SceneManager.goto = function(scene) {
                if (scene && (scene === window.Scene_Load || scene === window.Scene_Save)) {
                    batch = null;
                    refresh = true;
                }
                opening = scene && scene === window.Scene_Load ? {time: performance.now(), calls: 0} : null;
                return go.apply(this, arguments);
            };
            SceneManager.onSceneStart = function() {
                const result = start.apply(this, arguments);
                if (opening && this._scene instanceof Scene_Load) {
                    console.log('Diffcut MV Scene_Load ms=' + Math.round(performance.now() - opening.time) + ' bridge=' + opening.calls);
                    opening = null;
                }
                return result;
            };
        }
        const loadGame = DataManager.loadGame;
        DataManager.loadGame = function(id) {
            const start = performance.now();
            try { return loadGame.apply(this, arguments); }
            finally { console.info('Diffcut MV loadGame ms=' + Math.round(performance.now() - start)); }
        };
        const saveGame = DataManager.saveGame;
        DataManager.saveGame = function(id) {
            inManualSave = true;
            try { return saveGame.apply(this, arguments); }
            finally { inManualSave = false; written.clear(); backups.delete(id); }
        };
        // Match NW.js local save-list semantics for linked files, including versioned titles.
        // An index entry alone is insufficient: the corresponding file must actually exist.
        DataManager.isThisGameFile = function(id) {
            const index = this.loadGlobalInfo();
            return !!(index && index[id] && sm.exists(id));
        };
        function drillFile(set) {
            if (set && set.url_type === '当前游戏根目录' && /^save\/?$/.test(set.url_path) &&
                set.suffix === 'rpgsave' && drillName.test(set.name)) return set.name + '.rpgsave';
            return null;
        }
        // Called immediately after the real plugin defines its two browser backend methods.
        window.DiffcutLinkDrill = () => {
            const save = sm.drill_COGS_saveToWebStorage;
            const load = sm.drill_COGS_loadFromWebStorage;
            sm.drill_COGS_saveToWebStorage = function(set, json) {
                const name = drillFile(set);
                if (!name) return save.apply(this, arguments);
                prepare(); call('write', name, encode(json));
            };
            sm.drill_COGS_loadFromWebStorage = function(set) {
                const name = drillFile(set);
                if (!name) return load.apply(this, arguments);
                prepare(); return decode(read(name));
            };
        };
        return;
    }

    const mzName = /^[A-Za-z0-9][A-Za-z0-9_-]{0,63}$/;
    const file = name => {
        if (typeof name !== 'string' || !mzName.test(name)) throw new Error('Unsupported MZ save name');
        return name + '.rmmzsave';
    };
    let startup;
    function prepare() {
        if (!startup) startup = Promise.resolve().then(async () => {
            if (localStorage.getItem(marker) === '1') return;
            const prefix = sm.forageKey('');
            const entries = [];
            for (const key of await localforage.keys()) {
                if (!key.startsWith(prefix)) continue;
                const name = key.slice(prefix.length);
                if (!mzName.test(name) || key === sm.forageTestKey()) continue;
                const value = await localforage.getItem(key);
                if (typeof value === 'string' && value) entries.push([file(name), value]);
            }
            migrate(entries, file('global'));
        }).catch(error => { startup = null; throw error; });
        return startup;
    }
    // Boot invokes updateForageKeys before System.json exists. Migrate on first actual config/global load instead.
    sm.updateForageKeys = function() { this._forageKeysUpdated = true; return Promise.resolve(0); };
    async function writeFile(name, zip) {
        const entry = file(name);
        let answer;
        if (typeof bridge.writeAsync === 'function') {
            answer = await bridge.writeAsync(entry, zip);
        } else if (typeof bridge.startWrite === 'function') {
            const id = bridge.startWrite(entry, zip);
            if (!id) throw new Error('Diffcut: save worker busy');
            do {
                await new Promise(resolve => setTimeout(resolve, 32));
                answer = bridge.writeStatus(id);
            } while (answer === '');
        } else {
            answer = call('write', entry, zip);
        }
        if (answer !== '+') throw new Error('Diffcut: save directory operation failed');
        return answer;
    }

    // Serialize physical operations and entire payload/index pairs separately. A
    // failed job rejects its own caller, not the queue behind it. Capture state at
    // request time: an earlier autosave may still be flushing when the map changes.
    let pending = 0, saving = 0, saveFailed = false;
    window.DiffcutSaveState = () => pending ? 1 : saveFailed ? -1 : 0;
    function serial() {
        let tail;
        const enqueue = task => {
            pending++;
            // Start the first async task inline so saveObject snapshots live game
            // objects before the engine can mutate them again in the same frame.
            const result = tail ? tail.then(task) : task();
            const done = () => { pending--; if (tail === marker) tail = null; };
            const marker = tail = result.then(done, done);
            return result;
        };
        enqueue.idle = () => tail || Promise.resolve();
        return enqueue;
    }
    const io = serial(), game = serial();
    sm.saveToForage = (name, zip) => io(async () => { await prepare(); return writeFile(name, zip); });
    sm.loadFromForage = name => game.idle().then(() => io(async () => {
        await prepare(); return read(file(name));
    }));
    sm.forageExists = function(name) { return !!call('exists', file(name)); };
    sm.removeForage = name => game.idle().then(() => io(async () => {
        await prepare(); return call('remove', file(name));
    }));
    // Wait for both payload and global index before reporting success. Stock MZ does not await the latter.
    DataManager.saveGlobalInfo = function() { return sm.saveObject('global', this._globalInfo); };
    DataManager.saveGame = function(id) {
        const name = this.makeSavename(id);
        let contents = this.makeSaveContents();
        const info = this.makeSavefileInfo();
        if (saving) contents = JsonEx.makeDeepCopy(contents);
        saving++;
        return game(async () => {
            try {
                await sm.saveObject(name, contents);
                const previous = this._globalInfo[id];
                this._globalInfo[id] = info;
                try { await this.saveGlobalInfo(); }
                catch (error) { this._globalInfo[id] = previous; throw error; }
                saveFailed = false;
                return 0;
            } catch (error) {
                saveFailed = true;
                throw error;
            } finally { saving--; }
        });
    };
})();
