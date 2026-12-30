"""DCTool Kirikiri: byte-exact session storage. No XP3 filter or game code is invoked during build."""
from pathlib import Path
import concurrent.futures as cf
import contextlib, hashlib, json, os, re, shutil, struct, subprocess, sys, tempfile, time
import lz4.block as lz
import nw_runtime as nw
from xp3 import layout, inspect_archive as _xp3_inspect, extract as _xp3_extract, safe_name, SIG
try:
    import bluebox_xp3
except ImportError:
    bluebox_xp3 = None

STORE = '.diffcut-kiri'
BLOCK = 4 << 20
MAGIC = b'DCKIRI01'
MAX_FILE = 64 << 30


def log(s): print(s, flush=True)


def _bluebox_ready():
    return bluebox_xp3 is not None and bluebox_xp3.available()


def inspect_archive(path, entries=True):
    """Strict local reader first; fall back to the bundled BlueBox XP3 core."""
    stats = _xp3_inspect(path, entries)
    origin = int(stats.get('offset') or 0)
    if stats.get('status') in ('protected', 'unsupported') and _bluebox_ready():
        info = bluebox_xp3.probe(path, origin)
        stats['bluebox'] = info
        if info.get('readable'):
            stats['status'] = 'bluebox'
            if entries:
                stats['entries'] = bluebox_xp3.list_entries(path, origin)
    return stats


def extract(path, dest):
    """Extract a standard XP3 locally, or let BlueBox decrypt a protected one."""
    path = Path(path); dest = Path(dest); nw.directory(dest.parent)
    if os.path.lexists(dest): raise FileExistsError(dest)
    stats = _xp3_inspect(path, entries=False)
    origin = int(stats.get('offset') or 0)
    if stats.get('status') in ('protected', 'unsupported') and _bluebox_ready():
        info = bluebox_xp3.probe(path, origin)
        if info.get('readable'):
            return bluebox_xp3.extract(path, dest, origin)
        raise ValueError('受保护或非标准 XP3，蓝匣静态配置未能读取：' +
                         (info.get('error') or stats.get('status', '')))
    if stats.get('status') != 'standard':
        raise ValueError('不提取受保护或扩展格式的 XP3：' + str(stats.get('status')))
    return _xp3_extract(path, dest)


def psb_ranges(f, size):
    # Read only unprotected v3 PSB resource table boundaries. Never transcode TLG.
    head = f.read(44)
    if not head.startswith(b'PSB\x00\x03\x00\x00\x00') or len(head)!=44: return []
    a,b,data=struct.unpack_from('<III',head,24)
    if not 44<=a<b<data<=min(size,16<<20): return []
    def array(start,end):
        f.seek(start); buf=f.read(end-start)
        n=buf[0]-12
        if not 1<=n<=4: raise ValueError()
        count=int.from_bytes(buf[1:1+n],'little'); w=buf[1+n]-12
        if not (1<=w<=4 and 0<count<=50000 and n+2+w*count<=len(buf)): raise ValueError()
        return [int.from_bytes(buf[i:i+w],'little') for i in range(n+2,n+2+w*count,w)]
    try: offsets,lengths=array(a,b),array(b,data)
    except (ValueError,IndexError): return []
    if len(offsets)!=len(lengths): return []
    ends=[data]
    for off,length in zip(offsets,lengths):
        if not length or data+off<ends[-1] or data+off+length>size: return []
        if data+off>ends[-1]: ends.append(data+off)
        ends.append(data+off+length)
    return ends


DELTA_MAGIC=b'DCKIRI02'
DELTA_FLAG=1<<31


def xor_block(a,b):
    return (int.from_bytes(a,'little') ^ int.from_bytes(b,'little')).to_bytes(len(a),'little')


