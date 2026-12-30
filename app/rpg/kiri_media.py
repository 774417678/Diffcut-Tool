"""Optional same-codec media conversion in the private Kirikiri build stage."""
from pathlib import Path
from collections import Counter
from concurrent.futures import ThreadPoolExecutor
import hashlib, os, shutil, struct, subprocess, tempfile, zlib
import delta, video_compression as video, xp3
try:
    import bluebox_xp3
except ImportError:
    bluebox_xp3 = None

SKIP={'save','saves','savedata','save_data','userdata','backup','.git'}
VIDEO={'.mp4':'h264','.webm':'vp9'}
def kind(path,audio,movies):
    if any(p.lower() in SKIP for p in path.parts[:-1]):return None
    ext=path.suffix.lower()
    if audio and ext=='.ogg':return 'audio'
    if movies and ext in VIDEO:return 'video'

def sidecars(p):
    return [p.with_suffix(ext) for ext in ('.sig','.sli')]+[Path(str(p)+ext) for ext in ('.sig','.sli')]

def movie(ff,src,dest):
    ext=src.suffix.lower()
    probe=ff.with_name('ffprobe'+ff.suffix)
    if not probe.is_file():return '缺少 ffprobe'
    with src.open('rb') as f:head=f.read(12)
    if (ext=='.mp4' and head[4:8]!=b'ftyp') or (ext=='.webm' and not head.startswith(b'\x1aE\xdf\xa3')):
        return '容器不匹配'
    codec,shape,seconds,tracks=video.inspect(probe,src)
    if codec!=VIDEO[ext] or any(t[0] not in ('aac','opus','vorbis') for t in tracks):return '不兼容的编码'
    opts=['libx264','-preset','fast','-crf','26','-movflags','+faststart'] if ext=='.mp4' else [
          'libvpx-vp9','-row-mt','1','-cpu-used','4','-crf','34','-b:v','0']
    video.run(ff,'-nostdin','-xerror','-threads','2','-i',src,'-map','0:v:0','-map','0:a?',
              '-map_metadata','0','-c:a','copy','-c:v',*opts,'-threads','4','-fps_mode','passthrough',dest)
    if dest.stat().st_size*100>src.stat().st_size*95:return '收益不足'
    new,frames,duration,audio=video.inspect(probe,dest)
    if (new!=codec or frames!=shape or abs(seconds-duration)>.08 or audio!=tracks or
        (tracks and video.audio_hash(ff,src)!=video.audio_hash(ff,dest))):
        return '视频帧、时长或音轨变化'
    video.run(ff,'-xerror','-threads','2','-i',dest,'-map','0','-f','null','-')
    return None

def convert(ff,src,dest,typ):
    try:
        if typ=='video':return movie(ff,src,dest)
        data,reason=delta.compress_audio(src,None,3,ff)
        if not data:return reason
        dest.write_bytes(data)
    except (ValueError,KeyError,IndexError,TypeError,struct.error,subprocess.SubprocessError,OSError):
        return '转码或校验失败'

def chunk(tag,body):
    return tag+struct.pack('<Q',len(body))+body

def copy_range(f,out,off,length):
    f.seek(off)
    while length:
        data=xp3.exact(f,min(length,1<<20))
        out.write(data)
        length-=len(data)

