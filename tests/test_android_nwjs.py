"""Checks for Android NW.js package.nw entry discovery and DCP diagnostics."""
from pathlib import Path
import unittest


ROOT = Path(__file__).resolve().parents[1]
JAVA = ROOT / 'android/app/src/main/java/io/diffcut/mobile'


class TestAndroidNwjs(unittest.TestCase):
    def test_dcp_entries_are_bounded_by_pack_size_and_resource_limit(self):
        source = (JAVA / 'DcpPack.java').read_text('utf-8')
        self.assertIn('MAX_ENTRY_SIZE=128L*1024*1024', source)
        self.assertIn('length>packSize-offset', source)
        self.assertIn('s<=packSize-o', source)
        self.assertIn('e.size>MAX_ENTRY_SIZE', source)

    def test_dcp_cache_is_refreshed_from_selected_game_pack(self):
        source = (JAVA / 'GameTree.java').read_text('utf-8')
        self.assertIn('File temp=File.createTempFile("pack-", ".tmp",dir)', source)
        self.assertIn('resolver.openInputStream(document(packDoc.id))', source)
        self.assertIn('if(!temp.renameTo(cache))', source)

    def test_package_nw_roots_are_detected_under_game_directory(self):
        tree = (JAVA / 'GameTree.java').read_text('utf-8')
        self.assertIn('new String[]{"www","package.nw","package.nw/www"}', tree)
        self.assertIn('prefix = candidate + "/"', tree)
        self.assertIn('rootPrefix = root.equals(folder) ? "" : prefix', tree)
        self.assertIn('private boolean hasDcpPack()', tree)
        self.assertIn('DCP_AssetProtection.bin', tree)

    def test_dcp_games_are_supported_on_demand(self):
        tree = (JAVA / 'GameTree.java').read_text('utf-8')
        self.assertIn('DcpPack', tree)
        self.assertIn('private synchronized DcpPack dcpPack()', tree)
        self.assertIn('dcp && dcpPack().contains(path)', tree)
        main = (JAVA / 'MainActivity.java').read_text('utf-8')
        self.assertIn('.put("dcp",game.dcp)', main)

    def test_dcp_key_is_external_only(self):
        key = (JAVA / 'DcpKeyStore.java').read_text('utf-8')
        self.assertNotIn('BUILTIN', key)
        self.assertNotIn('MessageDigest', key)
        self.assertIn('dcp-key.txt', key)
        self.assertIn('64 位十六进制密钥', key)
        tree = (JAVA / 'GameTree.java').read_text('utf-8')
        self.assertIn('String dcpKeyProblem()', tree)
        player = (JAVA / 'PlayerActivity.java').read_text('utf-8')
        self.assertIn('需要 DCP 解密密钥', player)
        self.assertIn('请在桌面端运行解密工具生成密钥文件', player)

    def test_copy_omission_accepts_package_nw_manifest(self):
        cut = (JAVA / 'CutJob.java').read_text('utf-8')
        self.assertIn('String manifestPath=files.containsKey("package.json")?"package.json":web+"package.json"', cut)
        self.assertIn('String entry=manifestPath.equals("package.json")?main:web+main', cut)

    def test_android_readme_documents_dcp_limitation(self):
        readme = (ROOT / 'android/README.md').read_text('utf-8')
        self.assertIn('DCP 加密资源包', readme)
        self.assertIn('dcp-key.txt', readme)
        self.assertNotIn('已内置的密钥', readme)
        self.assertIn('package.nw/www', readme)


if __name__ == '__main__':
    unittest.main()
