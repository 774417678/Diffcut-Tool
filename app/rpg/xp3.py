"""Strict, independent reader for standard XP3 and PE-bound archives. Never invokes extraction filters."""
import collections, concurrent.futures as cf, os, re, struct, tempfile, zlib, shutil
from pathlib import Path
import nw_runtime as nw
SIG=b'XP3\r\n \n\x1a\x8bg\x01'
INDEX_LIMIT=64<<20
LIMIT=64<<30


def safe_name(name):
    if not isinstance(name,str) or not name or len(name)>2048 or re.search(r'[\\:*?"<>|\x00-\x1f]',name): raise ValueError('非法相对路径')
    for part in name.split('/'):
        if not part or len(part)>255 or part.endswith((' ','.')) or re.fullmatch(r'con|prn|aux|nul|clock\$|conin\$|conout\$|(?:com|lpt)[0-9¹²³]',part.split('.')[0].rstrip(),re.I): raise ValueError('非法路径分量')
    return name


def exact(f,n):
    b=f.read(n)
    if len(b)!=n:raise ValueError('截断的 XP3')
    return b


def chunks(buf):
    pos=0
    while pos<len(buf):
        tag,n=struct.unpack_from('<4sQ',buf,pos);pos+=12
        if n>len(buf)-pos:raise ValueError('XP3 chunk 越界')
        yield tag,buf[pos:pos+n];pos+=n


def archive_start(f,size):
    hdr=exact(f,11)
    if hdr==SIG: return 0
    if hdr[:2]!=b'MZ': raise ValueError('XP3 签名缺失')
    # Look only in the PE overlay. Bytes matching the signature in code or DLL data
    # must never be interpreted as a bound archive. Offsets are relative to SIG.
    f.seek(60);pe,=struct.unpack('<I',exact(f,4))
    if not 64<=pe<=size-24: raise ValueError('无效 PE 头')
    f.seek(pe);header=exact(f,24);count=struct.unpack_from('<H',header,6)[0]
    if header[:4]!=b'PE\0\0' or not 1<=count<=96: raise ValueError('无效 PE 节表')
    f.seek(struct.unpack_from('<H',header,20)[0],1);end=f.tell()+count*40
    for _ in range(count):
        n,off=struct.unpack_from('<II',exact(f,40),16)
        if n:end=max(end,off+n)
    if end>=size:raise ValueError('EXE 无独立附加数据')
    f.seek(end);buf=f.read(min(size-end,16<<20));i=buf.find(SIG)
    if i<0: raise ValueError('未发现内嵌 XP3')
    f.seek(end+i+11);return end+i


def pages(f,size,spans,base):
    off,=struct.unpack('<Q',exact(f,8));seen=set();budget=INDEX_LIMIT
    spans.append((0,base+19))
    while True:
        if off<19 or off>=size-base or off in seen or len(seen)>=128:raise ValueError('XP3 索引偏移或链无效')
        seen.add(off);f.seek(base+off);flags,n=struct.unpack('<BQ',exact(f,9))
        if flags&0x7e or n>budget:raise ValueError('未知索引或索引过大')
        if flags&1:
            plain,=struct.unpack('<Q',exact(f,8))
            if plain>budget:raise ValueError('索引展开长度过大')
            z=zlib.decompressobj();buf=z.decompress(exact(f,n),plain+1)
            if not z.eof or z.unused_data or len(buf)!=plain:raise ValueError('索引压缩流错误')
        else:buf=exact(f,n)
        budget-=max(len(buf),n);start=base+off
        if flags&128:off,=struct.unpack('<Q',exact(f,8))
        spans.append((start,f.tell()));yield buf
        if not flags&128:break