def repack(src,dest,rows,changes):
    # Reuse untouched physical streams and all optional time attributes.
    # Only independent standard XP3 with a complete, understood index enter here.
    index=bytearray()
    shared={}
    with src.open('rb') as f,dest.open('xb') as out:
        size=src.stat().st_size
        if xp3.archive_start(f,size)!=0:raise ValueError('内嵌包')
        fields=[dict(xp3.chunks(body)) for page in xp3.pages(f,size,[],0)
                for tag,body in xp3.chunks(page) if tag==b'File']
        if len(fields)!=len(rows):raise ValueError('目录条数')
        out.write(xp3.SIG+bytes(8))
        for i,(name,n,adler,segs) in enumerate(rows):
            attrs=fields[i];table=bytearray()
            if i in changes:
                target=changes[i];n=target.stat().st_size;adler=1
                table.extend(struct.pack('<IQQQ',0,out.tell(),n,n))
                with target.open('rb') as recoded:
                    for part in iter(lambda:recoded.read(1<<20),b''):
                        adler=zlib.adler32(part,adler);out.write(part)
                attrs[b'info']=struct.pack('<IQQ',0,n,n)+attrs[b'info'][20:]
                attrs[b'adlr']=struct.pack('<I',adler)
            else:
                for flag,off,raw,length in segs:
                    key=(off,length)
                    if key not in shared:
                        shared[key]=out.tell()
                        copy_range(f,out,off,length)
                    table.extend(struct.pack('<IQQQ',flag,shared[key],raw,length))
            attrs[b'segm']=table
            index.extend(chunk(b'File',b''.join(chunk(k,v) for k,v in attrs.items())))
        pos=out.tell();coded=zlib.compress(index)
        out.write(struct.pack('<BQQ',1,len(coded),len(index))+coded)
        out.seek(11);out.write(struct.pack('<Q',pos))
    if dest.stat().st_size>=size:raise ValueError('回封无收益')
    stats,new=xp3.scan(dest)
    if stats['status']!='standard' or len(rows)!=len(new):raise ValueError('回封索引')
    class Hash:
        def __init__(self):self.h=hashlib.sha256()
        def write(self,b):self.h.update(b)
    with src.open('rb') as f,dest.open('rb') as g:
        for i,(old,r) in enumerate(zip(rows,new)):
            if old[0]!=r[0]:raise ValueError('回封名称')
            a=Hash();b=Hash()
            if i in changes:
                with changes[i].open('rb') as h:
                    for buf in iter(lambda:h.read(1<<20),b''):a.write(buf)
            else:xp3.read_entry(f,old,a)
            xp3.read_entry(g,r,b)
            if a.h.digest()!=b.h.digest():raise ValueError('回封内容')

IMAGE_SUFFIXES={'.png','.jpg','.jpeg','.bmp','.tga','.webp','.pimg','.tlg','.tlg5','.tlg6'}
DIFF_IMAGE_SUFFIXES={'.pimg'}


def unencrypted_hook(root):
    """True only for KirikiriUnencryptedArchive (version.dll).

    Its Patcher patches KrkrSign::VerifierImpl and tTVPXP3Archive so modified
    standard XP3 archives are accepted and loose files take priority. Only in
    such games is replacing a protected XP3 with a decrypted standard XP3 safe.
    """
    if bluebox_xp3 is None:
        return False
    path=Path(root)/'version.dll'
    try:
        if not path.is_file() or path.stat().st_size>32<<20:
            return False
        data=path.read_bytes()
    except OSError:
        return False
    return all(marker in data for marker in
               (b'tTVPXP3Archive',b'KrkrSign::VerifierImpl',b'CustomTVPXP3ArchiveStream'))


def is_image(name):
    return Path(name).suffix.lower() in IMAGE_SUFFIXES


def is_diff_image(name):
    return Path(name).suffix.lower() in DIFF_IMAGE_SUFFIXES


