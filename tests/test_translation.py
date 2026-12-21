import contextlib
import io
from pathlib import Path
import random
import shutil
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

from PIL import Image

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / 'app/rpg'))
import delta
import nw_runtime as nw
import translation as tr


class TranslationTests(unittest.TestCase):
    @unittest.skipUnless(shutil.which('node'), 'Node.js required for JS unit tests')
    def test_runtime(self):
        with tempfile.TemporaryDirectory() as tmp:
            subprocess.run(['node', ROOT / 'tests/translation.test.js', tmp], check=True)

    def fixture(self, base, engine):
        root = base / 'source'
        web = root / 'www' if engine == 'MV' else root
        (web / 'js').mkdir(parents=True)
        (web / 'js' / ('rpg_core.js' if engine == 'MV' else 'rmmz_core.js')).touch()
        (web / 'index.html').write_bytes(b'<body><script src="js/main.js"></script></body>')
        (root / 'lastLoadedTrsFile').write_text('words.json')
        (root / 'words.json').write_text('{"Yes":"OK"}')
        return root, web

    def test_attach_to_existing_library(self):
        for engine in ('MV','MZ'):
            with self.subTest(engine=engine), tempfile.TemporaryDirectory() as tmp:
                base = Path(tmp)
                root, web = self.fixture(base, engine)
                index = web/'index.html'
                original = b'<body><script src="js/cgt-delta.js"></script><script src="js/main.js"></script></body>'
                index.write_bytes(original)
                custom = base/'示例.json'
                custom.write_text('{"Save":"保存"}', encoding='utf-8-sig')
                before = custom.read_bytes()
                tr.manage(root, engine, 'import', custom)
                self.assertEqual((root/tr.OVERRIDE).read_bytes(), before)
                self.assertEqual(next(root.glob('.diffcut-translation-backup/*/index.html')).read_bytes(), original)
                self.assertLess(index.read_bytes().index(b'cgt-delta.js'), index.read_bytes().index(tr.TAG))
                tr.manage(root, engine, 'disable')
                self.assertTrue((root/tr.OFF).exists())
                tr.manage(root, engine, 'enable')
                self.assertFalse((root/tr.OFF).exists())
                custom.write_bytes(b'{"Save":"New"}')
                tr.manage(root, engine, 'import', custom)
                self.assertEqual(index.read_bytes().count(tr.TAG),1)
                self.assertEqual(next(root.glob('.diffcut-translation-backup/*/'+tr.OVERRIDE)).read_bytes(),before)
                self.assertEqual((root/tr.OVERRIDE).read_bytes(),custom.read_bytes())
                self.assertEqual((root/'words.json').read_text(),'{"Yes":"OK"}')

    def test_preview_upgrade(self):
        with tempfile.TemporaryDirectory() as tmp:
            root, web = self.fixture(Path(tmp),'MZ')
            legacy = b'<body><script src="js/cgt-mtool.js"></script></body>'
            (web/'index.html').write_bytes(legacy)
            (web/'js'/tr.LEGACY).write_bytes(b'// preview')
            tr.manage(root,'MZ','disable')
            tr.manage(root,'MZ','import',root/'words.json')
            self.assertEqual((web/'index.html').read_bytes(),legacy)
            self.assertFalse((root/tr.OFF).exists())
            self.assertFalse((web/'js'/tr.SCRIPT).exists())
            self.assertEqual((web/'js'/tr.LEGACY).read_bytes(),b'// preview')

    def test_reject_bad_input_before_writes(self):
        with tempfile.TemporaryDirectory() as tmp:
            base = Path(tmp)
            root, web = self.fixture(base,'MZ')
            for name, data in [('trans_progress.json',b'{"a":"b"}'),('bad.json',b'[]'),('bad.json',b'{'),('bad.json',b'{"hi %1":"foo"}'),('bad.json',b'{"a":"a"}')]:
                (base/name).write_bytes(data)
                with self.assertRaises(ValueError): tr.manage(root,'MZ','import',base/name)
            self.assertFalse((web/'js'/tr.SCRIPT).exists())
            self.assertFalse((root/tr.OVERRIDE).exists())
            self.assertNotIn(tr.TAG,(web/'index.html').read_bytes())

    def test_rollback_locked_entry(self):
        with tempfile.TemporaryDirectory() as tmp:
            base=Path(tmp)
            root,web=self.fixture(base,'MV')
            original=(web/'index.html').read_bytes()
            with patch.object(tr.os,'replace',side_effect=PermissionError('in use')):
                with self.assertRaises(PermissionError): tr.manage(root,'MV','import',root/'words.json')
            self.assertEqual((web/'index.html').read_bytes(),original)
            self.assertFalse((web/'js'/tr.SCRIPT).exists())
            self.assertFalse((root/tr.OVERRIDE).exists())

    def test_mv_only_shared(self):
        with tempfile.TemporaryDirectory() as tmp:
            base = Path(tmp)
            root, web = self.fixture(base, 'MV')
            (root / 'package.json').write_text('{"main":"www/index.html"}')
            for name in nw.REQUIRED:
                (root / ('Game.exe' if name == 'nw.exe' else name)).write_bytes(b'x' * 8192)
            dest = base / 'game'
            with patch.object(nw, 'CACHE', base / 'runtime'), contextlib.redirect_stdout(io.StringIO()):
                info = delta.build(root, 'MV', dest, shared=True, exe='Game.exe')
                self.assertTrue(info['runtime'])
                self.assertEqual(info['deltas'], 0)
                self.assertTrue((dest / 'www/js'/tr.SCRIPT).is_file())
                self.assertNotIn(tr.TAG, (web / 'index.html').read_bytes())
                self.assertIn(tr.TAG, (dest / 'www/index.html').read_bytes())
                self.assertFalse((nw.CACHE / info['runtime'] / 'words.json').exists())
                nw.manage(dest, info['runtime'], True)
                self.assertEqual((dest / 'words.json').read_bytes(), (root / 'words.json').read_bytes())

    def test_mz_delta_and_no_marker(self):
        with tempfile.TemporaryDirectory() as tmp, contextlib.redirect_stdout(io.StringIO()):
            base = Path(tmp)
            root, web = self.fixture(base, 'MZ')
            (web / 'img').mkdir()
            im = Image.frombytes('RGB', (256, 256), random.Random(7).randbytes(256*256*3))
            for name in ('a.png', 'b.png'):
                im.save(web / 'img' / name)
            dest = base / 'game'
            info = delta.build(root, 'MZ', dest)
            self.assertEqual(info['deltas'], 1)
            html = (dest / 'index.html').read_bytes()
            self.assertLess(html.index(b'cgt-delta.js'), html.index(tr.TAG))
            self.assertLess(html.index(tr.TAG), html.index(b'main.js'))
            (root / 'lastLoadedTrsFile').unlink()
            (root / 'trans_progress.json').write_text('{"Yes":"unfinished"}')
            delta.build(root, 'MZ', base / 'plain')
            self.assertFalse((base / 'plain/js'/tr.SCRIPT).exists())
            self.assertNotIn(tr.TAG, (base / 'plain/index.html').read_bytes())
