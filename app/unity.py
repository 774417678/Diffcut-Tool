import os,sys,json,runpy
from pathlib import Path
if __name__=='__main__':
 cfg=json.loads(sys.stdin.buffer.readline().decode('utf-8-sig'));base=Path(__file__).resolve().parent/'engine'/'unityfs-container-portable';root=Path(cfg['root']).resolve();exe=root/cfg['exe'];data=exe.with_name(exe.stem+'_Data');assert exe.parent==root and exe.is_file() and data.is_dir()
 os.chdir(base);sys.path.insert(0,str(base));sys.argv=[str(base/'pack.py'),'--root',str(root),'--yes']
 if cfg.get('dest'):sys.argv.extend(['--dest',cfg['dest']])
 if cfg.get('with_bundles') is True:sys.argv.append('--with-bundles')
 if cfg.get('lzma'):sys.argv.append('--lzma')
 if cfg.get('crunch'):
  quality,threads=cfg.get('quality',255),cfg.get('threads',6)
  if type(quality) is not int or not 1<=quality<=255 or type(threads) is not int or not 1<=threads<=16:
   raise ValueError('无效的 Crunch 参数')
  sys.argv.extend(['--crunch','--quality',str(quality),'--threads',str(threads)])
 if cfg.get('preview'):sys.argv.append('--dry-run')
 import pack
 match=pack.locate(root)
 if not match or match[0].resolve()!=root or match[1].resolve()!=data.resolve():raise ValueError('Selected EXE does not match Unity build')
 sys.exit(pack.main())