def scan(path):
    path=Path(path)
    if not nw.regular(path):raise ValueError('需要普通文件')
    size=path.stat().st_size;spans=[];extra=collections.Counter();count=protected=unknown=0;records=[]
    with path.open('rb') as f:
        base=archive_start(f,size)
        for page in pages(f,size,spans,base):
            for tag,buf in chunks(page):
                if tag!=b'File':extra[tag.decode('ascii','replace')]+=1;continue
                count+=1;fields={}
                if count>250000:raise ValueError('XP3 条目过多')
                for t,v in chunks(buf):
                    if t in fields:raise ValueError('重复属性')
                    fields[t]=v
                info=fields[b'info'];flag,raw,stored,length=struct.unpack_from('<IQQH',info)
                if flag&0x80000000:protected+=1;continue
                if flag or set(fields)-{b'info',b'segm',b'adlr',b'time'}:unknown+=1;continue
                records.append((info,raw,stored,length,fields))
    reason='protected' if protected else 'unsupported' if extra or unknown else 'standard'
    stats=dict(archive=path.name,offset=base,bytes=size,files=count,protected=protected,unknown=unknown,tags=dict(extra),status=reason)
    if reason!='standard':
        # Count only an explicit, structurally inconsistent notice candidate.
        # Excluding it still requires the matching backend diagnostic.
        if protected and not unknown and len(records)==1:
            info,raw,stored,length,fields=records[0]
            seg=fields.get(b'segm',b'')
            if len(seg)==28 and len(info) in (22+length*2,24+length*2):
                flags,off,n,m=struct.unpack('<IQQQ',seg)
                label=info[22:22+length*2].decode('utf-16-le','replace')
                if flags==0 and raw==stored and 0<n==m<raw:
                    if label.startswith('$$$ This is a protected archive. $$$ '):
                        stats['notice_candidate']='explicit'
                    elif 'sen:' in extra and re.fullmatch('[0-9a-fA-F]{32}',label):
                        stats['notice_candidate']='indexed'
        return stats,[]
    rows=[];names=set();dirs=set();total=0
    for info,raw,stored,length,fields in records:
        if len(info)!=22+length*2:raise ValueError('文件名长度错误')
        name=safe_name(info[22:].decode('utf-16-le'));key=name.casefold();parts=key.split('/')
        prefixes={'/'.join(parts[:i]) for i in range(1,len(parts))}
        if key in names or key in dirs or prefixes&names:raise ValueError('XP3 路径冲突')
        dirs.update(prefixes);names.add(key);total+=raw
        if total>LIMIT:raise ValueError('解包总量超过 64 GiB')
        adler,=struct.unpack('<I',fields[b'adlr']);segs=[(flag,base+off,n,m) for flag,off,n,m in struct.iter_unpack('<IQQQ',fields[b'segm'])]
        if sum(s[2] for s in segs)!=raw or sum(s[3] for s in segs)!=stored:raise ValueError('数据段总长不符')
        for flag,off,n,m in segs:
            if flag not in (0,1) or (not flag and n!=m) or off+m>size or (m and any(off<b and off+m>a for a,b in spans)):raise ValueError('非法 XP3 数据段')
        rows.append((name,raw,adler,segs))
    stats['unpacked_bytes']=total
    return stats,rows


def inspect_archive(path,entries=True):
    stats,rows=scan(path)
    if not entries:return stats
    stats['entries']=[dict(name=r[0],size=r[1]) for r in rows];return stats


def extract(path,dest):
    path=Path(path);dest=Path(dest);nw.directory(dest.parent)
    if os.path.lexists(dest):raise FileExistsError(dest)
    stats,rows=scan(path)
    if stats['status']!='standard':raise ValueError('不提取受保护或扩展格式的 XP3：'+stats['status'])
    if stats['unpacked_bytes']>shutil.disk_usage(dest.parent).free:raise ValueError('解包空间不足')
    with tempfile.TemporaryDirectory(dir=dest.parent,prefix='.dt-xp3-') as tmp:
        stage=Path(tmp)/'out';stage.mkdir()
        def one(row):
            target=stage/row[0];target.parent.mkdir(parents=True,exist_ok=True)
            with path.open('rb') as f,target.open('xb') as out:read_entry(f,row,out)
        with cf.ThreadPoolExecutor(5) as pool:list(pool.map(one,rows))
        stage.rename(dest)
    return stats


def read_entry(f,row,out=None):
    name,raw,adler,segs=row;crc=1;written=0
    for flag,off,n,m in segs:
        f.seek(off);z=zlib.decompressobj() if flag else None;left=n
        while m:
            b=exact(f,min(m,1<<20));m-=len(b)
            while b:
                chunk=z.decompress(b,min(left+1,1<<20)) if z else b
                if len(chunk)>left or (z and z.unused_data):raise ValueError('XP3 段长度不符')
                left-=len(chunk);crc=zlib.adler32(chunk,crc);written+=len(chunk)
                if out is not None:out.write(chunk)
                b=z.unconsumed_tail if z else b''
        if left or (z and not z.eof):raise ValueError('XP3 段截断')
    if written!=raw or crc!=adler:raise ValueError('XP3 Adler-32 校验失败：'+name)


def layout(path):
    stats,rows=scan(path);bounds=set();images=set()
    # Validate the logical bytes but preserve physical segments (including zlib
    # streams, shared storage, metadata, gaps and original index) for exact export.
    with path.open('rb') as f:
        for row in rows:
            read_entry(f,row)
            for flags,off,n,m in row[3]:
                if not m:continue
                bounds.update((off,off+m))
                if flags in (0,1) and row[0].lower().endswith(('.bmp','.tlg','.pimg','.png','.tga','.webp','.jpg','.jpeg')):
                    images.add((off,off+m))
    return sorted(bounds),images,dict(status=stats['status'],verified=len(rows),protected=stats['protected'])
