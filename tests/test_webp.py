import io
from contextlib import redirect_stdout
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

    def test_encoder_limits(self):
        with patch.object(delta.os,'cpu_count',return_value=12):
            self.assertEqual(delta._webp_workers(16,1<<20,16<<30),12)
            self.assertEqual(delta._webp_workers(8,1<<20,16<<30),8)
            self.assertEqual(delta._webp_workers(16,64<<20,512<<20),1)
            self.assertEqual(delta._webp_workers(16,16<<20,2<<30),3)

    def test_feature_reuse_is_window_bounded(self):
        raw=self.picture.read_bytes()
        for name in ('b','y','z'):
            self.picture.with_name(name+'.png').write_bytes(raw)
        for i in range(4):
            Image.new('RGBA',(200+i,100)).save(self.picture.with_name(f'm{i}.png'),compress_level=0)
        with patch.object(delta,'feature',wraps=delta.feature) as feature:
            result=delta.build(self.web,'MZ',self.base/'out',workers=1)
        self.assertEqual(feature.call_count,6)
        self.assertEqual(result['deltas'],3)
        rows=json.loads((self.base/'out/js/cgt-index.json').read_bytes())['files']
        self.assertTrue(all(row['base']=='img/pictures/a.png' for row in rows))

    def test_webp_reuse_respects_content_and_lossy_folders(self):
        raw=self.picture.read_bytes()
        duplicate=self.picture.with_name('b.png')
        duplicate.write_bytes(raw)
        other=self.picture.with_name('c.png')
        image=self.im.copy()
        image.putpixel((2,0),(7,12,240,255))
        image.save(other,compress_level=0)
        self.assertEqual(other.stat().st_size,len(raw))
        protected=self.web/'img/system/d.png'
        protected.write_bytes(raw)
        dest=self.base/'out'
        with patch.object(delta,'plan',return_value=[]),patch.object(delta,'webp_bytes',wraps=delta.webp_bytes) as encode:
            result=delta.build(self.web,'MZ',dest,webp=2)
        self.assertEqual(encode.call_count,2)
        self.assertEqual(result['webp'],3)
        self.assertEqual((dest/'img/system/d.png').read_bytes(),raw)
        self.assertEqual((dest/'img/pictures/a.png').read_bytes(),(dest/'img/pictures/b.png').read_bytes())
        self.assertNotEqual((dest/'img/pictures/a.png').read_bytes(),(dest/'img/pictures/c.png').read_bytes())
        savings=sum(p.stat().st_size-(dest/p.relative_to(self.web)).stat().st_size for p in (self.picture,duplicate,other))
        self.assertEqual(result['webp_saved'],savings)

    def test_failed_encoder_does_not_publish_partial_queue(self):
        dest=self.base/'out'
        for i in range(6):
            Image.new('RGBA',(200+i,100)).save(self.picture.with_name(f'{i}.png'),compress_level=0)
        with patch.object(delta,'webp_bytes',side_effect=OSError('encoding failed')) as encode:
            with self.assertRaisesRegex(OSError,'encoding failed'):
                delta.build(self.web,'MZ',dest,workers=1,webp=1)
        self.assertLessEqual(encode.call_count,2)
        self.assertFalse(dest.exists())
        self.assertFalse(list(self.base.glob('.delta-*')))
        self.assertEqual(delta.build(self.web,'MZ',dest,workers=1,webp=1)['webp'],7)

    def test_low_memory_webp_order(self):
        for name,width in [('z.png',320),('b.png',192)]:
            Image.new('RGBA',(width,144),(1,2,3,0)).save(self.picture.with_name(name),compress_level=0)
        with patch.object(delta,'_available_memory',return_value=32<<20),redirect_stdout(io.StringIO()) as log:
            delta.build(self.web,'MZ',self.base/'out',workers=8,webp=1)
        self.assertIn('1 线程 · 保护',log.getvalue())
        info=json.loads((self.base/'out/js/cgt-webp.json').read_bytes())
        self.assertEqual(info['files'],['img/pictures/a.png','img/pictures/b.png','img/pictures/z.png'])

    def test_background_copy_failure_aborts_publication(self):
        self.picture.with_name('b.png').write_bytes(self.picture.read_bytes())
        dest=self.base/'out'
        with patch.object(delta.shutil,'copyfileobj',side_effect=OSError('copy failed')):
            with self.assertRaisesRegex(OSError,'copy failed'):
                delta.build(self.web,'MZ',dest,workers=1)
        self.assertFalse(dest.exists())
        self.assertFalse(list(self.base.glob('.delta-*')))
        self.assertEqual(delta.build(self.web,'MZ',dest,workers=1)['deltas'],1)

    def test_apng_plugin_log_and_webp_guard(self):
        self.picture.with_name('b.png').write_bytes(self.picture.read_bytes())
        Image.new('RGB', (201, 100)).save(self.picture.with_name('c.png'), compress_level=0)
        for enabled,mode in [(True,0),(True,1),(True,2),(False,1)]:
            entry={'status':enabled,'description':'animation','name':'PixiApngAndGif'}
            (self.web/'js/plugins.js').write_text('var $plugins = '+json.dumps([entry])+';')
            with redirect_stdout(io.StringIO()) as log:
                result=delta.build(self.web,'MZ',self.base/f'{enabled}-{mode}',webp=mode)
            self.assertEqual(log.getvalue().count('PixiApngAndGif'),int(enabled))
            self.assertEqual((result['deltas'],result['webp']),(1,int(not enabled)))

    def test_apng_file_guards_missing_disabled_and_broken_config(self):
        plugins = self.web / 'js/plugins'
        plugins.mkdir()
        (plugins / 'PixiApngAndGif.js').touch()
        self.picture.with_name('b.png').write_bytes(self.picture.read_bytes())
        Image.new('RGB', (201, 100)).save(self.picture.with_name('c.png'), compress_level=0)
        for i, config in enumerate([None, '[{"name":"PixiApngAndGif","status":false}]', 'broken']):
            if config is not None:
                (self.web / 'js/plugins.js').write_text(config)
            with redirect_stdout(io.StringIO()) as log:
                result = delta.build(self.web, 'MZ', self.base / str(i), webp=1 + i % 2)
            self.assertEqual(log.getvalue().count('PixiApngAndGif.js'), 1)
            self.assertEqual((result['deltas'], result['webp']), (1, 0))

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
            if mode==2:
                self.assertEqual((result['deltas'],result['webp']),(0,3))
                self.assertFalse((dest/'js/cgt-index.json').exists())
                self.assertEqual((dest/'img/pictures/a.png').read_bytes(),(dest/'img/pictures/b.png').read_bytes())
                self.assertTrue((dest/'img/pictures/b.png').read_bytes().startswith(b'RIFF'))
                continue
            self.assertEqual((result['deltas'], result['webp']), (1, int(mode!=0)))
            self.assertEqual((dest/'img/pictures/a.png').read_bytes(), raw)
            self.assertTrue((dest/'img/pictures/b.png').read_bytes().startswith(b'CGTDELTA'))
            self.assertEqual((dest/'js/cgt-webp.json').exists(), mode!=0)

    def test_reject_larger_webp(self):
        self.im.save(self.picture, optimize=True)
        with patch.object(Image.Image, 'save', lambda im,stream,**kwargs: stream.write(bytes(10000))):
            self.assertIsNone(delta.webp_bytes(self.picture,self.web,None,False,6,100))
