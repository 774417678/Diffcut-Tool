"""Checks for the Android Diffcut Tool-managed auto-save feature."""
from pathlib import Path
import unittest


ROOT = Path(__file__).resolve().parents[1]
JAVA = ROOT / 'android/app/src/main/java/io/diffcut/mobile'
ASSETS = ROOT / 'android/app/src/main/assets'


class AutoSaveTests(unittest.TestCase):
    def test_storage_bridge_uses_utf8_write_limit_and_read_stream_limit(self):
        source = (JAVA / 'AutoSaveStore.java').read_text('utf-8')
        self.assertIn('byte[] bytes=data.getBytes(StandardCharsets.UTF_8)', source)
        self.assertIn('bytes.length>16*1024*1024', source)
        self.assertIn('out.size()>32*1024*1024-n', source)

    def test_tools_panel_rows_and_order(self):
        panel = (JAVA / 'ToolsPanel.java').read_text('utf-8')
        first = panel.index('row("自动存档（间隔分钟 / 数量上限）"')
        second = panel.index('row("载入自动存档"')
        maps = panel.index('row("地图操作 · 仅影响点击地面寻路"')
        self.assertLess(first, second)
        self.assertLess(second, maps)
        self.assertIn('CheckBox autoSave', panel)
        self.assertIn('EditText autoSaveMinutes', panel)
        self.assertIn('Spinner autoSaveSelect', panel)
        self.assertIn('button("载入"', panel)
        self.assertIn('loadAutoSave(', panel)
        self.assertIn('1-1440', panel)

    def test_snapshots_use_dttool_directory_not_game_storage(self):
        tools = (ASSETS / 'game-tools.js').read_text('utf-8')
        self.assertIn('DiffcutAutoSave', tools)
        self.assertIn('DataManager.makeSaveContents', tools)
        self.assertIn('JsonEx.stringify', tools)
        self.assertIn('JsonEx.parse', tools)
        self.assertIn('function loadAutoSave', tools)
        self.assertNotIn('DataManager.saveGame(0)', tools)
        store = (JAVA / 'AutoSaveStore.java').read_text('utf-8')
        self.assertIn('DTAutoSave', store)
        self.assertIn('tree.treeUri()', store)
        self.assertIn('tree.folderId()', store)
        self.assertIn('getInt("autosave."+gameId+".limit",20)', store)
        self.assertIn('@JavascriptInterface', store)

    def test_bridges_and_persistence(self):
        player = (JAVA / 'PlayerActivity.java').read_text('utf-8')
        self.assertIn('autosave."+id+".enabled",true', player)
        self.assertIn('web.addJavascriptInterface(autoSaves,"DiffcutAutoSave")', player)
        self.assertIn('client.autoSaveEnabled=autoSaveEnabled()', player)
        origin = (JAVA / 'GameOrigin.java').read_text('utf-8')
        self.assertIn('/__dt/autosave', origin)
        self.assertIn('autoSave.access', origin)
        bridge = (ASSETS / 'gecko-bridge.js').read_text('utf-8')
        self.assertIn('window.DiffcutAutoSave', bridge)
        client = (JAVA / 'GameClient.java').read_text('utf-8')
        self.assertIn('DiffcutTools.setAutoSave(', client)
        self.assertIn('autoSaveEnabled=true', client)


if __name__ == '__main__':
    unittest.main()
