"""Static checks for the Chromium WebView NW.js compatibility surface."""
from pathlib import Path
import unittest


ROOT = Path(__file__).resolve().parents[1]
JAVA = ROOT / 'android/app/src/main/java/io/diffcut/mobile'
ASSETS = ROOT / 'android/app/src/main/assets'


class TestAndroidNwCompat(unittest.TestCase):
    def test_package_nw_games_are_marked_for_nw_compat(self):
        tree = (JAVA / 'GameTree.java').read_text('utf-8')
        self.assertIn('final boolean nw;', tree)
        self.assertIn('nw = rootPrefix.startsWith("package.nw/") || "package.nw".equalsIgnoreCase(title);', tree)

    def test_webview_injects_nw_compat_only_for_package_nw_games(self):
        client = (JAVA / 'GameClient.java').read_text('utf-8')
        self.assertIn('nwScript=tree.nw?asset(assets,"nw-compat.js"):null', client)
        self.assertIn('StorageManager.isLocalMode=function(){return false;}', client)
        self.assertIn('if(nwScript!=null) tags.append("<script>")', client)
        self.assertIn('js/dcp-dialogue.js', client)
        self.assertIn('js/plugins.js', client)

    def test_shim_exposes_nw_path_and_process_without_node_modules(self):
        shim = (ASSETS / 'nw-compat.js').read_text('utf-8')
        self.assertIn('window.require', shim)
        self.assertIn('evalNWBin', shim)
        self.assertIn('window.nw = nw', shim)
        self.assertIn('window.process', shim)
        self.assertIn('Node module unavailable on Android', shim)

    def test_webview_label_identifies_chromium(self):
        settings = (JAVA / 'RendererSettings.java').read_text('utf-8')


if __name__ == '__main__':
    unittest.main()
