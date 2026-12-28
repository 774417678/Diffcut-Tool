from pathlib import Path
import unittest

ROOT = Path(__file__).resolve().parents[1]


class DesktopDcpKeyTests(unittest.TestCase):
    def test_desktop_has_dcp_key_extraction_action(self):
        actions = (ROOT / 'LibraryActions.cs').read_text('utf-8')
        self.assertIn('提取 DCP 密钥', actions)
        self.assertIn('DcpMainPath(selected)', actions)
        extractor = (ROOT / 'DcpKeyExtractor.cs').read_text('utf-8')
        self.assertIn('crypto.createDecipheriv', extractor)
        self.assertIn('dcp-key.txt', extractor)
        self.assertIn('安卓端对应游戏', extractor)
        self.assertIn('DcpMainPath', extractor)
        build = (ROOT / 'build.py').read_text('utf-8')
        self.assertIn('DcpKeyExtractor.cs', build)
        readme = (ROOT / 'README.md').read_text('utf-8')
        self.assertIn('提取 DCP 密钥', readme)


if __name__ == '__main__':
    unittest.main()
