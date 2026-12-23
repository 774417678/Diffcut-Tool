/* Diffcut in-game modification helpers for RPG Maker MV/MZ.
   Injected into the managers script; the native ToolsPanel calls these. */
(function () {
    'use strict';
    if (window.DiffcutTools) return;

    var speed = 1, noclip = false, patched = false;
    function patch() {
        if (patched) return;
        patched = true;
        try {
            if (window.SceneManager && SceneManager.updateMain) {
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
            }
            if (window.Game_Player) {
                var canPass = Game_Player.prototype.canPass;
                Game_Player.prototype.canPass = function (x, y, d) {
                    return noclip ? true : canPass.call(this, x, y, d);
                };
            }
        } catch (e) { }
    }
    setTimeout(patch, 100);


    function mapList() {
        if (!window.$dataMapInfos) return null;
        var infos = $dataMapInfos, parents = {}, out = [];
        for (var i = 1; i < infos.length; i++) if (infos[i] && infos[i].parent) parents[infos[i].parent] = true;
        for (var j = 1; j < infos.length; j++) {
            var info = infos[j];
            if (info && info.name && !parents[j]) out.push({ id: j, name: info.name });
        }
        return out;
    }
    function battle(win) {
        if (!window.SceneManager || !SceneManager._scene) return '尚未进入游戏';
        if (!window.Scene_Battle || !(SceneManager._scene instanceof Scene_Battle)) return '当前不在战斗';
        try {
        if (win) {
            $gameTroop.members().forEach(function (enemy) { enemy.die(); });
            try { BattleManager.processVictory(); } catch (e) { }
            return '已击倒全部敌人';
        }
        $gameParty.members().forEach(function (actor) { actor.die(); });
        try { BattleManager.processDefeat(); } catch (e) { }
        return '已击倒我方全员';
        } catch (e) { return '出错：' + e; }
    }

    window.DiffcutTools = {
        setSpeed: function (n) {
            patch();
            speed = Math.min(16, Math.max(1, Number(n) || 1));
            return speed;
        },
        setNoclip: function (on) { patch(); noclip = !!on; return noclip; },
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
