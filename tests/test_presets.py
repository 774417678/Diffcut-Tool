import io
import json
import os
from pathlib import Path
import runpy
import sys
import tempfile
import unittest
from unittest.mock import Mock, patch
import zlib

APP = Path(__file__).resolve().parents[1] / 'app'
sys.path.insert(0, str(APP / 'rpg'))
import codec
import pixels
import delta


class PresetTests(unittest.TestCase):
    def test_levels_are_lossless_and_used(self):
        base = bytes(96 * 96 * 4)
        for target in (b'abcd' * (96 * 96), b'abcd' + base[4:]):
            for level in (1, 3, 6, 9):
                with patch.object(zlib, 'compress', wraps=zlib.compress) as compress:
                    payload = pixels.encode(base, target, 96, 96, level)
                    self.assertEqual(compress.call_args.args[1], level)
                self.assertEqual(codec.decode(base, payload, 96, 96), target)
            self.assertEqual(pixels.encode(base, target, 96, 96), pixels.encode(base, target, 96, 96, 3))

    def test_invalid_arguments_do_not_start_build(self):
        for args in ({'level': 0}, {'level': True}, {'workers': 0}, {'workers': 17}):
            with self.assertRaises(ValueError):
                delta.build('missing', 'MV', 'out', **args)

    def unity_argv(self, **options):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp).resolve()
            (root / 'Game.exe').touch()
            (root / 'Game_Data').mkdir()
            data = json.dumps(dict(root=str(root), exe='Game.exe', **options)).encode()
            pack = Mock()
            pack.locate.return_value = (root, root / 'Game_Data')
            argv = []
            pack.main.side_effect = lambda: argv.extend(sys.argv[1:])
            old = Path.cwd()
            try:
                with patch.dict(sys.modules, pack=pack), patch.object(sys, 'stdin', io.TextIOWrapper(io.BytesIO(data))), \
                        patch.object(sys, 'argv', ['unity.py']), patch.object(sys, 'path', sys.path.copy()), self.assertRaises(SystemExit):
                    runpy.run_path(str(APP / 'unity.py'), run_name='__main__')
            finally:
                os.chdir(old)
            return argv[3:]

    def test_unity_routes(self):
        self.assertEqual(self.unity_argv(), [])
        self.assertEqual(self.unity_argv(with_bundles=False), [])
        self.assertEqual(self.unity_argv(with_bundles=True, preview=True), ['--with-bundles', '--dry-run'])
        self.assertEqual(self.unity_argv(lzma=True, quality=99), ['--lzma'])
        self.assertEqual(self.unity_argv(crunch=True), ['--crunch', '--quality', '255', '--threads', '6'])
        self.assertEqual(self.unity_argv(lzma=True, crunch=True, quality=192, threads=4, preview=True),
                         ['--lzma', '--crunch', '--quality', '192', '--threads', '4', '--dry-run'])
        with self.assertRaises(ValueError):
            self.unity_argv(crunch=True, quality=256)
