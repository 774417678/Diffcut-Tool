'use strict';
const fs = require('fs'), path = require('path'), assert = require('assert');
const bridge = require('../app/rpg/translation-bridge.js');
const dir = process.argv[2];
const file = name => path.join(dir, name);
const put = (name, text) => fs.writeFileSync(file(name), text);
const marker = 'lastLoadedTrsFile', override = 'diffcut-translation.json';
put('ManualTransFile.json', '{"Save":"Save", "Yes":""}');
assert.strictEqual(bridge.load(dir), null);
put('ManualTransFile.json', '{"Save":"fallback"}');
assert.strictEqual(bridge.load(dir).translate('Save'), 'fallback');
put(marker, '\ufeff测试.json\r\n');
put('测试.json', '\ufeff' + JSON.stringify({
    Save: '保存', '保存': 'twice', 'A\nB': '段落', A: '甲', B: '乙',
    'Select': '选择', 'change later': '稍后修改', 'Yes': '是', 'Unknown': '',
    'Unsafe': '\\V[2]', 'Try %1': 'changed', 'Ctrl\\C[2]': 'oops\\C[3]',
    'Item %1': '物品 %1', 'Invalid': 12, 'constructor': '构造', 'No': '否'
}));
const dict = bridge.load(dir), t = dict.translate;
assert.strictEqual(t('A\r\nB'), '段落');
assert.strictEqual(t('"A\nB"'), '"段落"');
assert.strictEqual(t('A\nYes'), '甲\n是');
assert.strictEqual(t('Select (change later).'), '选择 (稍后修改).');
assert.strictEqual(t('"Yes"'), '"是"');
assert.strictEqual(t('  Save  '), '  保存  ');
assert.strictEqual(t('\\C[2]Save\\C[0] [\\V[1]]'), '\\C[2]保存\\C[0] [\\V[1]]');
assert.strictEqual(t('Item %1'), '物品 %1');
assert.strictEqual(t('constructor'), '构造');
for (const s of ['Unknown', 'Unknown Save', 'Unsafe', 'Try %1', 'Ctrl\\C[2]', 'Invalid', 'toString', '__proto__', 0, null]) {
    assert.strictEqual(t(s), s);
}
function Bitmap() {}
Bitmap.prototype.drawText = s => s;
Bitmap.prototype.measureTextWidth = s => s.length;
function Window() { this.contents = new Bitmap(); }
Window.prototype.drawText = function(s) { return this.contents.drawText(s); };
Window.prototype.textWidth = function(s) { return this.contents.measureTextWidth(s); };
Window.prototype.actorName = () => 'Save';
Window.prototype.convertEscapeCharacters = function(s) { return s.replace('\\V[1]', '12').replace('\\N[1]', this.actorName(1)); };
Window.prototype.flushTextState = function(s) { return this.contents.drawText(s); };
const win = {Window_Base: Window, Bitmap: Bitmap};
bridge.install(win, dict);
bridge.install(win, dict);
const ui = new Window();
assert.strictEqual(ui.convertEscapeCharacters('\\N[1]'), '保存');
assert.strictEqual(ui.drawText('Save'), '保存');
assert.strictEqual(ui.textWidth('Save'), 2);
assert.strictEqual(ui.flushTextState('保存'), '保存');
assert.strictEqual(ui.convertEscapeCharacters('Yes\\V[1]'), '是12');
assert.strictEqual(ui.contents.drawText('A'), 'A'); // MV per-character drawing
put(override, '{"Save":"override"}');
assert.strictEqual(bridge.load(dir).translate('Save'), 'override');
put('diffcut-translation.off', '');
assert.strictEqual(bridge.load(dir), null);
fs.unlinkSync(file('diffcut-translation.off'));
fs.unlinkSync(file(override));
for (const s of ['../other.json', '..\\other.json', 'C:\\outside.json', 'a:b.json', 'package.json', 'trans_progress.json', 'nul.json']) {
    put(marker, s);
    assert.strictEqual(bridge.load(dir), null);
}
put(marker, 'bad.json');
put('bad.json', '[]');
assert.strictEqual(bridge.load(dir), null);
// The renderer must still boot with corrupt or missing data.
const source = fs.readFileSync(require.resolve('../app/rpg/translation-bridge.js'), 'utf8');
for (const bad of ['{', null]) {
    if (bad) put('bad.json', bad); else fs.unlinkSync(file('bad.json'));
    const window = {Window_Base: Window, addEventListener: (_, fn) => fn()};
    require('vm').runInNewContext(source, {require, window, process: {env: {DIFFCUT_NW_ROOT:dir}}});
    assert.strictEqual(window.DiffcutTranslation, undefined);
}
