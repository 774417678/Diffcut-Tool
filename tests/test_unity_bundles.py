import json
import random
from pathlib import Path
import struct
import subprocess
import sys
import tempfile
import unittest
import zlib

from test_unityfs_header import pack, serialized


def texture_assets(frames, stream_name):
    """Unity 2021 SerializedFile v22 with real Texture2D records, no embedded type tree."""
    from UnityPy.helpers.Tpk import get_typetree_node
    from UnityPy.helpers.TypeTreeHelper import write_typetree
    from UnityPy.helpers.UnityVersion import UnityVersion
    from UnityPy.streams import EndianBinaryWriter

    version = '2021.3.4f1'
    node = get_typetree_node(28, UnityVersion.from_str(version))
    meta = bytearray(version.encode() + b'\0')
    meta.extend(struct.pack('<i?i', 19, False, 1))
    meta.extend(struct.pack('<i?h16s', 28, False, -1, bytes(16)))
    meta.extend(struct.pack('<i', len(frames)))
    payload = bytearray()
    for i, frame in enumerate(frames):
        writer = EndianBinaryWriter(endian='<')
        fields = {child.m_Name: 0 for child in node.m_Children}
        fields.update(m_Name='frame'+str(i), m_Width=256, m_Height=256, m_MipCount=1,
                      m_CompleteImageSize=len(frame), m_TextureFormat=4, m_TextureDimension=2,
                      m_ImageCount=1, m_PlatformBlob=[], m_TextureSettings=dict(
                          m_FilterMode=1, m_Aniso=1, m_MipBias=0., m_WrapU=0, m_WrapV=0, m_WrapW=0),
                      m_StreamData=dict(path=stream_name, offset=i*len(frame) if stream_name else 0,
                                        size=len(frame) if stream_name else 0))
        fields['image data'] = b'' if stream_name else frame
        write_typetree(fields, node, writer)
        meta.extend(bytes(-len(meta) % 4))
        payload.extend(bytes(-len(payload) % 8))
        meta.extend(struct.pack('<qQIi', i+1, len(payload), len(writer.bytes), 0))
        payload.extend(writer.bytes)
    meta.extend(bytes(13))
    start = (48 + len(meta) + 15) & ~15
    header = struct.pack('>4I4xIQQ8x', 0, 0, 22, 0, len(meta), start+len(payload), start)
    return (header+meta).ljust(start, b'\0') + payload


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

    def codecs(self, *roots):
        worker = Path(__file__).resolve().parents[1] / 'app' / 'unity.py'
        request = dict(action='unity-codecs', entries=[str(root/'Test.exe') for root in roots])
        return json.loads(subprocess.check_output([sys.executable, '-B', '-X', 'utf8', str(worker)],
                                                  input=json.dumps(request).encode(), timeout=15))

    def test_codec_labels_without_pack_metadata(self):
        roots = []
        for codec in ('lzma', 'lz4hc'):
            root = self.root/codec
            data = root/'Test_Data'
            data.mkdir(parents=True)
            pack.build_bundle([('stream', self.payload, 0)], data/'data.unity3d', '2021.3.4f1', codec=codec)
            roots.append(root)
        self.assertEqual(self.codecs(roots[0], self.src, roots[1]), ['LZMA', None, 'LZ4HC'])

    def test_loose_texture_delta_and_mixed_bundles(self):
        # Random pixels cause LZ4 to store raw blocks in ordinary UnityFS files.
        base = random.Random(7).randbytes(256 * 256 * 4)
        # A one-byte edit fits the ordinary 4 MiB LZMA dictionary. Spread
        # edits across the texture to force a real win for XOR in both codecs.
        changed = bytearray(base)
        changed[::31] = bytes(b ^ 5 for b in base[::31])
        frames = [base, bytes(changed)]
        assets = self.data/'resources.assets'
        stream = self.data/'resources.assets.resS'
        stream.write_bytes(b''.join(frames))
        assets.write_bytes(texture_assets(frames, stream.name))
        self.bundle.unlink()
        self.cat.unlink()
        pack.build_bundle([(assets.name, assets, 4), (stream.name, stream, 0)],
                          self.bundle, '2021.3.4f1', delta_source=True)
        external = self.bundle.relative_to(self.src)
        original_bundle = self.bundle.read_bytes()
        (self.src/'save.dat').write_bytes(b'saved')
        header = struct.pack('<4s5i', b'HIDC', 2, 256, 256, 0, 3)
        protected = self.data/'a.resS'
        protected.write_bytes(bytes((1 << 20)-7) + header + base)
        for mixed in (True, False):
            if not mixed:
                self.bundle.unlink()
                stream.unlink()
                assets.write_bytes(texture_assets(frames, ''))
            nodes, _, _ = pack.classify(self.data)
            for lzma in (False, True):
                name = 'delta-%s-%s' % (mixed, lzma)
                store = self.launch(name, action='unity-diff', library_layout=True, lzma=lzma)
                hidden = store/'.diffcut-unity'
                main = hidden/'Test_Data/data.unity3d.dcu'
                self.assertTrue(main.is_file())
                self.assertEqual(self.codecs(store), ['LZMA' if lzma else 'LZ4HC'])
                self.assertFalse((store/'Test_Data').exists())
                self.assertFalse((main.parent/assets.name).exists())
                self.assertFalse((main.parent/stream.name).exists())
                self.assertEqual((hidden/external.with_suffix('.bundle.dcu')).exists(), mixed)
                with main.open('rb') as archive:
                    self.assertEqual(archive.read(8), b'DCTUFS01')
                    size = int.from_bytes(archive.read(4), 'little')
                    _, level, _, _, records = json.loads(zlib.decompress(archive.read(size)))
                    self.assertEqual(level, 1 if lzma else 9)
                    self.assertTrue(any(row[-1] for row in records))
                    # The protected stream follows globalgamemanagers in codec-sized blocks.
                    block = 4 * 1024 * 1024 if lzma else pack.BLOCK
                    count = (protected.stat().st_size + block - 1) // block
                    self.assertEqual(sum(row[0] for row in records[1:1+count]), protected.stat().st_size)
                    for n, c, mode, rebuild, changes in records[1:1+count]:
                        self.assertEqual((c, mode, rebuild, changes), (n, 0, 0, []))
                restored = self.launch(name+'-out', store, action='unity-restore', library_layout=True)
                pack.verify_bundle(restored/'Test_Data/data.unity3d', nodes)
                self.assertEqual((restored/'save.dat').read_bytes(), b'saved')
                self.assertFalse((restored/'.diffcut-unity').exists())
                if mixed:
                    self.assertEqual((restored/external).read_bytes(), original_bundle)

    def test_loose_lzma_rejects_larger_delta_even_with_profitable_frames(self):
        self.bundle.unlink()
        self.cat.unlink()
        rng = random.Random(277)
        base = rng.randbytes(256*256*4)
        frames = [base, base[:-4]+b'tail']
        stream = self.data/'frames.resS'
        stream.write_bytes(b''.join(frames))
        (self.data/'resources.assets').write_bytes(texture_assets(frames, stream.name))
        # Only the ordinary 4 MiB dictionary can reuse these unrelated blocks.
        (self.data/'other.resS').write_bytes(rng.randbytes(128*1024)*12)
        (self.src/'extra.zip').write_bytes(b'archive')
        (self.src/'backup').mkdir()
        (self.src/'backup'/'old.bin').write_bytes(b'backup')
        plain = self.launch('plain', lzma=True, with_bundles=True)
        chosen = self.launch('chosen', action='unity-diff', library_layout=True, lzma=True)
        main = Path('Test_Data/data.unity3d')
        self.assertTrue((chosen/main).is_file())
        self.assertEqual((chosen/main).read_bytes(), (plain/main).read_bytes())
        self.assertFalse((chosen/'.diffcut-unity').exists())
        self.assertFalse((chosen/'extra.zip').exists())
        self.assertFalse((chosen/'backup').exists())
        self.assertEqual((self.src/'extra.zip').read_bytes(), b'archive')
        self.assertEqual((self.src/'backup'/'old.bin').read_bytes(), b'backup')

    def test_plain_main_keeps_smaller_bundle_delta_and_original_catalog(self):
        base = random.Random(29).randbytes(256*256*4)
        frames = [base, base[:-4]+b'tail']
        stream = self.root/'image.resS'
        stream.write_bytes(b''.join(frames))
        assets = self.root/'image.assets'
        assets.write_bytes(texture_assets(frames, stream.name))
        self.bundle.unlink()
        pack.build_bundle([(assets.name, assets, 4), (stream.name, stream, 0)],
                          self.bundle, '2021.3.4f1', delta_source=True)
        crc = pack.scan_bundle(self.bundle)[0]
        self.cat.write_bytes(catalogue(crc, self.bundle.stat().st_size)[0])
        store = self.launch('mixed', action='unity-diff', library_layout=True, lzma=True)
        self.assertTrue((store/'Test_Data/data.unity3d').is_file())
        external = self.bundle.relative_to(self.src)
        delta = store/'.diffcut-unity'/external.with_suffix('.bundle.dcu')
        self.assertTrue(delta.is_file())
        self.assertEqual(self.codecs(store), ['LZMA'])
        self.assertFalse((store/external).exists())
        restored = self.launch('full', store, action='unity-restore', library_layout=True)
        self.assertEqual((restored/external).read_bytes(), self.bundle.read_bytes())
        self.assertEqual((restored/self.cat.relative_to(self.src)).read_bytes(), self.cat.read_bytes())

        fast = self.launch('repacked', store, action='unity-repack', library_layout=True, threads=1)
        self.assertFalse((fast/'.diffcut-unity').exists())
        self.assertEqual((fast/external).read_bytes(), self.bundle.read_bytes())
        self.assertTrue(delta.is_file())
        delta.write_bytes(delta.read_bytes()[:-1])
        self.launch('failed', store, action='unity-repack', library_layout=True, ok=False)

    def test_repack_options_and_source_layout_are_independent(self):
        base = random.Random(7).randbytes(256 * 256 * 4)
        changed = bytearray(base)
        changed[::31] = bytes(b ^ 5 for b in base[::31])
        frames = [base, bytes(changed)]
        stream = self.data/'resources.assets.resS'
        assets = self.data/'resources.assets'
        stream.write_bytes(b''.join(frames))
        assets.write_bytes(texture_assets(frames, stream.name))
        ordinary = self.launch('original', lzma=True)
        plain = self.launch('fast', ordinary, action='unity-repack', with_bundles=False, threads=2)
        compressed = self.launch('smaller', plain, action='unity-repack', lzma=True, with_bundles=False)
        self.assertEqual(self.codecs(plain, compressed), ['LZ4HC','LZMA'])
        external = self.bundle.relative_to(self.src)
        self.assertEqual((compressed/external).read_bytes(), self.before)
        source = compressed
        for library in (False, True):
            source = self.launch('delta-'+str(library), source, action='unity-repack', unity_diff=True,
                                 library_layout=library, lzma=library, threads=2)
            self.assertEqual(self.codecs(source), ['LZMA' if library else 'LZ4HC'])
            self.assertTrue((source/'.diffcut-unity/Test_Data/data.unity3d.dcu').is_file())
        restored = self.launch('materialized', source, action='unity-restore', library_layout=True)
        pack.verify_bundle(restored/'Test_Data/data.unity3d', pack.classify(self.data)[0])
        self.launch('invalid', plain, action='unity-repack', unity_diff=True, crunch=True, ok=False)

    def test_repack_larger_fast_bundle_without_source(self):
        slow = self.launch('slow', with_bundles=True, lzma=True)
        save = slow/'save.dat'
        save.write_bytes(b'saved')
        (slow/'.diffcut-size.txt').write_text('1000 200')
        self.src.rename(self.root/'unavailable')
        fast = self.launch('optimized', slow, action='unity-repack')
        self.assertEqual(self.codecs(slow, fast), ['LZMA', 'LZ4HC'])
        external = self.bundle.relative_to(self.src)
        self.assertGreater((fast/external).stat().st_size, (slow/external).stat().st_size)
        for rel in (external, Path('Test_Data/data.unity3d')):
            self.assertFalse(pack.needs_fast_codec(fast/rel))
            self.assertEqual(pack.scan_bundle(slow/rel), pack.scan_bundle(fast/rel))
        cat = (fast/self.cat.relative_to(self.src)).read_bytes()
        self.assertEqual(struct.unpack_from('<I', cat, self.offset)[0], (fast/external).stat().st_size)
        self.assertEqual((fast/save.name).read_bytes(), save.read_bytes())
        self.assertFalse((fast/'.diffcut-size.txt').exists())
        self.launch('duplicate', fast, action='unity-repack', ok=False)

    def test_library_diff_loose_resources(self):
        self.bundle.unlink()
        self.cat.unlink()
        (self.data/'test.resS').write_bytes(self.payload.read_bytes())
        # Same texture metadata, unrelated pixels: no profitable reference.
        rng = random.Random(41)
        frames = [rng.randbytes(256*256*4) for _ in range(2)]
        (self.data/'resources.assets').write_bytes(texture_assets(frames, ''))
        nodes, _, _ = pack.classify(self.data)
        for lzma in (False, True):
            name = 'loose-' + str(lzma)
            self.launch(name, action='unity-diff', library_layout=True, with_bundles=True, lzma=lzma)
            result = self.root/name/'Test_Data'/'data.unity3d'
            self.assertTrue(result.is_file())
            self.assertFalse((self.root/name/'.diffcut-unity').exists())
            pack.verify_bundle(result, nodes)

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
