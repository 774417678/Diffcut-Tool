// Local, display-only RPG Maker MV/MZ translation. No game data or save writes.
(function () {
    'use strict';
    var fs = require('fs'), path = require('path');
    var own = Object.prototype.hasOwnProperty;
    var marker = 'lastLoadedTrsFile', override = 'diffcut-translation.json';

    function read(root, name, limit) {
        var file = path.join(root, name), stat = fs.lstatSync(file);
        if (!stat.isFile() || stat.isSymbolicLink() || stat.size > limit) throw Error('Invalid translation file');
        return fs.readFileSync(file, 'utf8').replace(/^\uFEFF/, '');
    }

    function load(root) {
        if (fs.existsSync(path.join(root, 'diffcut-translation.off'))) return null;
        var name = override;
        if (!fs.existsSync(path.join(root, name))) {
            name = fs.existsSync(path.join(root, marker)) ? read(root, marker, 1024).trim() : 'ManualTransFile.json';
        }
        // A movable game can select a sibling JSON file, never an absolute path or a stream.
        if (!/^[^\x00-\x1f<>:"/\\|?*]+\.json$/i.test(name) ||
            /^(?:package|trans_progress|\.diffcut-nw)\.json$/i.test(name) ||
            /^(?:con|aux|nul|prn|com[1-9]|lpt[1-9])\./i.test(name)) return null;
        var data = JSON.parse(read(root, name, 32 * 1024 * 1024));
        if (!data || Array.isArray(data) || typeof data !== 'object') return null;
        var table = Object.create(null), count = 0;
        Object.keys(data).forEach(function (key) {
            var val = data[key];
            if (typeof val !== 'string' || !key.trim() || !val.trim() || key === val ||
                /[\x00-\x08\x0b-\x1f\ufffd]/.test(val.replace(/\r\n/g, '\n'))) return;
            // Never introduce or drop engine/plugin escape sequences or format arguments.
            if (controls(key) !== controls(val)) return;
            table[key.replace(/\r\n/g, '\n')] = val.replace(/\r\n/g, '\n');
            count++;
        });
        return count ? {name: name, count: count, translate: translator(table)} : null;
    }

    function controls(text) {
        return (text.match(/\\(?:[a-z]+(?:\[[^\]\r\n]*\])?|[\s\S]?)|%\d+/ig) || []).join('\x00');
    }

    function translator(table) {
        function lookup(s) {
            if (own.call(table, s)) return table[s];
            var key = s.trim();
            if (key && key !== s && own.call(table, key)) {
                var start = s.indexOf(key);
                return s.slice(0, start) + table[key] + s.slice(start + key.length);
            }
            return null;
        }
        function piece(s) {
            var hit = lookup(s);
            if (hit !== null) return hit;
            var quoted = /^(\s*["「『“])([\s\S]+?)(["」』”]\s*)$/.exec(s);
            if (quoted && (hit = lookup(quoted[2])) !== null) return quoted[1] + hit + quoted[3];
            return s;
        }
        function line(s) {
            var hit = piece(s);
            if (hit !== s) return hit;
            // MTool exports often split parentheses, colons and RPG Maker controls.
            // Keep delimiters intact, never do arbitrary substring replacement.
            return s.split(/(\\(?:[a-z]+(?:\[[^\]]*\])?|.)|%\d+|<[^>]*>|[()[\]{}:])/ig)
                .map(function (part, i) { return i % 2 ? part : piece(part); }).join('');
        }
        return function (s) {
            if (typeof s !== 'string' || !s || /[\x00\x1b]/.test(s)) return s;
            var normalized = s.replace(/\r\n/g, '\n');
            var hit = piece(normalized);
            if (hit !== normalized) return hit;
            var translated = s.replace(/[^\r\n]+/g, line);
            return translated !== s && controls(translated) !== controls(s) ? s : translated;
        };
    }

    function install(win, dict) {
        if (!dict || !win.Window_Base || win.DiffcutTranslation) return;
        var base = win.Window_Base.prototype, drawing = false;
        function wrap(proto, method, direct) {
            var original = proto[method];
            if (typeof original !== 'function') return;
            proto[method] = function (text) {
                if (drawing || (direct && typeof text === 'string' && text.length <= 1)) {
                    return original.apply(this, arguments);
                }
                drawing = true;
                try {
                    if (arguments.length) arguments[0] = dict.translate(text);
                    return original.apply(this, arguments);
                } finally { drawing = false; }
            };
        }
        // Resolve dynamic name boxes (e.g. \\N[1]) without changing Game_Actor.name or saves.
        ['actorName', 'partyMemberName'].forEach(function (method) {
            var original = base[method];
            if (typeof original !== 'function') return;
            base[method] = function () {
                return dict.translate(original.apply(this, arguments));
            };
        });
        wrap(base, 'convertEscapeCharacters'); // messages, choices, help and name boxes
        wrap(base, 'drawText');
        wrap(base, 'textWidth');
        if (win.Bitmap) {
            wrap(win.Bitmap.prototype, 'drawText', true);
            wrap(win.Bitmap.prototype, 'measureTextWidth', true);
        }
        // MZ flushes already converted text in chunks; never translate those twice.
        var flush = base.flushTextState;
        if (flush) base.flushTextState = function () {
            var prev = drawing;
            drawing = true;
            try { return flush.apply(this, arguments); } finally { drawing = prev; }
        };
        win.DiffcutTranslation = {file: dict.name, entries: dict.count};
    }

    if (typeof window === 'undefined') {
        module.exports = {load: load, install: install};
    } else {
        // Standard MV and MZ finish loading engine and plugins before window.load.
        window.addEventListener('load', function () {
            try {
                var root = process.env.DIFFCUT_NW_ROOT || path.dirname(process.execPath);
                install(window, load(root));
            } catch (err) { console.warn('Diffcut: translation unavailable, using original text.'); }
        }, true);
    }
})();
