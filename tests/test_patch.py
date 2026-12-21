from pathlib import Path
import tempfile
import unittest
from zipfile import ZipFile
from app.update import patch, sha, EXE
from make_patch import create


class PatchTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = root = Path(tmp.name)
        self.exe = root / EXE
        self.exe.write_bytes(b'old')
        (root / 'game').mkdir()
        (root / 'game/save').write_bytes(b'keep')
        (root / 'README.md').write_bytes(b'old')
        def package(version, data):
            name = root / ('Diffcut-Tool-v%s-Windows-x64.zip' % version)
            with ZipFile(name, 'w') as z:
                for path in (EXE, 'README.md'):
                    z.writestr('Diffcut Tool/' + path, data)
                if data == b'new':
                    z.writestr('Diffcut Tool/update.py', b'new')
            return name
        self.archive = create(package('2.3.0', b'old'), package('2.3.1', b'new'), root)

    def apply(self, **kwargs):
        patch(self.root, self.archive, sha(self.archive.read_bytes()), '2.3.0', '2.3.1', **kwargs)

    def test_apply(self):
        self.apply()
        self.assertEqual(self.exe.read_bytes(), b'new')
        self.assertEqual((self.root / 'game/save').read_bytes(), b'keep')
        with self.assertRaises(ValueError):
            self.apply()

    def test_rollback(self):
        with self.assertRaises(OSError):
            self.apply(restart=mock_launch)
        self.assertEqual(self.exe.read_bytes(), b'old')
        self.assertEqual((self.root / 'README.md').read_bytes(), b'old')
        self.assertFalse((self.root / 'update.py').exists())

    def test_tamper(self):
        with self.assertRaises(ValueError):
            patch(self.root, self.archive, '0'*64, '2.3.0', '2.3.1')
        with ZipFile(self.archive, 'a') as z:
            z.writestr('game/save', b'wrong')
        with self.assertRaises(ValueError):
            self.apply()
        self.assertEqual((self.root / 'game/save').read_bytes(), b'keep')


def mock_launch(path):
    raise OSError('launch failed')
