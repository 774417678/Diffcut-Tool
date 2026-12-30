"""Build a mobile web game in an exclusive, disposable STORE archive."""
import os, sys, json, zipfile, stat, shutil
from pathlib import Path

SKIP_DIRS = {'save','saves','locales','swiftshader','nwjs','node_modules','.git','user data','crashpad','cache','gpuCache'.lower(),'__pycache__'}
SKIP_FILES = {'icudtl.dat','snapshot_blob.bin','v8_context_snapshot.bin','vk_swiftshader_icd.json','credits.html','debug.log','package-lock.json','game.ini','thumbs.db','desktop.ini'}
SKIP_SUFFIX = {'.exe','.dll','.pdb','.bat','.cmd','.ps1','.lnk','.msi','.node','.pak','.rpgsave','.rmmzsave','.rvdata2','.dmp','.log','.sav'}
LIMIT=32<<30

def check(path):
    info=path.lstat()
    if stat.S_ISLNK(info.st_mode) or getattr(info,'st_file_attributes',0)&0x400:
        raise ValueError('不支持链接：'+path.name)
    return info

def pack(root,dest):
    check(root)
    for web in (root,root/'www'):
        if not web.exists():continue
        check(web)
        if (web/'index.html').is_file() and (web/'data/System.json').is_file() and any((web/'js'/x).is_file() for x in ('rpg_core.js','rmmz_core.js')):break
    else:raise ValueError('仅支持含 index.html 和 data/System.json 的 MV / MZ 游戏目录')
    web=web.resolve(strict=True)
    if dest.resolve().is_relative_to(web):raise ValueError('发送缓存不能位于游戏内')
    files=[];total=0;seen=set()
    def scan(folder):
        nonlocal total
        for path in sorted(folder.iterdir()):
            info=check(path);key=path.name.casefold();rel=path.relative_to(web);name=rel.as_posix()
            if key in SKIP_DIRS or key.startswith(('.dc-','.diffcut-nw','.git')):continue
            if len(rel.parts)>46 or len(name)>=4000 or path.name.endswith((' ','.')) or any(ord(c)<32 or c in ':\\' for c in name) or len(path.name.encode())>255 or name.casefold() in seen:raise ValueError('不支持的路径：'+name[:100])
            seen.add(name.casefold())
            if stat.S_ISDIR(info.st_mode):scan(path);continue
            if key in SKIP_FILES or path.suffix.lower() in SKIP_SUFFIX:continue
            if not stat.S_ISREG(info.st_mode) or info.st_nlink!=1:raise ValueError('非常规文件或硬链接：'+name[:100])
            total+=info.st_size;files.append((path,name,info))
            if total>LIMIT or len(files)>100000:raise ValueError('游戏超过 32 GiB 或十万文件')
    scan(web)
    if shutil.disk_usage(dest.parent).free < total+(128<<20):raise ValueError('电脑临时空间不足')
    with zipfile.ZipFile(dest,'x',zipfile.ZIP_STORED,strict_timestamps=False) as z:
        for path,name,old in files:
            if not path.resolve(strict=True).is_relative_to(web) or not os.path.samestat(old,check(path)):raise ValueError('文件路径已变化')
            z.write(path,name);now=check(path)
            if old.st_size!=now.st_size or old.st_mtime_ns!=now.st_mtime_ns:raise ValueError('打包时游戏文件已变化')
    if dest.stat().st_size>LIMIT:raise ValueError('游戏包超过 32 GiB')

if __name__=='__main__':
    try:
        job=json.load(sys.stdin);pack(Path(job['root']),Path(job['dest']))
    except Exception as e:sys.exit(str(e))