def write_xp3(path,entries):
    """Write a new standard XP3 from decrypted files without loading big files.

    Images stay uncompressed so DCTool's byte-differential stage can still see
    them; small text/script entries are zlib-compressed when that helps.
    """
    path=Path(path);seen=set();index=bytearray()
    with path.open('xb') as out:
        out.write(xp3.SIG+bytes(8))
        for name,source in entries:
            name=name.replace('\\','/')
            xp3.safe_name(name)
            key=name.casefold()
            if key in seen:raise ValueError('XP3 名称重复')
            seen.add(key)
            source=Path(source);size=source.stat().st_size
            if size<0 or size>64<<30:raise ValueError('XP3 条目过大')
            addr=out.tell();flag=0;stored=size;adler=1
            if not is_image(name) and size<=16<<20:
                data=source.read_bytes()
                packed=zlib.compress(data,6)
                if len(packed)<len(data):
                    adler=zlib.adler32(data)&0xffffffff;flag=1;stored=len(packed);out.write(packed)
            if not flag:
                with source.open('rb') as f:
                    for block in iter(lambda:f.read(1<<20),b''):
                        adler=zlib.adler32(block,adler);out.write(block)
                adler&=0xffffffff
            info=struct.pack('<IQQH',0,size,stored,len(name))+name.encode('utf-16-le')
            segm=struct.pack('<IQQQ',flag,addr,size,stored)
            index+=chunk(b'File',chunk(b'info',info)+chunk(b'segm',segm)+chunk(b'adlr',struct.pack('<I',adler)))
        pos=out.tell();out.write(struct.pack('<BQ',0,len(index)));out.write(index)
        out.seek(11);out.write(struct.pack('<Q',pos))
    stats,rows=xp3.scan(path)
    if stats.get('status')!='standard' or len(rows)!=len(entries):
        raise ValueError('回封标准索引失败')
    if sorted(r[0] for r in rows)!=sorted(n.replace('\\','/') for n,_ in entries):
        raise ValueError('回封名称不一致')


