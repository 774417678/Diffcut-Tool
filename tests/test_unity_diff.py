import random
import os
import io
import json
import zlib
import struct
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'app/engine/unityfs-container-portable'))
import unity_diff
from unity_stream import Archive, BlockCache
import unity_mount


requires_native = unittest.skipUnless(
    all((unity_mount.ENGINE/name).is_file() for name in unity_mount.NATIVE)
    and (Path(os.getenv('ProgramFiles(x86)', ''))/'WinFsp/bin/winfsp-msil.dll').is_file(),
    'requires native Unity build and WinFsp')


class UnityDiffTests(unittest.TestCase):
    def test_lz4_fallback_matches_regular_container(self):
        pack = unity_diff.pack
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            frames = root/'frames.resS'
            frames.write_bytes(random.Random(73).randbytes(pack.BLOCK) + bytes(pack.BLOCK))
            protected = root/'protected.resS'
            protected.write_bytes(bytes(40000))
            nodes = [(p.name, p, 0) for p in (frames, protected)]
            opts = dict(store_raw={protected.name}, workers=2)
            pack.build_bundle(nodes, root/'source', '2022.3.5f1', delta_source=True, **opts)
            pack.build_bundle(nodes, root/'plain', '2022.3.5f1', **opts)
            unity_diff.plain_lz4(root/'source', root/'fallback')
            self.assertEqual((root/'fallback').read_bytes(), (root/'plain').read_bytes())

    def test_rejects_damaged_delta_before_publication(self):
        pack = unity_diff.pack
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)/'game'
            data = root/'Sample_Data'
            data.mkdir(parents=True)
            frame = random.Random(71).randbytes(32768) * 4
            raw = Path(tmp)/'texture.resS'
            raw.write_bytes(frame * 9)  # Keep the compressed source above the 256000-byte threshold.
            pack.build_bundle([(raw.name, raw, 0)], data/'data.unity3d', '2022.3.5f1')
            verify = unity_diff.verify_encoded

            def damage(archive, *args):
                with archive.open('r+b') as stream:
                    _, _, start, _, records = unity_diff.read_table(stream)
                    stream.seek(start + records[0][1], 1)
                    stream.write(b'corrupt XZ')
                verify(archive, *args)

            out = Path(tmp)/'output'
            with patch.object(unity_diff, 'ranges', return_value=[([0, len(frame)], len(frame))]), \
                    patch.object(unity_diff, 'verify_encoded', side_effect=damage) as check:
                with self.assertRaises(unity_diff.lzma.LZMAError):
                    unity_diff.process(root, data, out, 'lzma')
                check.assert_called_once()
            self.assertFalse(out.exists())

    def test_generated_lzma_repackages_unchanged_blocks(self):
        pack = unity_diff.pack
        with tempfile.TemporaryDirectory() as work:
            root = Path(work)
            block = 4 * 1024 * 1024
            base = random.Random(73).randbytes(65536) * (block // 65536)
            target = bytearray(base)
            target[::4096] = b'\x01' * len(target[::4096])
            sample = root/'textures.resS'
            sample.write_bytes(base+target)
            source = root/'generated.unity3d'
            pack.build_bundle([(sample.name, sample, 0)], source, '2022.3.5f1',
                              delta_source=True, block_size=block)
            store = root/'generated.dcu'
            groups = [([0, block], block)]
            with unity_diff.ThreadPoolExecutor(2) as pool:
                result = unity_diff.encode(source, store, 'lzma', pool, groups=groups)
            self.assertTrue(result)
            with store.open('rb') as stream:
                _, _, _, _, records = unity_diff.read_table(stream)
            self.assertEqual([record[0] for record in records], [block, block])
            self.assertTrue(all(record[3] == 9 for record in records))
            self.assertFalse(records[0][4])
            self.assertTrue(records[1][4])
            restored = root/'restored.unity3d'
            with unity_diff.ThreadPoolExecutor(2) as pool:
                unity_diff.restore_file(store, restored, pool)
            self.assertEqual(restored.read_bytes(), source.read_bytes())

    @requires_native
    def test_native_xz_window_seeks_corruption_and_early_unmount(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)/'game'
            data = root/'Sample_Data'
            data.mkdir(parents=True)
            size = unity_diff.pack.BLOCK
            base = random.Random(41).randbytes(size//4) * 3 + bytes(size//4)
            sample = Path(tmp)/'sample.resS'
            sample.write_bytes(b''.join(base[:-1]+bytes([i]) for i in range(24)))
            source = Path(tmp)/'sample.bundle'
            unity_diff.pack.build_bundle([(sample.name, sample, 0)], source, '2022.3.5f1')
            store = data/'sample.bundle.dcu'
            groups = [(list(range(0, 24*size, size)), size)]
            with patch.object(unity_diff, 'ranges', return_value=groups), unity_diff.ThreadPoolExecutor(4) as pool:
                self.assertTrue(unity_diff.encode(source, store, 'lzma', pool))
            archive = Archive(store, BlockCache(), direct=True)
            expected = archive.read(0, archive.size)
            self.assertEqual(len(archive.delta_blocks), 23)
            view = Path(tmp)/'view'
            path = view/'sample.bundle'
            for complete in (False, True):
                session = unity_mount.Mount(root, data, direct=True)
                with session.attach(view), path.open('rb', buffering=0) as stream:
                    for index in (14, 2, 18, 1):
                        offset = archive.original[index]-13
                        stream.seek(offset)
                        self.assertEqual(stream.read(size+37), expected[offset:offset+size+37])
                    if complete:
                        stream.seek(0)
                        self.assertEqual(stream.read(), expected)
                        self.assertEqual(unity_diff.pack.scan_bundle(path), unity_diff.pack.scan_bundle(source))
                self.assertFalse(os.path.lexists(view))
                self.assertTrue(session.stats()['native'])
                self.assertEqual(session.errors, 0)

            # A damaged later XZ frame must fail on demand, without poisoning the prefix.
            with store.open('r+b') as file:
                file.seek(archive.stored[-2])
                file.write(b'bad')
            session = unity_mount.Mount(root, data, direct=True)
            with self.assertRaises(ValueError):
                with session.attach(view), path.open('rb', buffering=0) as stream:
                    self.assertEqual(stream.read(size*2), expected[:size*2])
                    stream.seek(archive.original[-2])
                    with self.assertRaises(OSError):
                        stream.read(size)
            self.assertGreater(session.errors, 0)
            self.assertFalse(os.path.lexists(view))

    @requires_native
    def test_native_mixed_block_reads_and_unmount(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)/'game'
            data = root/'Sample_Data'
            data.mkdir(parents=True)
            raw = random.Random(27).randbytes(49152)
            target = bytearray(raw)
            for i in range(0, len(raw), 32):
                target[i] ^= 5
            sample = Path(tmp)/'test.resS'
            sample.write_bytes(raw + target)
            bundle = Path(tmp)/'sample.bundle'
            unity_diff.pack.build_bundle([(sample.name, sample, 0)], bundle, '2022.3.5f1')
            with patch.object(unity_diff, 'ranges', return_value=[([0, len(raw)], len(raw))]), \
                    unity_diff.ThreadPoolExecutor(2) as pool:
                self.assertTrue(unity_diff.encode(bundle, data/'lz4hc.bundle.dcu', 'lz4hc', pool))
                # Force the 64-bit layout on a small fixture; the large-game case
                # uses the same path when the logical stream exceeds 4 GiB.
                with patch.object(unity_diff, 'MAX_RAW32', 1):
                    self.assertTrue(unity_diff.encode(bundle, data/'lzma.bundle.dcu', 'lzma', pool))
            view = Path(tmp)/'view'
            session = unity_mount.Mount(root, data, direct=True)
            with session.attach(view):
                self.assertEqual({archive.wide for archive in session.files}, {False, True})
                for archive in session.files:
                    expected = archive.read(0, archive.size)
                    with (view/archive.path.stem).open('rb') as stream:
                        stream.seek(49150)
                        self.assertEqual(stream.read(5000), expected[49150:54150])
                        stream.seek(0)
                        self.assertEqual(stream.read(), expected)
            self.assertFalse(os.path.lexists(view))
            self.assertTrue(session.stats()['native'])
            self.assertEqual(session.stats()['delta_blocks'], 2)

    def test_shared_block_base_and_trailing_index(self):
        pack = unity_diff.pack
        with tempfile.TemporaryDirectory() as work:
            root = Path(work)
            sample = root/'pixels.resS'
            raw = random.Random(17).randbytes(49152)
            target = bytearray(raw)
            for pos in range(0, len(raw), 32):
                target[pos] ^= 7
            sample.write_bytes(raw + target)
            source = root/'sample.bundle'
            pack.build_bundle([(sample.name, sample, 0)], source, '2022.3.5f1')
            contents = source.read_bytes()
            prefix, _, _, _, base = pack.bundle_header(io.BytesIO(contents))
            length, packed, size, flags = struct.unpack_from('>QIII', contents, len(prefix))
            header = prefix + struct.pack('>QIII', length, packed, size, flags | 0x80)
            source.write_bytes(header.ljust(base, b'\0') + contents[base+packed:] + contents[base:base+packed])
            store = root/'archive.dcu'
            with patch.object(unity_diff, 'ranges', return_value=[([0, len(raw)], len(raw))]), \
                    unity_diff.ThreadPoolExecutor(2) as pool:
                self.assertTrue(unity_diff.encode(source, store, 'lz4hc', pool))
            archive = Archive(store, BlockCache())
            self.assertEqual(archive.read(0, archive.size), source.read_bytes())
            self.assertEqual(len(archive.delta_blocks), 1)
            # Chained deltas would turn a one-hop random read into recursion.
            encoded = store.read_bytes()
            end = 12 + int.from_bytes(encoded[8:12], 'little')
            table = json.loads(zlib.decompress(encoded[12:end]))
            table[-1][0][-1] = [[10, 0, 5], [20, 10, 5]]
            invalid = zlib.compress(json.dumps(table).encode())
            store.write_bytes(encoded[:8] + struct.pack('<I', len(invalid)) + invalid + encoded[end:])
            with self.assertRaisesRegex(ValueError, 'Chained reference'):
                Archive(store, BlockCache())

    def test_mixed_bundle_preserved_in_both_codecs(self):
        pack = unity_diff.pack
        header = struct.pack('<4s5i', b'HIDC', 2, 1920, 1080, 0, 5)
        for split in range(1, len(header)):
            with self.assertRaises(pack.PreserveHIDC):
                pack.check_hidc(header[split:], pack.check_hidc(header[:split]))
        pack.check_hidc(b'HIDC' + bytes(32))
        with tempfile.TemporaryDirectory() as work:
            root = Path(work)
            data = root / 'Sample_Data'
            data.mkdir()
            sample = root / 'mixed.resS'
            sample.write_bytes(random.Random(9).randbytes(pack.BLOCK - 2) + header + bytes(pack.BLOCK))
            bundle = data / 'unrelated-name.bundle'
            pack.build_bundle([(sample.name, sample, 0)], bundle, '2022.3.5f1')
            before = bundle.read_bytes()
            for mode in ('lzma', 'lz4hc'):
                stats = pack.process_bundles(data, mode)
                self.assertIn('HIDC', stats['skipped'][bundle.name])
                self.assertEqual(bundle.read_bytes(), before)
                archive = root / 'out.dcu'
                with patch.object(unity_diff, 'ranges', return_value=[([0, 32768], 32768)]), \
                        self.assertRaises(pack.PreserveHIDC):
                    unity_diff.encode(bundle, archive, mode, None)
                self.assertFalse(archive.exists())

    def test_both_modes_and_failed_publication(self):
        with tempfile.TemporaryDirectory() as work:
            root = Path(work) / 'game'
            data = root / 'Sample_Data'
            data.mkdir(parents=True)
            sample = Path(work) / 'texture.resS'
            # Unaligned texture boundary exercises a base ending in the target block.
            raw = random.Random(123).randbytes(32768) * 16 + bytes(32768)
            target = bytearray(raw)
            target[1301] ^= 42
            sample.write_bytes(raw + target)
            source = data / 'data.unity3d'
            unity_diff.pack.build_bundle([(sample.name, sample, 0)], source, '2022.3.5f1')
            expected = source.read_bytes()
            for mode in ('lz4hc', 'lzma'):
                store = Path(work) / mode
                with patch.object(unity_diff, 'ranges', return_value=[([0, len(raw)], len(raw))]):
                    unity_diff.process(root, data, store, mode)
                restored = Path(work) / (mode + '-restored')
                unity_diff.process(store, store/data.name, restored, mode, restore=True)
                self.assertEqual((restored/data.name/source.name).read_bytes(), expected)
                archive = store/data.name/'data.unity3d.dcu'
                cache = BlockCache(150000)
                reader = Archive(archive, cache)
                self.assertEqual(reader.read(reader.size, 123), b'')
                self.assertEqual(reader.read(0, 8), b'UnityFS\0')
                self.assertEqual(reader.rebuilds, 0)
                for boundary in reversed(reader.original):
                    self.assertEqual(reader.read(boundary-7, 8500), expected[boundary-7:boundary+8493])
                self.assertLessEqual(cache.peak, cache.limit)
                direct = Archive(archive, cache, direct=True)
                virtual = Path(work)/(mode+'.bundle')
                with patch.object(unity_diff, 'compress', side_effect=AssertionError('unexpected recompression')):
                    virtual.write_bytes(direct.read(0, direct.size+1))
                self.assertEqual(unity_diff.pack.scan_bundle(virtual), unity_diff.pack.scan_bundle(source))
                with archive.open('ab') as stream:
                    stream.write(b'bad')
                with self.assertRaises(ValueError):
                    Archive(archive, cache)
                failed = Path(work) / 'failed'
                with self.assertRaises(ValueError):
                    unity_diff.process(store, store/data.name, failed, mode, restore=True)
                self.assertFalse(failed.exists())
                self.assertFalse(list(Path(work).glob('.unity-diff-*')))
                self.assertEqual(source.read_bytes(), expected)
