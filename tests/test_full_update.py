import tempfile
import unittest
from pathlib import Path
from zipfile import ZipFile, ZipInfo

from app import update
from app.update import EXE, FULL_REQUIRED, full_update, install_full_release, sha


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

    def package(self, extra=None, worker=None):
        with ZipFile(self.archive, 'w') as z:
            z.mkdir('Diffcut Tool/game')
            for name in sorted(FULL_REQUIRED):
                contents = worker if name == 'update.py' and worker is not None else b'new '+name.encode()
                z.writestr('Diffcut Tool/'+name, contents)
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

    def apply_release(self, restart=None, digest=None):
        install_full_release(self.root, self.archive, digest or sha(self.archive.read_bytes()), '2.8.1', '2.8.2', restart)

    def test_full_release_uses_destination_policy_and_preserves_data(self):
        name = 'engine/unityfs-container-portable/new-reader.dll'
        script = Path(update.__file__).read_text(encoding='utf-8') + f'\nALLOWED.add({name!r})\n'
        self.package(name, worker=script)
        with self.assertRaisesRegex(ValueError, 'new-reader.dll'):
            self.apply()
        self.assertEqual(self.inventory(), self.saved)
        restarted = []
        self.apply_release(restarted.append)
        self.assertEqual(restarted, [self.root/EXE])
        self.assertEqual((self.root/name).read_bytes(), b'bad')
        for preserved in ('game/Example/save.dat', 'runtime/nw.exe', 'diffcut-paths.json', 'custom/save.dat'):
            self.assertEqual((self.root/preserved).read_bytes(), self.saved[preserved])

    def test_full_release_rejects_unverified_or_ambiguous_worker(self):
        marker = self.root.parent/'worker-ran'
        worker = f'from pathlib import Path\nPath({str(marker)!r}).touch()\n'
        self.package(worker=worker)
        with self.assertRaisesRegex(ValueError, 'SHA-256'):
            self.apply_release(digest='0'*64)
        with ZipFile(self.archive, 'a') as bundle:
            bundle.writestr('Diffcut Tool/UPDATE.py', worker)
        with self.assertRaisesRegex(ValueError, '一份安装脚本'):
            self.apply_release()
        for file_type, body in ((0o120000, worker), (0o100000, ' '*(update.FULL_WORKER_LIMIT+1))):
            entry = ZipInfo(update.FULL_WORKER)
            entry.create_system = 3
            entry.external_attr = file_type << 16
            with ZipFile(self.archive, 'w') as bundle:
                bundle.writestr(entry, body)
            with self.assertRaisesRegex(ValueError, '安装脚本无效'):
                self.apply_release()
        self.assertFalse(marker.exists())
        self.assertEqual(self.inventory(), self.saved)