def encode(p,target,delta=True,level=0):
    def compress(data):
        if level:return lz.compress(data,mode='high_compression',compression=level,store_size=False)
        return lz.compress(data,store_size=False)
    size=p.stat().st_size;digest=hashlib.sha256();seen={};bases={}
    xp3=p.suffix.lower()=='.xp3';images=set();report={};cuts=[]
    if xp3 and signature(p):cuts,images,report=layout(p)
    if not delta:images=set()
    repeated=layers=delta_count=delta_bytes=0
    with p.open('rb') as f,target.open('xb') as out:
        if not xp3:cuts=psb_ranges(f,size)
        f.seek(0);out.write(DELTA_MAGIC if images else MAGIC)
        for stop in cuts+[size]:
            candidate=(f.tell(),stop) in images
            while f.tell()<stop:
                raw=f.read(min(BLOCK,stop-f.tell()))
                if not raw: raise IOError('source changed')
                digest.update(raw)
                if not xp3 and cuts and raw.startswith((b'TLG0.0',b'TLG5.0',b'TLG6.0')):layers+=1
                key=hashlib.sha256(raw).digest() if delta and cuts else None
                if key in seen:
                    out.write(struct.pack('<IIQ',len(raw),0,seen[key]));repeated+=len(raw);continue
                buf=compress(raw)
                if len(buf)>=len(raw):buf=raw
                if candidate and len(raw)>=1024:
                    if len(raw) in bases:
                        ref,base=bases[len(raw)]
                        diff=compress(xor_block(raw,base))
                        if len(diff)+8<len(buf):
                            out.write(struct.pack('<IIQ',len(raw),DELTA_FLAG|len(diff),ref));out.write(diff)
                            delta_count+=1;delta_bytes+=len(buf)-len(diff)-8;continue
                    if len(bases)>=4:bases.pop(next(iter(bases)))
                    bases[len(raw)]=(out.tell(),raw)
                if key:seen[key]=out.tell()
                out.write(struct.pack('<II',len(raw),len(buf)));out.write(buf)
        if f.read(1):raise IOError('source grew')
    report.update(delta_blocks=delta_count,delta_saved=delta_bytes,resource_duplicates=repeated if xp3 else 0)
    return digest.hexdigest(),size,0 if xp3 else repeated,layers,report


def unpack_payload(f,n,m):
    if not 0<m<=n:raise ValueError('压缩长度越界')
    b=f.read(m)
    if len(b)!=m:raise ValueError('数据截断')
    raw=b if n==m else lz.decompress(b,uncompressed_size=n)
    if len(raw)!=n:raise ValueError('展开长度不符')
    return raw


def decode(blob,row,output=None):
    if not nw.regular(blob):raise ValueError('缺少压缩数据')
    h=hashlib.sha256();total=0
    with blob.open('rb') as f:
        version=f.read(8)
        if version not in (MAGIC,DELTA_MAGIC):raise ValueError('Kiri 版本不符')
        while total<row['size']:
            pos=f.tell();n,m=struct.unpack('<II',f.read(8))
            if not 0<n<=min(BLOCK,row['size']-total):raise ValueError('数据块越界')
            if not m or (version==DELTA_MAGIC and m&DELTA_FLAG):
                ref,=struct.unpack('<Q',f.read(8));resume=f.tell()
                if not 8<=ref<pos:raise ValueError('坏引用')
                f.seek(ref);orig,stored=struct.unpack('<II',f.read(8))
                if orig!=n or f.tell()+stored>pos:raise ValueError('块长不符')
                raw=unpack_payload(f,n,stored);f.seek(resume)
                if m:raw=xor_block(raw,unpack_payload(f,n,m^DELTA_FLAG))
            else:raw=unpack_payload(f,n,m)
            h.update(raw);total+=n
            if output:output.write(raw)
        if f.read(1) or h.hexdigest()!=row['sha']:raise ValueError('SHA-256 校验失败: '+row['path'])


def walk(root):
    for p in root.iterdir():
        if nw.regular(p): yield p
        else: yield from walk(p)


def valid_entry(root,exe):
    nw.directory(root)
    if not nw.valid_exe(exe) or not nw.regular(root/exe): raise ValueError('无效游戏入口')


def destination(root,dest):
    dest=Path(dest); nw.directory(dest.parent)
    if os.path.lexists(dest) or root in dest.resolve().parents: raise ValueError('请使用游戏外的新目录')
    return dest.resolve()


