"""Reversible native BCn block storage, no pixel transcoding."""
import struct,zlib,re,json,hashlib
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

def supported(pack,lib):
    text=(lib/'dct.gdextension').read_text('utf8')
    m=re.search(r'compatibility_minimum\s*=\s*"([\d.]+)"',text)
    if not m:return False
    minimum=tuple(map(int,m[1].split('.')))
    engine=tuple(map(int,pack.info['godot'].split('.')))
    return minimum[0]==engine[0] and engine>=minimum

def header(b,total):
    if len(b)<52 or b[:4]!=b'GST2' or struct.unpack_from('<I',b,4)[0]!=1:return False
    ow,oh=struct.unpack_from('<II',b,8)
    mode,w,h,mips,fmt=struct.unpack_from('<IHHII',b,36)
    if mode or not 17<=fmt<=24 or not 0<min(w,h,ow,oh) or max(w,h,ow,oh)>16384:return False
    if mips not in (0,max(w,h).bit_length()-1):return False
    block=8 if fmt in (17,20) else 16
    length=sum(((max(1,w>>i)+3)//4)*((max(1,h>>i)+3)//4)*block for i in range(mips+1))
    return length<=64<<20 and total==length+52

def prepare(pack,work,workers,progress,stats):
    rows=[]
    with pack.path.open('rb') as f:
        pack.check(f)
        for e in pack.entries:
            if not e.name.lower().endswith('.ctex') or not 64<=e.size<=(64<<20)+52:continue
            if e.encrypted:b=pack.read_bytes(f,e)[:52]
            else:f.seek(e.offset);b=f.read(52)
            if header(b,e.size):rows.append(e)
    def encode(pair):
        i,e=pair
        with pack.path.open('rb') as f:b=pack.read_bytes(f,e)
        if not header(b,len(b)):raise ValueError('CTEX header changed')
        data=b'DCG1'+b[:52]+zlib.compress(b[52:],6)
        if len(data)+16>=len(b):return None
        if data[4:56]+zlib.decompress(data[56:])!=b:raise ValueError('GPU roundtrip')
        path=work/f'gpu{i}.bin';path.write_bytes(data)
        return path
    out={}
    with ThreadPoolExecutor(max_workers=min(8,workers)) as pool:
        for n,t in enumerate(pool.map(encode,enumerate(rows)),1):
            if t:out[rows[n-1].name]=t
            if progress and (n%50==0 or n==len(rows)):
                print(json.dumps(dict(event='progress',phase='GPU BCn',completed=n,total=len(rows))),flush=True)
    stats.update(gpu_candidates=len(rows),gpu=len(out),gpu_saved=sum(pack.by_name[k].size-p.stat().st_size for k,p in out.items()))
    stats['notes'].append('GPU 纹理无损压缩 %s/%s'%(len(out),len(rows)))
    return out
