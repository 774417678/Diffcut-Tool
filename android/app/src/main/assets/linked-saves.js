(() => {
    'use strict';
    const bridge = window.DiffcutSaveFiles;
    if (!bridge || !window.StorageManager) return;
    const sm = StorageManager;
    const call = (op, name = '', value = '') => {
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
        sm.loadFromWebStorage = function(id) { prepare(); return decode(read(file(id))); };
        sm.webStorageExists = function(id) { prepare(); return !!call('exists', file(id)); };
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
    sm.saveToForage = function(name, zip) { return prepare().then(() => call('write', file(name), zip)); };
    sm.loadFromForage = function(name) { return prepare().then(() => read(file(name))); };
    sm.forageExists = function(name) { return !!call('exists', file(name)); };
    sm.removeForage = function(name) { return prepare().then(() => call('remove', file(name))); };
    // Wait for both payload and global index before reporting success. Stock MZ does not await the latter.
    DataManager.saveGlobalInfo = function() { return sm.saveObject('global', this._globalInfo); };
    DataManager.saveGame = function(id) {
        const contents = this.makeSaveContents();
        return sm.saveObject(this.makeSavename(id), contents).then(() => {
            const previous = this._globalInfo[id];
            this._globalInfo[id] = this.makeSavefileInfo();
            return this.saveGlobalInfo().then(() => 0, error => {
                this._globalInfo[id] = previous;
                throw error;
            });
        });
    };
})();
