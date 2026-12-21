import json
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'app' / 'rpg'))
import nw_runtime as nw


class RuntimeTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.base = Path(temp.name)
        self.root = self.base / 'input'
        self.root.mkdir()
        self.game = self.base / 'delta'
        self.game.mkdir()
        self.cache = self.base / 'runtime'
        changes = patch.multiple(nw, CACHE=self.cache, CATALOG={})
        changes.start()
        self.addCleanup(changes.stop)
        for name in nw.REQUIRED | {'locales/en.pak', 'credits.html', 'plugin.dll', 'chromedriver.exe', 'www/save/nw.dll'}:
            f = self.root / ('Game.exe' if name == 'nw.exe' else name)
            f.parent.mkdir(parents=True, exist_ok=True)
            f.write_bytes(name.encode())
        (self.root / 'package.json').write_text(json.dumps({'main': 'www/index.html'}))

    def prepare(self):
        receipt, excluded, added = nw.prepare(self.root, 'MV', 'Game.exe', [p for p in self.root.rglob('*') if p.is_file()])
        (self.game / nw.MARKER).write_text(receipt['key'])
        (self.game / nw.RECEIPT).write_text(json.dumps(receipt))
        return receipt, excluded, added

    def test_runtime_is_always_launcher_local(self):
        import os
        import runpy
        with patch.dict(os.environ, {'DIFFCUT_RUNTIME_DIR': str(self.base / 'external'), 'LOCALAPPDATA': str(self.base)}):
            module = runpy.run_path(nw.__file__)
        self.assertEqual(module['CACHE'], Path(nw.__file__).resolve().parents[1] / 'runtime')

    def test_import_reuse_and_restore(self):
        receipt, excluded, size = self.prepare()
        self.assertGreater(size, 0)
        for f in ('plugin.dll','chromedriver.exe','www/save/nw.dll'):
            self.assertNotIn(self.root/f, excluded)
        key = receipt['key']
        self.assertEqual(self.prepare()[2], 0)
        (self.cache/key/'debug.log').write_text('Chromium')
        nw.manage(self.game, key)
        nw.manage(self.game, key, True)
        self.assertFalse((self.game/nw.MARKER).exists())
        self.assertTrue((self.game/nw.RECEIPT).is_file())
        for file in excluded:
            self.assertEqual((self.game/file.relative_to(self.root)).read_bytes(), file.read_bytes())

    def test_distinct_local_builds(self):
        key = self.prepare()[0]['key']
        (self.root/'Game.exe').write_bytes(b'new')
        other = self.prepare()[0]['key']
        self.assertNotEqual(key, other)
        self.assertEqual((self.cache/key/'nw.exe').read_bytes(), b'nw.exe')

    def test_empty_library_grows_from_new_games_only(self):
        import shutil
        import delta
        (self.root/'www/js').mkdir()
        (self.root/'www/js/rpg_core.js').write_text('// fixture')
        (self.root/'www/index.html').write_text('<body></body>')
        (self.root/'nw.dll').write_bytes(b'A' * 8192)
        self.assertFalse(self.cache.exists())
        games = []
        for number, component in enumerate((b'A', b'A', b'B')):
            src = self.base / ('source-%d' % number)
            dst = self.base / ('game-%d' % number)
            shutil.copytree(self.root, src)
            (src/'nw.dll').write_bytes(component * 8192)
            result = delta.build(src, 'MV', dst, shared=True, exe='Game.exe')
            self.assertEqual(result['added'] > 0, number != 1)
            self.assertEqual((src/'nw.dll').read_bytes(), component * 8192)
            self.assertFalse((dst/'nw.dll').exists())
            self.assertEqual(json.loads((dst/nw.RECEIPT).read_text('utf8'))['source'], src.name)
            games.append((dst, result['runtime']))
        self.assertEqual(games[0][1], games[1][1])
        self.assertNotEqual(games[0][1], games[2][1])
        self.assertEqual(len(list(self.cache.iterdir())), 2)
        for dst, key in games:
            nw.manage(dst, key)

    def test_modified_cache_rejected(self):
        key = self.prepare()[0]['key']
        (self.cache/key/'ffmpeg.dll').write_bytes(b'bad')
        with self.assertRaises(ValueError):
            nw.manage(self.game, key)
        with self.assertRaises(ValueError):
            self.prepare()

    def test_conflict_and_receipt_path_rejected(self):
        receipt, _, _ = self.prepare()
        key = receipt['key']
        (self.game/'Game.exe').write_bytes(b'user')
        with self.assertRaises(ValueError):
            nw.manage(self.game, key, True)
        self.assertTrue((self.game/nw.MARKER).is_file())
        self.assertEqual((self.game/'Game.exe').read_bytes(), b'user')
        receipt['files'][0]['original'] = '../escape'
        (self.game/nw.RECEIPT).write_text(json.dumps(receipt))
        with self.assertRaises(ValueError):
            nw.manage(self.game, key, True)
        self.assertFalse((self.base/'escape').exists())

    def test_existing_official_cache(self):
        receipt, _, _ = self.prepare()
        key = 'nwjs-v0.48.4-win-x64'
        nw.CATALOG[key] = {'files': {row['library']:row['sha256'] for row in receipt['files']}}
        (self.cache/receipt['key']).rename(self.cache/key)
        (self.root/'credits.html').unlink()
        info, _, size = self.prepare()
        self.assertEqual((info['key'],size), (key,0))
        nw.manage(self.game,key,True)
        self.assertFalse((self.game/'credits.html').exists())


if __name__ == '__main__':
    unittest.main()
