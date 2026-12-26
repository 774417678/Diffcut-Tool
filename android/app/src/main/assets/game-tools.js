/* Diffcut in-game modification helpers for RPG Maker MV/MZ.
   Injected into the managers script; the native ToolsPanel calls these. */
(function () {
    'use strict';
    if (window.DiffcutTools) return;

    var speed = 1, noclip = false, speedPatched = false, noclipPatched = false;
    var clickToMove = true, clickToMovePatched = false;
    function installClickToMove(on) {
        if (clickToMovePatched) return true;
        var proto = window.Scene_Map && Scene_Map.prototype;
        if (!proto || typeof proto.processMapTouch !== 'function') return false;
        var processMapTouch = proto.processMapTouch;
        proto.processMapTouch = function () {
            if (!clickToMove) { this._touchCount = 0; return; }
            return processMapTouch.apply(this, arguments);
        };
        clickToMove = !!on;
        clickToMovePatched = true;
        return true;
    }
    function setClickToMove(on) {
        if (!clickToMovePatched) return null;
        on = !!on;
        if (on !== clickToMove && window.SceneManager && SceneManager._scene instanceof Scene_Map) {
            SceneManager._scene._touchCount = 0;
            if (!on && window.$gameTemp && typeof $gameTemp.clearDestination === 'function') {
                $gameTemp.clearDestination();
            }
        }
        clickToMove = on;
        return clickToMove;
    }
    function patchSpeed() {
        if (speedPatched || !window.SceneManager || typeof SceneManager.updateMain !== 'function') return;
        speedPatched = true;
        try {
            var updateMain = SceneManager.updateMain;
            SceneManager.updateMain = function () {
                if (typeof this._accumulator === 'number' && this._deltaTime > 0) {
                    // Fixed-timestep loop (e.g. high refresh rate fixes): scale the step.
                    var step = this._deltaTime;
                    this._deltaTime = step / speed;
                    try { updateMain.call(this); } finally { this._deltaTime = step; }
                } else {
                    updateMain.call(this);
                    for (var i = 1; i < speed; i++) this.updateScene();
                }
            };
        } catch (e) { speedPatched = false; }
    }
    function patchNoclip() {
        if (noclipPatched || !window.Game_Player || !Game_Player.prototype) return;
        if (typeof Game_Player.prototype.canPass !== 'function') return;
        noclipPatched = true;
        try {
            var canPass = Game_Player.prototype.canPass;
            Game_Player.prototype.canPass = function (x, y, d) {
                return noclip || canPass.apply(this, arguments);
            };
        } catch (e) { noclipPatched = false; }
    }
    function patch() {
        patchSpeed();
        patchNoclip();
    }
    setTimeout(patch, 100);


    function mapList() {
        if (!window.$dataMapInfos) return null;
        var infos = $dataMapInfos, out = [];
        function fullName(index) {
            var parts = [], seen = {}, info = infos[index], depth = 0;
            while (info && depth++ < 64) {
                if (seen[index]) break;
                seen[index] = true;
                if (info.name) parts.unshift(info.name);
                var parent = info.parentId != null ? info.parentId : info.parent;
                if (!Number.isInteger(parent) || parent <= 0 || parent >= infos.length || !infos[parent]) break;
                index = parent;
                info = infos[parent];
            }
            return parts.join(' / ');
        }
        for (var j = 1; j < infos.length; j++) {
            var info = infos[j];
            if (info && info.name) out.push({ id: j, name: fullName(j) });
        }
        return out;
    }
    function battle(win) {
        if (!window.SceneManager || !SceneManager._scene) return '尚未进入游戏';
        if (!window.Scene_Battle || !(SceneManager._scene instanceof Scene_Battle)) return '当前不在战斗';
        try {
        if (!window.BattleManager || typeof BattleManager[win ? 'processVictory' : 'processDefeat'] !== 'function')
            return '当前战斗系统不支持此操作';
        if (win) {
            $gameTroop.members().forEach(function (enemy) { enemy.die(); });
            BattleManager.processVictory();
            return '已击倒全部敌人';
        }
        $gameParty.members().forEach(function (actor) { actor.die(); });
        BattleManager.processDefeat();
        return '已击倒我方全员';
        } catch (e) { return '出错：' + e; }
    }

    window.DiffcutTools = {
        installClickToMove: installClickToMove,
        getClickToMove: function () { return clickToMovePatched ? clickToMove : null; },
        setClickToMove: setClickToMove,
        setSpeed: function (n) {
            speed = Math.min(16, Math.max(1, Number(n) || 1));
            patch();
            return speed;
        },
        setNoclip: function (on) { noclip = !!on; patch(); return noclip; },
        maps: mapList,
        battle: battle,
        teleport: function (id, x, y) {
            if (!window.$gamePlayer || !window.$dataMapInfos) return '尚未进入游戏';
            id = Number(id);
            if (!(id > 0) || !$dataMapInfos[id]) return '没有该地图';
            $gamePlayer.reserveTransfer(id, Number(x) || 0, Number(y) || 0, 2, 0);
            return '传送已排队：' + id + ' (' + x + ',' + y + ')';
        }
    };
})();
