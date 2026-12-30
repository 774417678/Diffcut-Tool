"""DCTool LAN worker. The ZIP and all output live in a single disposable job."""
from pathlib import Path
import json, os, re, shutil, stat, sys, zipfile
sys.path.insert(0, str(Path(__file__).resolve().parent))

LIMIT = 32 << 30
import time
def progress(job,step,n=0,total=0):
    now=time.monotonic()
    if getattr(progress,'phase',None)==step and now-progress.last<0.25 and n!=total:return
    progress.phase=step;progress.last=now
    try:
        (job/'meter.tmp').write_text(f'{step} {n} {total}',encoding='ascii')
        os.replace(job/'meter.tmp',job/'meter')
    except OSError:pass

def unpack(src, root):
    root.mkdir()
    total = 0
    names = set()
    with zipfile.ZipFile(src) as z:
        if len(z.filelist)>100000:
            raise ValueError("文件数超限")
        for i,item in enumerate(z.infolist()):
            progress(src.parent,2,i,len(z.filelist))
            name = item.filename.rstrip('/')
            parts = name.split('/')
            if (not name or item.orig_filename!=item.filename or len(parts)>46 or len(name)>4000
                or name.casefold() in names or item.flag_bits & 1 or stat.S_ISLNK(item.external_attr>>16)
                or item.compress_type!=zipfile.ZIP_STORED or item.compress_size!=item.file_size
                or any(not p or p.endswith(('.', ' ')) or re.search(r'[\\:*?"<>|\x00-\x1f]',p)
                    or Path(p).is_reserved() for p in parts)):
                raise ValueError("无效、重复或非 STORE 条目："+name[:80])
            names.add(name.casefold())
            total += item.file_size
            if total>LIMIT:raise ValueError("展开大小超过 32 GiB")
            dest = root.joinpath(*parts)
            if not dest.resolve().is_relative_to(root):raise ValueError("无效的条目路径")
            if item.is_dir():
                dest.mkdir(parents=True,exist_ok=True)
            else:
                dest.parent.mkdir(parents=True,exist_ok=True)
                with z.open(item) as reader,dest.open('xb') as writer:
                    shutil.copyfileobj(reader,writer,262144)
                if dest.stat().st_size!=item.file_size:raise IOError("ZIP 文件长度不符")

def run(job):
    import delta
    root=job/'source'
    unpack(job/'in.zip',root)
    (job/'in.zip').unlink()
    web=next((d for d in (root,root/'www') if (d/'index.html').is_file() and (d/'data/System.json').is_file()),None)
    if not web:raise ValueError("未找到 MV/MZ 网页目录")
    engine='MZ' if (web/'js/rmmz_core.js').is_file() else 'MV'
    dest=job/'result'
    # PC expects www for MV and a flat root for MZ. Preserve the phone layout.
    if engine=='MV' and web==root:
        box=job/'container';box.mkdir();root.rename(box/'www');source=box
    elif engine=='MZ' and web!=root:source=web
    else:source=root
    def note(*args,**kw):
        if len(args)>=4 and args[2]=='/':
            if args[0]=='图片分析与差分校验':progress(job,4,args[1],args[3])
            elif args[0]=='图片检查':progress(job,5,args[1],args[3])
        elif args and str(args[0]).startswith('图片 '):progress(job,5)
    # Only this isolated worker is affected; the local GUI and normal workers keep stdout.
    delta.print=delta.pipeline.print=note
    progress(job,3)
    # Snapshot lives outside the untrusted archive. Legacy pending jobs use medium.
    config=job/'compression.json'
    opts=dict(diffcut=True,level=9,workers=min(8,os.cpu_count() or 2),webp=1,
              webp_method=6,webp_quality=92,image_format='auto',image_reencode=False,
              delta_mode=0,audio=0,video=None,video_preset=None,video_crf=None)
    if config.is_file():
        saved=json.loads(config.read_text(encoding='utf-8-sig'))
        if not isinstance(saved,dict) or saved.keys()!=opts.keys():raise ValueError('局域网预设格式无效')
        opts.update(saved)
    delta.build(source,engine,dest,shared=False,**opts)
    if engine=='MV' and web==root:dest=dest/'www'
    if engine=='MZ' and web!=root:
        shutil.rmtree(web)
        dest.rename(web);dest=root
    with zipfile.ZipFile(job/'out.zip','x',compression=zipfile.ZIP_STORED,allowZip64=True,strict_timestamps=False) as out:
        paths=list(dest.rglob('*'))
        for i,f in enumerate(paths):
            progress(job,6,i,len(paths))
            out.write(f,f.relative_to(dest).as_posix())

if __name__=='__main__':
    if not re.fullmatch('[a-f0-9]{32}',sys.argv[1]):sys.exit(2)
    job=Path(os.environ['LOCALAPPDATA'])/'DiffcutTool'/'Lan1'/sys.argv[1]
    try:run(job)
    except Exception as e:
        (job/'error').write_text(str(e)[:200],encoding='utf-8')
        raise
