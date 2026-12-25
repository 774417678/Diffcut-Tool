from pathlib import Path
from tempfile import TemporaryDirectory
from unittest import TestCase, skipUnless
import json
import os
import sys
import unittest
import shutil

sys.path.insert(0, str(Path(__file__).resolve().parents[1]/'app/rpg'))
import delta
import rgss


class RgssTests(TestCase):
    def setUp(self):
        temp = TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.source = self.root/'original'
        self.source.mkdir()
        (self.source/'Game.exe').write_bytes(b'fixture')
        (self.source/'Game.ini').write_bytes(b'[Game]')
        self.payload = bytes(range(256))*100

    def cut(self, engine):
        name = rgss.ARCHIVES[engine]
        (self.source/name).write_bytes(self.payload)
        out = self.root/engine
        result = delta.build(self.source, engine, out, exe='Game.exe')
        self.assertLess(result['after'], result['before'])
        self.assertEqual((self.source/name).read_bytes(), self.payload)
        self.assertFalse((out/name).exists())
        return out, out/name

    def test_loose_png_layouts(self):
        from PIL import Image
        for engine,folder in [('XP','Graphics'),('VX Ace','CG')]:
            with self.subTest(engine=engine), TemporaryDirectory(dir=self.root) as work:
                root=Path(work)/'input'
                images=root/folder
                images.mkdir(parents=True)
                for item in ('Game.exe','Game.ini'):
                    shutil.copy2(self.source/item,root/item)
                (root/'save').mkdir()
                (root/'save/slot').write_bytes(b'local')
                im=Image.frombytes('RGBA',(128,128),os.urandom(128*128*4))
                im.save(images/'1.png')
                im.putpixel((2,2),(0,0,0,0))
                im.save(images/'2.png')
                dest=Path(work)/'result'
                result=delta.build(root,engine,dest,exe='Game.exe')
                size=lambda tree:sum(f.stat().st_size for f in tree.rglob('*') if f.is_file())
                self.assertEqual((result['before'],result['after']),(size(root),size(dest)))
                self.assertLess(size(dest),size(root))
                self.assertEqual((dest/'save/slot').read_bytes(),b'local')
                self.assertFalse((dest/folder/'2.png').exists())
                restored=Path(work)/'restored'
                delta.export_game(dest,engine,restored,'full','Game.exe',True)
                with Image.open(restored/folder/'2.png') as image:
                    self.assertEqual(image.convert('RGBA').tobytes(),im.tobytes())

    def test_no_gain(self):
        dest=self.root/'tiny'
        with self.assertRaises(ValueError):
            delta.build(self.source,'XP',dest,exe='Game.exe')
        self.assertFalse(dest.exists())

    def test_export(self):
        for engine in ('XP','VX Ace'):
            with self.subTest(engine=engine):
                out, target = self.cut(engine)
                dest = self.root/(engine+'-restored')
                delta.export_game(out,engine,dest,'full','Game.exe',True)
                self.assertEqual((dest/target.name).read_bytes(),self.payload)
                self.assertFalse((dest/rgss.MARKER).exists())
                self.assertFalse(target.exists())

    def test_corruption_and_traversal(self):
        out,target = self.cut('XP')
        store = out/rgss.MARKER
        index = store/'index.json'
        manifest = json.loads(index.read_text(encoding='utf8'))
        row = manifest['files'][0]
        (store/row['blob']).write_bytes(b'corrupt')
        with self.assertRaises(ValueError):
            rgss.expand(out,[])
        self.assertFalse(target.exists())
        for bad in ('../Game.ini', 'Graphics/../x.png','Graphics/D:/x.png','Game.exe'):
            with self.assertRaises(ValueError):
                rgss.resource(out,bad)

    @skipUnless(os.name=='nt','Windows session lock')
    def test_session(self):
        out,target = self.cut('XP')
        with rgss.session(out):
            self.assertEqual(target.read_bytes(),self.payload)
            with self.assertRaises(RuntimeError):
                with rgss.session(out):
                    self.fail('duplicate launch')
        self.assertFalse(target.exists())
        target.write_bytes(b'local')
        with self.assertRaises(FileExistsError):
            with rgss.session(out):
                self.fail('existing resource overwritten')
        self.assertEqual(target.read_bytes(),b'local')
        target.unlink()
        with rgss.session(out):
            target.write_bytes(b'modified')
        self.assertEqual(target.read_bytes(),b'modified')

if __name__ == '__main__':
    unittest.main()
