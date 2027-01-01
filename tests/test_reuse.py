from pathlib import Path as P
import sys,json,shutil,tempfile,hashlib,unittest,os,subprocess,struct
sys.path.insert(0,str(P(__file__).resolve().parents[1]/'app/rpg'))
import delta
class ReuseTests(unittest.TestCase):
 def test_pack(self):
  from PIL import Image
  with tempfile.TemporaryDirectory() as tmp:
   d=P(tmp);source=d/'original';web=source/'www';(web/'img/pictures').mkdir(parents=True);(web/'js').mkdir()
   (web/'index.html').write_text('<body></body>');(web/'js/rpg_core.js').write_text('Utils.RPGMAKER_VERSION = "1.6.2";');(source/'package.json').write_text('{}')
   (source/'nw.dll').write_bytes(b'MZ'+bytes(58)+struct.pack('<I',64)+b'PE\0\0\x4c\x01')
   a=web/'img/pictures/a.png';b=a.with_name('b.png');im=Image.new('RGBA',(768,768),(55,99,213,200));im.save(a,compress_level=0);shutil.copyfile(a,b)
   for mode in range(4):
    dest=d/str(mode);kw=dict(image_format='auto') if mode==3 else {}
    delta.build(source,'MV',dest,workers=2,delta_mode=mode,**kw)
    js=dest/'www/js';r=json.loads((js/'cgt-index.json').read_bytes())['files'][0]
    self.assertEqual(r['exactFile'],[hashlib.sha256(x.read_bytes()).hexdigest() for x in (a,dest/'www'/r['name'])]);self.assertTrue((js/'cgt-png/cgt-png-ia32.node').exists() or not (delta.HERE/'cgt-png/cgt-png-ia32.node').exists())
   b.write_bytes(a.read_bytes()+b'X');member={'prefix':''};adapter=delta.RPGImages(source,web,d);adapter.exact_copy(b,a,member,(dest/'www'/r['name']).read_bytes(),5000);self.assertNotIn('exactFile',member)
