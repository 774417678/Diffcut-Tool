/* Minimal NW.js surface for package.nw games running in Chromium WebView.
 * Android has no official NW.js runtime; this lets ordinary NW.js games keep
 * using their relative browser assets. Node-only modules stay unavailable. */
(function () {
    if (typeof window === 'undefined') return;
    var path = {
        sep: '/',
        delimiter: ':',
        normalize: function (p) {
            var out = [];
            String(p).replace(/\\/g, '/').split('/').forEach(function (part) {
                if (!part || part === '.') return;
                if (part === '..') out.pop(); else out.push(part);
            });
            return out.join('/') || '.';
        },
        join: function () {
            return path.normalize(Array.prototype.slice.call(arguments).join('/'));
        },
        dirname: function (p) {
            var s = String(p).replace(/\\/g, '/');
            var i = s.lastIndexOf('/');
            if (i < 0) return '.';
            if (i === 0) return '/';
            return s.slice(0, i);
        },
        basename: function (p) {
            var s = String(p).replace(/\\/g, '/');
            return s.slice(s.lastIndexOf('/') + 1);
        },
        resolve: function () {
            var parts = Array.prototype.slice.call(arguments);
            var base = '';
            parts.forEach(function (p) {
                if (String(p).charAt(0) === '/') base = '';
                base = path.join(base, String(p));
            });
            return '/' + base.replace(/^\//, '');
        }
    };
    var unavailable = function (name) {
        var error = new Error('Diffcut: Node module unavailable on Android: ' + name);
        error.code = 'MODULE_NOT_FOUND';
        return error;
    };
    var fs = {
        existsSync: function () { return false; },
        readFileSync: function () { throw unavailable('fs'); },
        writeFileSync: function () { throw unavailable('fs'); },
        appendFileSync: function () { throw unavailable('fs'); },
        mkdirSync: function () {},
        statSync: function () { throw unavailable('fs'); },
        unlinkSync: function () {},
        renameSync: function () {}
    };
    var nw = {
        App: { argv: [], manifest: { name: '' }, quit: function () {} },
        Window: {
            get: function () {
                return {
                    on: function () {},
                    evalNWBin: function () { return false; },
                    showDevTools: function () {},
                    closeDevTools: function () {},
                    close: function () {}
                };
            }
        },
        Shell: { openExternal: function () {} }
    };
    if (typeof window.process === 'undefined') {
        window.process = { platform: 'win32', argv: [], env: {}, execPath: '', cwd: function () { return ''; }, mainModule: { filename: '' } };
    }
    if (typeof window.nw === 'undefined') window.nw = nw;
    if (typeof window.require === 'undefined') {
        window.require = function (name) {
            if (name === 'path') return path;
            if (name === 'fs') return fs;
            if (name === 'nw.gui' || name === 'nw') return window.nw;
            throw unavailable(name);
        };
    }
})();
