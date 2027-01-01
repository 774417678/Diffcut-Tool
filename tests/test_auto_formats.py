import unittest,sys,tempfile,shutil,json,io
from pathlib import Path
from PIL import Image
here=Path(__file__).resolve().parents[1]
sys.path.insert(0,str(here/'app/rpg'))
import delta,image_storage
class AutoTests(unittest.TestCase):
 def setUp(self):
  t=tempfile.TemporaryDirectory(dir=here);self.addCleanup(t.cleanup);self.tmp=Path(t.name);self.root=self.tmp/'src';self.root.mkdir()
 def runtime(self,ver='0.82.0',x64=True):
  data=bytearray(200);data[:2]=b'MZ';data[60:64]=(80).to_bytes(4,'little');data[80:86]=b'PE\0\0'+(b'\x64\x86' if x64 else b'\x4c\x01');data.extend(b'%ver\x00'+ver.encode()+b'\0%nwver');(self.root/'nw.dll').write_bytes(data)
 def test_runtime(self):
  for v,x64,enabled,expected in [('0.82.0',True,True,('auto','png',True)),('0.82.0',False,True,('auto','png',False)),('0.82.0',True,False,('auto','png',False)),('0.53.1',True,True,('auto','png',False)),('0.99.1',True,True,('auto','auto',False)),('unknown',True,True,('png','png',False))]:
   self.runtime(v,x64);self.assertEqual(image_storage.resolve_formats(self.root,'auto',enabled),expected)
 def test_explicit(self):
  self.runtime()
  for fmt in image_storage.FORMATS[:-1]:self.assertEqual(image_storage.resolve_formats(self.root,fmt,True),(fmt,fmt,False))
 def test_strict(self):
  with self.assertRaisesRegex(ValueError,'图像存储'):delta.build(self.root,'MV',self.tmp/'out',image_format='auto',webp_compensation='false')
 def test_alpha(self):
  p=self.root/'test.png'
  for alpha,enabled,expected in [(255,False,'webp'),(128,False,'png'),(128,True,'webp'),(0,False,'webp')]:
   im=Image.new('RGBA',(96,96),(19,20,60,alpha));im.save(p,compress_level=0);d,fmt=delta.independent_bytes(p,self.root,None,'auto',6,92,enabled);self.assertEqual(fmt,expected);self.assertEqual(Image.open(io.BytesIO(d)).convert('RGBA').tobytes(),im.tobytes())
 def test_guard_and_atlas(self):
  for i,(v,x64,guard,webp) in enumerate([('0.82.0',True,False,1),('0.82.0',False,False,1),('0.95.0',False,False,1),('unknown',True,False,0),('0.82.0',True,True,0)]):
   shutil.copytree(here.parent/'DCToolCompare284/inputs/MV16Gain',self.root,dirs_exist_ok=True);self.runtime(v,x64);js=self.root/'www/js'
   if guard:(js/'plugins.js').write_text('var $plugins = [{"name":"PixiApngAndGif","status":true}];')
   out=self.tmp/str(i);r=delta.build(self.root,'MV',out,image_format='auto',webp_compensation=True);self.assertEqual(r['webp'],webp);index=json.loads((out/'www/js/cgt-index.json').read_bytes());self.assertEqual([a['atlas']['format'] for a in index['files'] if 'atlas' in a],['png']*5)