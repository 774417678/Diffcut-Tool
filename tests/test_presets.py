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
import struct
from PIL import Image

APP = Path(__file__).resolve().parents[1] / 'app'
sys.path.insert(0, str(APP / 'rpg'))
import codec
import pixels
import delta


class PresetTests(unittest.TestCase):
    @unittest.skipUnless(pixels.native_restore, 'Build with libdeflate first')
    def test_restoration_and_invalid_streams(self):
        w,h=97,65
        base=bytes(w*h*4)
        for target in (base[:-4]+b'abc\0',os.urandom(len(base))):
            payload=pixels.encode(base,target,w,h)
            header=list(codec._HEADER.unpack_from(payload))
            stream=payload[codec._HEADER.size:]
            self.assertEqual(pixels.restore(base,w,h,stream,header[2],header[7]),target)
            self.assertEqual(codec.decode(base,payload,w,h,restore=pixels.restore),target)
            bad=[stream[:-1],stream+b'junk']
            if header[2]==1:
                body=zlib.decompress(stream)
                bad.extend([zlib.compress(body[:4]+b'\xff'*4+body[8:]),
                            zlib.compress(body[:8]+bytes(len(body)-8))])
            for corrupt in bad:
                header[8]=len(corrupt)
                with self.assertRaises(ValueError):
                    codec.decode(base,codec._HEADER.pack(*header)+corrupt,w,h,restore=pixels.restore)

    def test_payload_budget(self):
        base=bytes(32*32*4)
        for target in (base,os.urandom(len(base))):
            data=pixels.encode(base,target,32,32)
            self.assertEqual(pixels.encode(base,target,32,32,max_size=len(data)),data)
            self.assertIsNone(pixels.encode(base,target,32,32,max_size=len(data)-1))

    @unittest.skipUnless(pixels.native_features, 'Build the native feature module first')
    def test_native_features_match_pillow(self):
        with tempfile.TemporaryDirectory() as folder:
            path=Path(folder)/'sample.png'
            for size in [(9,8),(10,9),(97,145),(640,359)]:
                image=Image.frombytes('RGBA',size,os.urandom(size[0]*size[1]*4))
                image.save(path)
                expected=delta.feature(path)
                actual=delta.feature(path,True)
                self.assertEqual(actual['dhash'],expected['dhash'])
                self.assertTrue((actual['sample']==expected['sample']).all())
                self.assertEqual(actual['raw'],image.tobytes())

    @unittest.skipUnless(pixels.native_decode, 'Build with libdeflate first')
    def test_indexed_transparency(self):
        image=Image.frombytes('P',(256,4),bytes(range(256))*4)
        image.putpalette(bytes(range(256))*3)
        stream=io.BytesIO()
        image.save(stream,format='PNG',transparency=bytes([0,128,254]))
        with Image.open(stream) as original:
            raw=pixels.decode_png(stream.getvalue(),*image.size)
            self.assertEqual(raw,original.convert('RGBA').tobytes())

    @unittest.skipUnless(pixels.native_decode, 'Build with libdeflate first')
    def test_native_png_filters(self):
        def chunk(tag,data):
            return struct.pack('>I',len(data))+tag+data+struct.pack('>I',zlib.crc32(tag+data))
        for w in (1,2,3,4,5,7,16,33,128):
            header=struct.pack('>IIBBBBB',w,10,8,6,0,0,0)
            for first in range(5):
                with self.subTest(width=w,first=first):
                    rows=b''.join(bytes([(i+first)%5])+os.urandom(4*w) for i in range(10))
                    data=zlib.compress(rows)
                    png=(delta.PNG_START[:8]+chunk(b'IHDR',header)+chunk(b'IDAT',data[:4])+
                         chunk(b'IDAT',data[4:])+chunk(b'IEND',b''))
                    with Image.open(io.BytesIO(png)) as image:
                        self.assertEqual(pixels.decode_png(png,w,10),image.tobytes())
                    self.assertIsNone(pixels.decode_png(png[:-12],w,10))
                    self.assertIsNone(pixels.decode_png(png,w,9))

    @unittest.skipUnless(pixels.native_compress, 'Build with libdeflate first')
    def test_native_compression_levels_and_fallback(self):
        base=bytes(97*65*4)
        for target in (base[:-4]+b'abc\0',os.urandom(len(base))):
            for level in (1,3,6,9):
                with patch.object(pixels,'native_compress',wraps=pixels.native_compress) as compress:
                    payload=pixels.encode(base,target,97,65,level)
                    self.assertEqual(compress.call_args.args[2],level)
                self.assertEqual(codec.decode(base,payload,97,65),target)
            with patch.object(pixels,'native_compress',return_value=0):
                self.assertEqual(codec.decode(base,pixels.encode(base,target,97,65),97,65),target)

    @unittest.skipUnless(pixels.native_diff, 'Build the native delta module first')
    @patch.object(pixels,'native_compress',None)
    def test_native_delta_matches_numpy(self):
        for w,h in [(1,1),(1,129),(97,65),(32,96),(128,128)]:
            base=bytes(w*h*4)
            for target in (base,base[:-4]+b'abc\0',b'abcd'*(w*h)):
                with patch.object(pixels,'native_diff',None):
                    expected=pixels.encode(base,target,w,h)
                actual=pixels.encode(base,target,w,h)
                self.assertEqual(actual,expected)
                self.assertEqual(codec.decode(base,actual,w,h),target)

    @patch.object(pixels,'native_compress',None)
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
        self.assertEqual(self.unity_argv(), ['--threads', '6'])
        self.assertEqual(self.unity_argv(with_bundles=False), ['--threads', '6'])
        self.assertEqual(self.unity_argv(with_bundles=True, preview=True), ['--with-bundles', '--dry-run', '--threads', '6'])
        self.assertEqual(self.unity_argv(lzma=True, quality=99), ['--lzma', '--threads', '6'])
        self.assertEqual(self.unity_argv(crunch=True), ['--crunch', '--quality', '255', '--threads', '6'])
        self.assertEqual(self.unity_argv(lzma=True, crunch=True, quality=192, threads=4, preview=True),
                         ['--lzma', '--crunch', '--quality', '192', '--dry-run', '--threads', '4'])
        with self.assertRaises(ValueError):
            self.unity_argv(crunch=True, quality=256)