def prepare(root,files,work,audio,movies,workers,use_delta=True):
    ff=delta.audio_encoder()
    replacements={};notes=Counter();totals=Counter()
    if not ff:return {},dict(audio=0,video=0,saved=0,archives=0,protected=0,notes={'缺少 FFmpeg':1})
    hook=unencrypted_hook(root)
    def protected_package(pair,stats,rel,extracted):
        i,p=pair;origin=int(stats.get('offset') or 0)
        try:
            info=bluebox_xp3.probe(p,origin)
        except Exception:
            return p,None,{},Counter({'受保护整包蓝匣探测失败':1}),True
        if not info.get('readable'):
            return p,None,{},Counter({'受保护整包蓝匣不可读':1}),True
        try:
            receipt=bluebox_xp3.extract(p,extracted,origin)
        except bluebox_xp3.IncompleteArchive:
            shutil.rmtree(extracted,ignore_errors=True)
            return p,None,{},Counter({'提取不完整，原包保留':1}),True
        except Exception:
            shutil.rmtree(extracted,ignore_errors=True)
            return p,None,{},Counter({'受保护整包蓝匣解密失败':1}),True
        entries=[];names=set();skip=Counter();used=Counter();changed={}
        try:
            for f in sorted(extracted.rglob('*')):
                if not f.is_file():continue
                name=f.relative_to(extracted).as_posix()
                xp3.safe_name(name)
                entries.append((name,f));names.add(name.casefold())
            try:
                bluebox_xp3.verify_for_repack(stats,receipt,entries)
            except (ValueError,OSError):
                return p,None,{},Counter({'提取清单不完整，原包保留':1}),True
            media_dir=work/('protected-media-'+str(i));media_dir.mkdir(exist_ok=True)
            for j,(name,src) in enumerate(entries):
                name_path=Path(name);typ=kind(name_path,audio,movies)
                if not typ:continue
                if any(c.as_posix().casefold() in names for c in sidecars(name_path)):
                    skip['签名或循环旁文件']+=1;continue
                size=src.stat().st_size
                if not 0<size<=(64<<20 if typ=='audio' else 8<<30):
                    skip['范围外']+=1;continue
                target=media_dir/(str(j)+name_path.suffix.lower())
                why=convert(ff,src,target,typ)
                if why:
                    target.unlink(missing_ok=True);skip[why]+=1;continue
                changed[j]=target;used[typ]+=1
            diffable=use_delta and any(is_diff_image(name) for name,_ in entries)
            if not changed and not diffable:
                skip['受保护整包无可压缩资源']+=1
                return p,None,{},skip
            dest=work/(str(i)+'.xp3')
            out_entries=[(name,changed.get(j,src)) for j,(name,src) in enumerate(entries)]
            try:
                write_xp3(dest,out_entries)
            except (ValueError,OSError,struct.error,zlib.error,KeyError):
                dest.unlink(missing_ok=True);skip['受保护包回封未通过']+=1
                return p,None,{},skip
            if dest.stat().st_size>=p.stat().st_size and not diffable:
                dest.unlink(missing_ok=True);skip['受保护包回封无收益']+=1
                return p,None,{},skip
            used['archives']=1;used['protected']=1
            return p,dest,used,skip
        finally:
            shutil.rmtree(extracted,ignore_errors=True)
    def process(pair):
        i,p=pair;rel=p.relative_to(root);typ=kind(rel,audio,movies)
        dest=work/(str(i)+p.suffix.lower())
        if not typ and (p.suffix.lower()!='.xp3' or any(s.lower() in SKIP for s in rel.parts[:-1])):return
        sidecars_present=any(c.exists() for c in sidecars(p))
        if typ and p.suffix.lower()!='.xp3':
            if sidecars_present:return p,None,{},Counter({'签名或循环旁文件':1})
            why=convert(ff,p,dest,typ)
            if why:return p,None,{},Counter({why:1})
            return p,dest,{typ:1},{}
        if sidecars_present and not hook:return p,None,{},Counter({'签名或循环旁文件':1})
        with p.open('rb') as f:
            if f.read(len(xp3.SIG))!=xp3.SIG:return
        stats,rows=xp3.scan(p)
        if stats['status']!='standard':
            if hook and stats.get('status') in ('protected','unsupported'):
                return protected_package(pair,stats,rel,work/('protected-'+str(i)))
            return p,None,{},Counter({'非标准或受保护整包保留':1})
        if sidecars_present:return p,None,{},Counter({'签名或循环旁文件':1})
        names={row[0].casefold() for row in rows}
        skip=Counter();used=Counter();changed={}
        with tempfile.TemporaryDirectory(dir=work) as tmp,p.open('rb') as archive:
            for j,row in enumerate(rows):
                name=Path(row[0]);typ=kind(name,audio,movies)
                if not typ:continue
                if any(c.as_posix().casefold() in names for c in sidecars(name)):
                    skip['签名或循环旁文件']+=1;continue
                if not 0<row[1]<=(64<<20 if typ=='audio' else 8<<30):
                    skip['范围外']+=1;continue
                src=Path(tmp)/('in'+name.suffix.lower())
                target=Path(tmp)/(str(j)+name.suffix.lower())
                with src.open('wb') as out:xp3.read_entry(archive,row,out)
                why=convert(ff,src,target,typ)
                src.unlink()
                if why:
                    target.unlink(missing_ok=True);skip[why]+=1;continue
                changed[j]=target;used[typ]+=1
            if not changed:return p,None,{},skip
            try:repack(p,dest,rows,changed)
            except (ValueError,struct.error,zlib.error,KeyError,OSError):
                dest.unlink(missing_ok=True);skip['回封未通过或无收益']+=1
                return p,None,{},skip
            used['archives']=1
            return p,dest,used,skip
    preserved=[]
    with ThreadPoolExecutor(max(1,min(workers,3))) as pool:
        for item in pool.map(process,enumerate(files)):
            if not item:continue
            p,dest,used,skip,*preserve=item
            if preserve and preserve[0]:
                preserved.append(p.relative_to(root).as_posix())
            notes.update(skip)
            if dest:
                totals.update(used);replacements[p]=dest
                totals['saved']+=p.stat().st_size-dest.stat().st_size
    return replacements,dict(audio=totals['audio'],video=totals['video'],saved=totals['saved'],
                             archives=totals['archives'],protected=totals['protected'],preserved=preserved,notes=dict(notes))
