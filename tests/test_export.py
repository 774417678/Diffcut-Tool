from pathlib import Path
import json
import shutil
import sys
import tempfile
import unittest
from unittest.mock import patch
from PIL import Image

sys.path.insert(0, str(Path(__file__).resolve().parents[1]/'app/rpg'))
import delta as d
import nw_runtime as nw


class ExportTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.base = Path(tmp.name)
        self.src = self.base/'original'
        self.lib = self.base/'library'
        self.lib.mkdir()
        self.cut = self.lib/'demo'
        self.web = self.src/'www'
        self.pic = self.web/'img/pictures'
        for folder in (self.pic, self.web/'js/plugins', self.web/'data', self.web/'save'):
            folder.mkdir(parents=True)
        (self.web/'index.html').write_bytes(b'<body>original</body>')
        (self.web/'js/rpg_core.js').touch()
        (self.web/'save/slot').write_bytes(b'save')
        (self.src/'Game.exe').write_bytes(b'entry')
        (self.src/'package.json').write_text('{"main":"www/index.html"}')
        self.key = bytes(range(16))
        (self.web/'data/System.json').write_text(json.dumps({'encryptionKey':self.key.hex()}))
        for name in ('a', 'b'):
            im = Image.new('RGBA',(512,512),(30,80,90,222))
            if name=='b':im.putpixel((2,3),(154,10,180,0))
            p = self.pic/(name+'.png')
            im.save(p,compress_level=0)
            buf = p.read_bytes();p.unlink()
            p.with_suffix('.rpgmvp').write_bytes(d._png_prefix(self.key)+buf[16:])
        self.plugin = self.web/'js/plugins/BB_CustomSaveWindow.js'
        self.plugin.write_text('if(index == 0 && SceneManager._scene.constructor === Scene_Save){var info = DataManager.loadSavefileInfo(id);this.drawContents(info, rect, valid);info.title;}')
        self.cache = self.base/'runtime'
        m = patch.multiple(nw,CACHE=self.cache,CATALOG={})
        m.start();self.addCleanup(m.stop)

    def export(self,mode='full',saves=False):
        dst=self.base/mode
        d.export_game(self.cut,'MV',dst,mode,'.diffcut-nw' if (self.cut/nw.MARKER).exists() else 'Game.exe',saves,self.lib)
        return dst

    def test_combined_and_full(self):
        for name in nw.REQUIRED-{'nw.exe'}:(self.src/name).write_bytes(name.encode())
        (self.src/'lastLoadedTrsFile').write_text('translation')
        Image.new('RGBA',(192,192),(1,2,3,210)).save(self.pic/'c.png',compress_level=0)
        # Protected folder: a real mixed export must keep these two images exact.
        protected=self.web/'img/system';protected.mkdir()
        for p in self.pic.glob('*.rpgmvp'):p.rename(protected/p.name)
        result=d.build(self.src,'MV',self.cut,shared=True,exe='Game.exe',webp=2,webp_quality=85)
        self.assertEqual((result['deltas'],result['webp']),(1,1))
        self.assertIn(d.REPO,(self.cut/d.HELP_FILE).read_text('utf-8-sig'))
        note=json.loads((self.cut/d.PARAM_FILE).read_text('utf8'))
        self.assertEqual(note['image']['quality'],85);self.assertNotIn('audio',note)
        (self.cut/'.delta-user').mkdir();(self.cut/'.delta-user/private').touch()
        kept=self.export('keep',True);full=self.export()
        for folder in (kept,full):
            self.assertEqual((folder/'Game.exe').read_bytes(),b'entry')
            self.assertTrue((folder/'nw.dll').is_file())
            self.assertFalse((folder/nw.MARKER).exists() or (folder/nw.RECEIPT).exists())
            self.assertFalse((folder/'.delta-user').exists())
            self.assertEqual(json.loads((folder/d.PARAM_FILE).read_text('utf8')),note)
        self.assertTrue((self.cut/nw.MARKER).is_file());self.assertFalse((self.cut/'Game.exe').exists())
        self.assertTrue((kept/d.HELP_FILE).exists());self.assertFalse((full/d.HELP_FILE).exists())
        self.assertTrue((kept/'www/save/slot').exists());self.assertFalse((full/'www/save').exists())
        self.assertTrue((kept/'www/js/cgt-index.json').is_file());self.assertFalse(list((full/'www/js').glob('cgt-*')))
        self.assertEqual((full/'www/index.html').read_bytes(),(self.web/'index.html').read_bytes())
        self.assertEqual((full/self.plugin.relative_to(self.src)).read_bytes(),self.plugin.read_bytes())
        for p in protected.glob('*.rpgmvp'):
            self.assertEqual(d.rgba(p).tobytes(),d.rgba(full/p.relative_to(self.src)).tobytes())
        with Image.open(full/'www/img/pictures/c.png') as im,Image.open(kept/'www/img/pictures/c.png') as packed:
            self.assertEqual((im.format,packed.format),('PNG','WEBP'))
            self.assertEqual(im.convert('RGBA').tobytes(),packed.convert('RGBA').tobytes())

    def test_import_embedded_delta(self):
        d.build(self.src,'MV',self.cut,shared=False,exe='Game.exe')
        js=self.cut/'www/js'
        loader=js/'cgt-delta.js'
        original=loader.read_bytes()
        loader.write_bytes(original+b'// custom')
        self.assertFalse(d.import_loader(self.cut,'MV')['shared'])
        self.assertEqual(loader.read_bytes(),original+b'// custom')
        loader.write_bytes(original)
        extra=js/'cgt-png/extra.js'
        extra.write_bytes(b'custom')
        self.assertFalse(d.import_loader(self.cut,'MV')['shared'])
        self.assertTrue(extra.exists())
        extra.unlink()
        for text in [loader, js/'cgt-png/LICENSE', js/'cgt-png/png.js']:
            text.write_bytes(text.read_bytes().replace(b'\r\n', b'\n').replace(b'\n', b'\r\n'))
        self.assertTrue(d.import_loader(self.cut,'MV')['shared'])
        self.assertFalse(loader.exists() or (js/'cgt-png').exists() or (js/d.PNG_ADDON).exists())
        self.assertFalse(d.import_loader(self.cut,'MV')['shared'])
        dest=self.export('keep',True)
        self.assertEqual((dest/'www/js/cgt-delta.js').read_bytes(),original)

    def test_import_delta_runtime_reuse(self):
        for name in nw.REQUIRED-{'nw.exe'}:
            (self.src/name).write_bytes(name.encode())
        d.build(self.src,'MV',self.cut,shared=False,exe='Game.exe')
        for number in (1,2):
            work=self.base/('.dt-%016x'%number)
            stage=work/'out'
            (self.cache/work.name).mkdir(parents=True)
            shutil.copytree(self.cut,stage)
            with patch.dict(d.os.environ,DIFFCUT_STAGE=str(work)):
                result=d.import_delta(stage,'MV','Game.exe')
            self.assertTrue(result['shared'])
            self.assertEqual(result['added']>0,number==1)
            self.assertTrue((stage/d.EXTERNAL_MARKER).is_file())
            self.assertFalse((stage/'Game.exe').exists())
            nw.manage(stage,result['key'],rollback=True)
            self.assertEqual((stage/'Game.exe').read_bytes(),b'entry')
        self.assertTrue((self.cut/'Game.exe').is_file())

    def test_dctool_still_bundles_runtime_and_reexports(self):
        for name in nw.REQUIRED-{'nw.exe'}:(self.src/name).write_bytes(name.encode())
        d.build(self.src,'MV',self.cut,shared=True,exe='Game.exe')
        dest=self.export('dctool',True)
        js=dest/'www/js'
        self.assertTrue((dest/d.EXTERNAL_MARKER).exists())
        for name in nw.REQUIRED:
            name='Game.exe' if name=='nw.exe' else name
            self.assertEqual((dest/name).read_bytes(),(self.src/name).read_bytes())
        self.assertFalse((dest/nw.MARKER).exists() or (dest/nw.RECEIPT).exists())
        self.assertFalse((js/'cgt-delta.js').exists() or (js/'cgt-png').exists())
        self.assertTrue((js/'cgt-index.json').exists())
        self.assertIn(d.EXTERNAL_TAG,(dest/'www/index.html').read_bytes())
        self.assertIn('2.4.1',(dest/d.HELP_FILE).read_text('utf-8-sig'))
        self.assertTrue((dest/'www/save/slot').exists())
        with patch.object(nw,'CACHE',self.base/'empty'):
            for mode in ['keep','full','dctool']:
                new=self.base/('second-'+mode)
                d.export_game(dest,'MV',new,mode,'Game.exe')
                self.assertEqual((new/d.EXTERNAL_MARKER).exists(),mode=='dctool')
                self.assertEqual((new/'www/js/cgt-delta.js').exists(),mode=='keep')
                self.assertEqual((new/'www/js/cgt-png/png.js').exists(),mode=='keep')
                self.assertEqual((new/'www/js/cgt-index.json').exists(),mode!='full')
                self.assertTrue((new/'nw.dll').exists())
                if mode=='full':self.assertEqual((new/'www/index.html').read_bytes(),(self.web/'index.html').read_bytes())
        (dest/d.EXTERNAL_MARKER).write_text('invalid')
        with self.assertRaises(ValueError):d.export_game(dest,'MV',self.base/'bad','keep','Game.exe')
        self.assertFalse((self.base/'bad').exists())
        (self.cache/(self.cut/nw.MARKER).read_text()/'nw.dll').unlink()
        with self.assertRaises(ValueError):d.export_game(self.cut,'MV',self.base/'missing','dctool',nw.MARKER)
        self.assertFalse((self.base/'missing').exists())

    def test_no_loss_and_legacy(self):
        d.build(self.src,'MV',self.cut)
        self.assertFalse((self.cut/d.PARAM_FILE).exists())
        idx=self.cut/'www/js/cgt-index.json';obj=json.loads(idx.read_text());obj['version']=1
        for row in obj['files']:
            path=self.cut/'www'/row['name'];path.rename(str(path)+'.cgtd');row.pop('prefix')
        idx.write_text(json.dumps(obj));(self.cut/d.HELP_FILE).unlink()
        (self.cut/'www/js/cgt-audio.json').write_text(json.dumps(dict(version=1,quality=5,count=7,saved=77,codec='vorbis')))
        for mode in ['full','keep']:
            dst=self.export(mode)
            self.assertEqual(json.loads((dst/d.PARAM_FILE).read_text('utf8'))['audio']['quality'],5)
            self.assertEqual((dst/d.HELP_FILE).exists(),mode=='keep')
        self.assertFalse(list((self.base/'full').rglob('*.cgtd')))

    def test_no_publish_on_corruption_or_escape(self):
        d.build(self.src,'MV',self.cut)
        idx=self.cut/'www/js/cgt-index.json';obj=json.loads(idx.read_text());row=obj['files'][0]
        name=row['name']
        for bad in ['img/../../escape.png','img/../save/slot.png','img/x:extra.png','img/a\\b.png',row['base']]:
            row['name']=bad;idx.write_text(json.dumps(obj))
            with self.assertRaises(ValueError):self.export()
            self.assertFalse((self.base/'full').exists())
        row['name']=name;idx.write_text(json.dumps(obj));(self.cut/'www'/name).write_bytes(b'CGTDELTA')
        with self.assertRaises(ValueError):self.export()
        with self.assertRaises(ValueError):self.export('keep')
        self.assertFalse(list(self.base.glob('.diffcut-export-*')))
        self.assertFalse((self.base/'full').exists())
        with self.assertRaises(ValueError):d.export_game(self.cut,'MV',self.cut/'child','keep','Game.exe')
        with self.assertRaises(FileExistsError):d.export_game(self.cut,'MV',self.src,'full','Game.exe')

    def test_unity_copy(self):
        shutil.copytree(self.src,self.cut)
        (self.cut/'Game_Data').mkdir();(self.cut/'Game_Data/data.unity3d').write_bytes(b'untouched')
        dst=self.base/'unity';d.export_game(self.cut,'Unity',dst,'copy','Game.exe')
        self.assertEqual((dst/'Game_Data/data.unity3d').read_bytes(),b'untouched')
        self.assertFalse((dst/d.HELP_FILE).exists())
        with self.assertRaises(ValueError):d.export_game(self.cut,'Unity',self.base/'bad','full','Game.exe')

    def test_conflicting_readme(self):
        (self.src/d.HELP_FILE).write_text('user file')
        with self.assertRaisesRegex(ValueError,'同名'):d.build(self.src,'MV',self.cut)
        self.assertEqual((self.src/d.HELP_FILE).read_text(),'user file');self.assertFalse(self.cut.exists())
