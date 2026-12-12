import os,sys,json,runpy
from pathlib import Path
if __name__=='__main__':
 cfg=json.loads(sys.stdin.buffer.readline().decode('utf-8-sig'));base=Path(__file__).resolve().parent/'engine'/'unityfs-container-portable';root=Path(cfg['root']).resolve();exe=root/cfg['exe'];data=exe.with_name(exe.stem+'_Data');assert exe.parent==root and exe.is_file() and data.is_dir()
 os.chdir(base);sys.path.insert(0,str(base));sys.argv=[str(base/'pack.py'),'--root',str(root),'--yes']
 if cfg.get('dest'):sys.argv.extend(['--dest',cfg['dest']])
 if cfg.get('lzma'):sys.argv.append('--lzma')
 if cfg.get('crunch'):sys.argv.append('--crunch')
 if cfg.get('preview'):sys.argv.append('--dry-run')
 import pack
 match=pack.locate(root)
 if not match or match[0].resolve()!=root or match[1].resolve()!=data.resolve():raise ValueError('Selected EXE does not match Unity build')
 sys.exit(pack.main())