def build(root,dest,exe,workers=5,delta=True,pimg=True,level=0,audio=False,video=False):
    if type(audio)!=bool or type(video)!=bool or type(delta)!=bool or type(pimg)!=bool or type(level)!=int or (level!=0 and not 3<=level<=12):
        raise ValueError('Kirikiri 选项无效')
    suffixes=('.xp3','.pimg') if pimg else ('.xp3',)
    root=Path(root);valid_entry(root,exe);root=root.resolve();dest=destination(root,dest)
    if (root/STORE).exists() or not any(p.is_file() and nw.regular(p) and signature(p) for p in root.glob('*.xp3')): raise ValueError('请指定含独立 XP3 的未裁剪游戏')
    files=sorted(walk(root),key=lambda p:(-p.stat().st_size,str(p)))
    start=time.monotonic(); before=sum(p.stat().st_size for p in files)
    with tempfile.TemporaryDirectory(dir=dest.parent,prefix='.dt-kiri-') as tmp:
        stage=Path(tmp)/'out'; store=stage/STORE; store.mkdir(parents=True)
        replacements={};media=None
        if audio or video:
            from kiri_media import prepare
            log('Kirikiri · 有损转码，仅修改输出副本，独立导出保留转码版。')
            replacements,media=prepare(root,files,Path(tmp),audio,video,workers,use_delta=delta)
            log('Kirikiri · 采用音频 %d 段，视频 %d 段，受保护包解密 %d 个，回封 %d 个标准 XP3，节省 %.2f MiB' %
                (media['audio'],media['video'],media.get('protected',0),media['archives'],media['saved']/1048576))
            for why,count in media['notes'].items():log('Kirikiri · 保留原件 %d 项 · %s'%(count,why))
        preserved=set((media or {}).get('preserved',[]))
        for directory in root.rglob('*'):
            if directory.is_dir(): (stage/directory.relative_to(root)).mkdir(exist_ok=True,parents=True)
        def process(pair):
            i,p=pair; rel=p.relative_to(root)
            if rel.as_posix() in preserved:
                shutil.copy2(p,stage/rel)
                if nw.digest(stage/rel)!=nw.digest(p): raise ValueError('保留原包校验失败')
                return None
            p=replacements.get(p,p); size=p.stat().st_size
            if p.suffix.lower() not in suffixes or not 0<size<=MAX_FILE:
                shutil.copy2(p,stage/rel);return None
            name=safe_name(rel.as_posix()); blob=store/(str(i)+'.tmp')
            sha,size,repeat,layers,details=encode(p,blob,delta,level)
            row=dict(path=name,size=size,sha=sha,**details)
            decode(blob,row)
            return row,blob,repeat,layers
        groups={};rows=[];dup=repeat=layers=0
        with cf.ThreadPoolExecutor(max(1,min(workers,8))) as pool:
            for item in pool.map(process,enumerate(files)):
                if item:
                    row=item[0]
                    key=row['sha']
                    if not delta and key in groups:
                        # Keep separate physical copies even for identical full archives.
                        key=hashlib.sha256(b'file:'+row['path'].encode('utf8')).hexdigest()
                        row['blob']=key
                    groups.setdefault(key,[]).append(item)
        for sha,items in groups.items():
            row,blob,rep,num=items[0];size=row['size'];packed=blob.stat().st_size
            if len(items)==1 and size-packed<max(1024,size//100):
                blob.unlink();original=root/row['path']
                shutil.copy2(replacements.get(original,original),stage/row['path'])
                if nw.digest(stage/row['path'])!=row['sha']: raise ValueError('原样复制校验失败')
                continue
            blob.rename(store/(sha+'.dck')); repeat+=rep;layers+=num
            for r,b,_,_ in items[1:]: b.unlink();dup+=r['size']
            rows.extend(t[0] for t in items)
        if not rows and not replacements: raise ValueError('无净收益，未生成裁剪版。可选择原样加入。')
        summary={key:sum(r.get(key,0) for r in rows) for key in ('verified','delta_blocks','delta_saved','resource_duplicates')}
        index=dict(version=1,files=rows,**summary,duplicate_bytes=dup,layer_block_bytes=repeat,tlg_headers=layers)
        if media:index['media']=media
        (store/'index.json').write_text(json.dumps(index,ensure_ascii=False,separators=(',',':')),'utf8')
        (store/'session.lock').write_bytes(b'0')
        (stage/'.diffcut-entry').write_text(exe,'utf8')
        if (stage/'.diffcut-size.txt').is_file(): (stage/'.diffcut-size.txt').unlink()
        after=sum(p.stat().st_size for p in walk(stage))
        if after+64>=before: raise ValueError('净体积没有下降')
        if not (stage/'.diffcut-size.txt').exists(): (stage/'.diffcut-size.txt').write_text(f'{before} {after}\n','ascii')
        if os.path.lexists(dest): raise FileExistsError(dest)
        stage.rename(dest)
    return dict(ok=True,options=dict(workers=max(1,min(workers,8)),delta=delta,pimg=pimg,level=level,audio=audio,video=video),media=media,files=len(rows),**summary,before=before,after=after,duplicate_bytes=dup,layer_block_bytes=repeat,tlg_headers=layers,seconds=round(time.monotonic()-start,3))


def signature(p):
    with p.open('rb') as f:return f.read(len(SIG))==SIG


def read_rows(root):
    store=root/STORE; nw.directory(store); index=store/'index.json'
    if not nw.regular(index) or index.stat().st_size>16<<20: raise ValueError('索引无效')
    obj=json.loads(index.read_text('utf8')); seen=set(); rows=obj['files']
    if obj['version']!=1 or not isinstance(rows,list) or len(rows)>100000 or (not rows and not obj.get('media',{}).get('saved')): raise ValueError('Kiri 索引无效')
    for r in rows:
        name=safe_name(r['path']);p=root/name
        if (p.suffix.lower() not in ('.xp3','.pimg') or name.casefold() in seen or name.split('/')[0].casefold()==STORE or not re.fullmatch('[0-9a-f]{64}',r['sha']) or type(r['size']) is not int or not 0<r['size']<=MAX_FILE): raise ValueError('资源记录无效')
        if 'blob' in r and r['blob']!=hashlib.sha256(b'file:'+name.encode('utf8')).hexdigest():
            raise ValueError('独立资源编号无效')
        seen.add(name.casefold())
        for d in p.parents:
            nw.directory(d)
            if d==root: break
        if os.path.lexists(p):raise FileExistsError('不覆盖已有资源：'+name)
    return rows


def expand(root,created):
    rows=read_rows(root)
    if sum(r['size'] for r in rows)>shutil.disk_usage(root).free: raise OSError('空间不足以展开 Kiri 资源')
    def restore(r):
        p=root/r['path']; blob=root/STORE/(r.get('blob',r['sha'])+'.dck')
        with tempfile.NamedTemporaryFile(dir=p.parent,prefix='.dt-expand-',delete=False) as f:
            tmp=Path(f.name)
        try:
            with tmp.open('wb') as f:decode(blob,r,f)
            if os.path.lexists(p): raise FileExistsError(p)
            tmp.rename(p);created.append((p,r['sha']))
        finally: tmp.unlink(missing_ok=True)
    with cf.ThreadPoolExecutor(5) as pool:list(pool.map(restore,rows))


@contextlib.contextmanager
def session(root):
    import msvcrt
    nw.directory(root/STORE); lock=root/STORE/'session.lock'
    if not nw.regular(lock): raise ValueError('无效锁文件')
    with lock.open('rb') as guard:
        msvcrt.locking(guard.fileno(),msvcrt.LK_NBLCK,1); created=[]
        try:
            expand(root,created);yield
        finally:
            def clean(pair):
                p,sha=pair
                for d in p.parents:
                    nw.directory(d)
                    if d==root: break
                if p.exists() and nw.regular(p) and nw.digest(p)==sha:p.unlink()
            with cf.ThreadPoolExecutor(4) as pool:list(pool.map(clean,created))


def launch(root,exe):
    # Join a non-killing Windows Job *before* Popen: even short-lived wrappers
    # can spawn the real player and exit before Popen returns. Only the dedicated
    # worker joins this job, not the desktop launcher or unrelated processes.
    import ctypes as c
    from ctypes import wintypes as w
    root=Path(root);valid_entry(root,exe);root=root.resolve();start=time.monotonic()
    k=c.WinDLL('kernel32',use_last_error=True)
    k.CreateJobObjectW.restype=w.HANDLE;k.GetCurrentProcess.restype=w.HANDLE
    job=k.CreateJobObjectW(None,None)
    if not job:raise c.WinError(c.get_last_error())
    try:
        if not k.AssignProcessToJobObject(w.HANDLE(job),w.HANDLE(k.GetCurrentProcess())):raise c.WinError(c.get_last_error())
        class Accounting(c.Structure):
            _fields_=[('times',c.c_longlong*4),('faults',w.DWORD),('total',w.DWORD),('active',w.DWORD),('ended',w.DWORD)]
        info=Accounting()
        with session(root):
            with subprocess.Popen([str(root/exe)],cwd=root,stdin=subprocess.DEVNULL,stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL) as child:
                log('Kirikiri PID %d · 展开 %.2f 秒'%(child.pid,time.monotonic()-start));code=child.wait()
            while True:
                if not k.QueryInformationJobObject(w.HANDLE(job),1,c.byref(info),c.sizeof(info),None):raise c.WinError(c.get_last_error())
                if info.active<=1:break
                time.sleep(.25)
    finally:k.CloseHandle(w.HANDLE(job))
    if code:raise RuntimeError('游戏退出码：0x%08X' % (code & 0xffffffff))
    return dict(ok=True,exit_code=code)


def export(root,dest,exe):
    root=Path(root);valid_entry(root,exe);root=root.resolve();dest=destination(root,dest)
    with tempfile.TemporaryDirectory(dir=dest.parent,prefix='.dt-export-') as tmp:
        stage=Path(tmp)/'out'; list(walk(root));shutil.copytree(root,stage)
        expand(stage,[]);shutil.rmtree(stage/STORE)
        for name in ('.diffcut-size.txt','.diffcut-entry'): (stage/name).unlink(missing_ok=True)
        stage.rename(dest)
    return dict(ok=True)


if __name__=='__main__':
    try:
        cfg=json.loads(sys.stdin.readline().lstrip('\ufeff'));cmd=cfg.pop('action')
        result={'build':build,'launch':launch,'export':export,'list':inspect_archive,'probe':lambda path:inspect_archive(path,False),'extract':extract}[cmd](**cfg)
        log(json.dumps(result,ensure_ascii=False))
    except Exception as e:
        print(str(e),file=sys.stderr);sys.exit(1)
