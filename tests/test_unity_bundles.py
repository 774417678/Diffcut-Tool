import json
from pathlib import Path
import struct
import subprocess
import sys
import tempfile
import unittest
import zlib

from test_unityfs_header import pack, serialized


# Construct a v2 location table rather than searching for a CRC byte pattern.
def catalogue(crc, size, flags=0):
    raw = bytearray(32)

    def put(blob):
        pos = len(raw)
        raw.extend(blob)
        return pos

    def array(blob):
        put(struct.pack('<I', len(blob)))
        return put(blob)

    def text(s):
        return array(s.encode('ascii'))

    def words(*args):
        return struct.pack('<%dI' % len(args), *args)

    base = 'UnityEngine.ResourceManagement.ResourceProviders.'
    null = 0xffffffff
    typ = put(words(text('Unity.ResourceManager'), text(base+'AssetBundleRequestOptions')))
    args = put(words(put(bytes(16)), text('sample'), crc, size, put(words(0, flags))))
    obj = put(words(typ, args))
    path = text('{UnityEngine.AddressableAssets.Addressables.RuntimePath}/sample.bundle')
    loc = put(words(text('sample'), path, text(base+'AssetBundleProvider'), null, 0, obj, typ))
    keys = array(words(obj, array(words(loc))))
    struct.pack_into('<III', raw, 0, 0x0de38942, 2, keys)
    return bytes(raw), args + 12


class BundleTest(unittest.TestCase):
    def setUp(self):
        d = tempfile.TemporaryDirectory()
        self.addCleanup(d.cleanup)
        self.root = Path(d.name)
        self.src = self.root / 'src'
        self.data = self.src / 'Test_Data'
        self.aa = self.data / 'StreamingAssets' / 'aa'
        self.aa.mkdir(parents=True)
        (self.src / 'Test.exe').touch()
        (self.data / 'globalgamemanagers').write_bytes(serialized('2021.3.4f1', 22))
        self.payload = self.root / 'stream'
        self.payload.write_bytes(b'assets texture ' * 40000)
        self.bundle = self.aa / 'sample.bundle'
        self.cat = self.aa / 'catalog.bin'
        pack.build_bundle([('test.resS', self.payload, 0)], self.bundle, '2021.3.4f1')
        self.before = self.bundle.read_bytes()
        self.crc = zlib.crc32(self.payload.read_bytes())
        self.raw, self.offset = catalogue(self.crc, len(self.before))
        self.cat.write_bytes(self.raw)

    def launch(self, name, source=None, ok=True, **kw):
        dest = self.root / name
        cfg = dict(root=str(source or self.src), exe='Test.exe', dest=str(dest), **kw)
        worker = Path(__file__).resolve().parents[1] / 'app' / 'unity.py'
        p = subprocess.run([sys.executable, '-B', '-X', 'utf8', str(worker)], input=json.dumps(cfg).encode(),
                           stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=45)
        self.assertEqual(p.returncode == 0, ok, p.stdout.decode('utf8', 'replace'))
        self.assertEqual(dest.exists(), ok and not kw.get('preview', False))
        return dest

    def test_loose_old_and_native(self):
        old = self.launch('old')
        external = self.bundle.relative_to(self.src)
        main = Path('Test_Data/data.unity3d')
        self.assertEqual((old/external).read_bytes(), self.before)
        self.launch('preview', old, with_bundles=True, preview=True)
        self.launch('blocked', old, ok=False, with_bundles=True, crunch=True)
        new = self.launch('new', old, with_bundles=True, lzma=True)
        self.assertEqual(pack.scan_bundle(old/main), pack.scan_bundle(new/main))
        self.assertEqual(pack.scan_bundle(new/external), pack.scan_bundle(self.bundle))
        self.assertLess((new/external).stat().st_size, len(self.before))
        expected = bytearray(self.raw)
        struct.pack_into('<I', expected, self.offset, (new/external).stat().st_size)
        self.assertEqual((new/self.cat.relative_to(self.src)).read_bytes(), expected)
        self.assertEqual((old/external).read_bytes(), self.before)
        self.assertEqual(self.cat.read_bytes(), self.raw)
        (new/'_pack_info.json').unlink()
        out = self.launch('native', new, with_bundles=True)
        self.assertEqual(pack.scan_bundle(out/main), pack.scan_bundle(old/main))
        self.assertFalse((out/'_pack_info.json').exists())
        (out/main).write_bytes(b'bad')
        self.launch('bad', out, ok=False, with_bundles=True)

    def test_hash_and_corrupt_catalogue(self):
        for raw in (self.raw[:-2], catalogue(self.crc ^ 1, len(self.before))[0],
                    catalogue(self.crc, len(self.before), 8)[0], catalogue(0, len(self.before))[0]):
            self.cat.write_bytes(raw)
            stats = pack.process_bundles(self.data, 'lzma')
            self.assertEqual(stats['processed'], 0)
            self.assertEqual(self.bundle.read_bytes(), self.before)
            self.assertEqual(self.cat.read_bytes(), raw)
        self.cat.write_bytes(self.raw)
        (self.aa/'catalog.hash').write_bytes(b'unchanged')
        (self.data/'bad.bundle').write_bytes(b'bad')
        new = self.launch('paired', with_bundles=True, lzma=True)
        aa = new/self.aa.relative_to(self.src)
        self.assertLess((aa/'sample.bundle').stat().st_size, len(self.before))
        self.assertEqual((aa/'catalog.bin').read_bytes(), self.raw)
        self.assertEqual((aa/'catalog.hash').read_bytes(), b'unchanged')
        self.assertEqual((new/'Test_Data/bad.bundle').read_bytes(), b'bad')
