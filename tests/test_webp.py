import io
import json
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

from PIL import Image, features

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'app/rpg'))
import delta


@unittest.skipUnless(features.check('webp'), 'Requires Pillow WebP')
class WebPTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.base = Path(tmp.name)
        self.web = self.base / 'source'
        for sub in ['js', 'data', 'img/pictures', 'img/system', 'img/save']:
            (self.web / sub).mkdir(parents=True)
        (self.web / 'js/rmmz_core.js').touch()
        (self.web / 'index.html').write_bytes(b'<body></body>')
        self.key = bytes(range(16))
        (self.web / 'data/System.json').write_text(json.dumps({'encryptionKey': self.key.hex()}))
        self.picture = self.web / 'img/pictures/a.png'
        self.im = Image.new('RGBA', (256, 256), (55, 88, 233, 220))
        self.im.putpixel((1, 0), (253, 3, 179, 0))
        self.im.save(self.picture, compress_level=0)

    def test_settings_domain(self):
        for kw in [dict(webp=True), dict(webp=3), dict(webp_method=7), dict(webp_method=-1),
                   dict(webp_quality=101), dict(webp_quality=-1), dict(webp_quality=1.0)]:
            with self.assertRaisesRegex(ValueError, 'WebP'):
                delta.build('missing', 'MZ', 'unused', **kw)

    def test_lossless_only_and_preserved_source(self):
        data = self.picture.read_bytes()
        dest = self.base / 'out'
        with patch.object(Image.Image, 'save', autospec=True, side_effect=Image.Image.save) as save:
            result = delta.build(self.web, 'MZ', dest, webp=1, webp_method=0, webp_quality=100)
            opts = save.call_args.kwargs
            self.assertEqual((opts['method'], opts['quality'], opts['lossless'], opts['exact']), (0, 100, True, True))
        self.assertEqual((result['deltas'], result['webp']), (0, 1))
        with Image.open(dest/'img/pictures/a.png') as im:
            self.assertEqual(im.format, 'WEBP')
            self.assertEqual(im.convert('RGBA').tobytes(), self.im.tobytes())
        self.assertEqual(self.picture.read_bytes(), data)
        with self.assertRaisesRegex(ValueError, '原版'):
            delta.build(dest, 'MZ', self.base/'second', webp=2)

    def test_lossy_envelope_alpha_and_protected_paths(self):
        raw = self.picture.read_bytes()
        wire = delta.MV_HEADER + bytes(a ^ b for a,b in zip(raw[:16], self.key)) + raw[16:]
        self.picture.unlink()
        pic = self.web/'img/pictures/test.png_'
        pic.write_bytes(wire)
        for name in ['img/system/test.png_', 'img/save/test.png_']:
            (self.web/name).write_bytes(wire)
        self.assertIsNone(delta.webp_bytes(pic, self.web, None, True, 4, 90))
        self.assertIsNone(delta.webp_bytes(pic, self.web, bytes(16), True, 4, 90))
        dest = self.base/'out'
        with patch.object(delta, 'plan', return_value=[]):
            delta.build(self.web, 'MZ', dest, webp=2, webp_method=6, webp_quality=0)
        b = (dest/'img/pictures/test.png_').read_bytes()
        self.assertEqual(b[:16], delta.MV_HEADER)
        decoded = bytes(b[16+i]^i for i in range(16)) + b[32:]
        with Image.open(io.BytesIO(decoded)) as im:
            self.assertEqual(im.format, 'WEBP')
            self.assertEqual(im.convert('RGBA').getchannel('A').tobytes(), self.im.getchannel('A').tobytes())
        for name in ['img/system/test.png_', 'img/save/test.png_']:
            self.assertEqual((dest/name).read_bytes(), wire)

    def test_preserve_base_and_delta(self):
        raw = self.picture.read_bytes()
        other = self.picture.with_name('b.png')
        other.write_bytes(raw)
        Image.new('RGB', (201, 100), (42, 2, 8)).save(self.picture.with_name('c.png'), compress_level=0)
        for mode in (0, 1, 2):
            dest = self.base/str(mode)
            result = delta.build(self.web, 'MZ', dest, webp=mode)
            self.assertEqual((result['deltas'], result['webp']), (1, int(mode!=0)))
            self.assertEqual((dest/'img/pictures/a.png').read_bytes(), raw)
            self.assertTrue((dest/'img/pictures/b.png').read_bytes().startswith(b'CGTDELTA'))
            self.assertEqual((dest/'js/cgt-webp.json').exists(), mode!=0)

    def test_reject_larger_webp(self):
        self.im.save(self.picture, optimize=True)
        with patch.object(Image.Image, 'save', lambda im,stream,**kwargs: stream.write(bytes(10000))):
            self.assertIsNone(delta.webp_bytes(self.picture,self.web,None,False,6,100))
