const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const code = fs.readFileSync(__dirname + '/../android/app/src/main/assets/game-tools.js', 'utf8');

for (const initiallyOn of [true, false]) {
    let destination = null, clears = 0, menuTaps = 0, movesByKey = 0;
    const ctx = {setTimeout() {}, SceneManager:{},
        TouchInput:{isTriggered:() => true},
        $gameTemp:{clearDestination(){ clears++; destination = null; }}};
    ctx.window = ctx;
    vm.createContext(ctx);
    // Managers run before scenes. An unsupported or not-yet-loaded engine is not reported as enabled.
    vm.runInContext(code, ctx);
    const tools = ctx.DiffcutTools;
    assert.equal(tools.getClickToMove(), null);
    assert.equal(tools.installClickToMove(initiallyOn), false);
    ctx.Scene_Map = class {
        processMapTouch(x, y) {
            this._touchCount = 1;
            if (ctx.TouchInput.isTriggered()) destination = [x,y];
            return 'original';
        }
        tapMenu() { if (ctx.TouchInput.isTriggered()) menuTaps++; }
        moveByInput() { movesByKey++; }
    };
    assert.equal(tools.installClickToMove(initiallyOn), true);
    assert.equal(tools.getClickToMove(), initiallyOn);
    // A normal plugin aliases the already-installed method and still sees the live switch.
    const alias = ctx.Scene_Map.prototype.processMapTouch;
    ctx.Scene_Map.prototype.processMapTouch = function () { return alias.apply(this, arguments); };
    const map = ctx.SceneManager._scene = new ctx.Scene_Map();
    assert.equal(map.processMapTouch(8, 4), initiallyOn ? 'original' : undefined);
    assert.deepEqual(destination, initiallyOn ? [8,4] : null);
    assert.equal(tools.setClickToMove(false), false);
    assert.equal(clears, initiallyOn ? 1 : 0);
    assert.equal(destination, null);
    assert.equal(map._touchCount, 0);
    map.processMapTouch(1, 2);map.tapMenu();map.moveByInput();
    assert.equal(destination, null);
    assert.equal(menuTaps, 1);assert.equal(movesByKey, 1);
    assert.equal(tools.installClickToMove(true), true);
    assert.equal(tools.getClickToMove(), false); // Repeated installation must not reset the setting.
    assert.equal(tools.setClickToMove(true), true);
    assert.equal(map.processMapTouch(3, 9), 'original');
    assert.deepEqual(destination, [3,9]);
    const next = ctx.SceneManager._scene = new ctx.Scene_Map();
    tools.setClickToMove(false);
    next.processMapTouch(4, 6);
    assert.equal(destination, null);
}
console.log('Map touch gate: startup, plug-in alias, toggle, new map, menu and keyboard isolation passed');
