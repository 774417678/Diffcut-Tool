import tempfile
import unittest
from pathlib import Path
from zipfile import ZipFile

from app.update import EXE, FULL_REQUIRED, full_update, sha


class FullUpdateTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name) / 'install'
        self.root.mkdir()
        self.archive = self.root.parent / 'full.zip'
        self.saved = {EXE: b'old launcher', 'update.py': b'old script',
                      'game/Example/save.dat': b'keep', 'runtime/nw.exe': b'keep',
                      'diffcut-paths.json': b'{"game":"custom"}', 'custom/save.dat': b'keep'}
        for name, data in self.saved.items():
            p = self.root/name
            p.parent.mkdir(exist_ok=True, parents=True)
            p.write_bytes(data)

    def package(self, extra=None):
        with ZipFile(self.archive, 'w') as z:
            z.mkdir('Diffcut Tool/game')
            for name in sorted(FULL_REQUIRED):
                z.writestr('Diffcut Tool/'+name, b'new '+name.encode())
            if extra:
                z.writestr('Diffcut Tool/'+extra, b'bad')

    def apply(self, restart=None, digest=None):
        full_update(self.root, self.archive, digest or sha(self.archive.read_bytes()), '2.5.5', '2.5.6', restart)

    def inventory(self):
        return {p.relative_to(self.root).as_posix():p.read_bytes() for p in self.root.rglob('*') if p.is_file()}

    def test_full(self):
        self.package()
        restarted = []
        self.apply(restarted.append)
        self.assertEqual(restarted, [self.root/EXE])
        self.assertEqual(self.inventory(), self.saved | {n:b'new '+n.encode() for n in FULL_REQUIRED})

    def test_rollback(self):
        self.package()
        def fail(exe):
            self.assertNotEqual(exe.read_bytes(), self.saved[EXE])
            raise OSError('restart failed')
        with self.assertRaises(OSError):
            self.apply(fail)
        self.assertEqual(self.inventory(), self.saved)
        self.assertFalse((self.root/'engine').exists())

    def test_reject(self):
        for name in ('game/Example/save.dat', 'engine/unityfs-container-portable/python/../../game/overwrite',
                     'diffcut tool.exe', 'engine/unityfs-container-portable/python/nul.txt'):
            self.package(name)
            with self.assertRaises(ValueError):
                self.apply()
            self.assertEqual(self.inventory(), self.saved)
        self.package()
        with self.assertRaises(ValueError):
            self.apply(digest='0'*64)
        self.assertEqual(self.inventory(), self.saved)
