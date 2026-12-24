const assert = require('assert');
const fs = require('fs');
const path = require('path');
const vm = require('vm');

const src = fs.readFileSync(path.join(__dirname, '../android/app/src/main/assets/game-tools.js'), 'utf8');

function load(infos, deferTimeout) {
    const ctx = { $dataMapInfos: infos, setTimeout: deferTimeout ? fn => { ctx.tick = fn; } : fn => fn() };
    ctx.window = ctx;
    vm.createContext(ctx);
    vm.runInContext(src, ctx);
    return ctx;
}

const nested = [null,
    { id: 1, name: 'Town', parentId: 0 },
    { id: 2, name: 'Shop', parentId: 1 },
    { id: 3, name: 'Inn', parentId: 1 },
    { id: 4, name: 'Cave', parentId: 0 },
    { id: 5, name: 'Cave B1', parentId: 4 },
    { id: 6, name: 'Castle', parentId: 0 },
];
assert.strictEqual(JSON.stringify(load(nested).DiffcutTools.maps()), JSON.stringify([
    { id: 1, name: 'Town' },
    { id: 2, name: 'Town / Shop' },
    { id: 3, name: 'Town / Inn' },
    { id: 4, name: 'Cave' },
    { id: 5, name: 'Cave / Cave B1' },
    { id: 6, name: 'Castle' },
]));
assert.strictEqual(load(null).DiffcutTools.maps(), null);

// Script loads before Game_Player / SceneManager exist; later calls must still patch.
const late = load([null, { id: 1, name: 'Town', parentId: 0 }], true);
let updates = 0;
late.SceneManager = { updateMain() { updates++; }, updateScene() { updates += 10; } };
late.Game_Player = function () {};
late.Game_Player.prototype.canPass = function () { return false; };
assert.strictEqual(late.DiffcutTools.setNoclip(true), true);
late.$gameMap = {
    roundXWithDirection: x => x,
    roundYWithDirection: y => y + 1,
    isValid: (x, y) => x >= 0 && y >= 0 && x < 5 && y < 5
};
const player = new late.Game_Player();
assert.strictEqual(player.canPass(0, 4, 2), true);
assert.strictEqual(player.canPass(0, 3, 2), true);
late.DiffcutTools.setNoclip(false);
assert.strictEqual(player.canPass(0, 4, 2), false);
assert.strictEqual(player.canPass(0, 3, 2), false);
late.Scene_Battle = function () {};
late.SceneManager._scene = new late.Scene_Battle();
late.$gameTroop = { members: () => [] };
late.BattleManager = { processVictory() { throw Error('plugin failure'); } };
assert.match(late.DiffcutTools.battle(true), /plugin failure/);
assert.strictEqual(late.DiffcutTools.setSpeed(3), 3);
late.SceneManager.updateMain.call(late.SceneManager);
assert.strictEqual(updates, 21);
console.log('game-tools tests passed');
