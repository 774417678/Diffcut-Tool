"""Conservative Godot structural mono voice adapter for the existing DCO1 loader."""
import hashlib, json, re, shutil, struct, subprocess, zlib
from concurrent.futures import ThreadPoolExecutor
from delta import ff_audio, verify_opus, vorbis_info

REV=bytes(int(f'{i:08b}'[::-1],2) for i in range(256))
U=struct.Struct('<I')
def require(ok):
    if not ok:raise ValueError('unsupported voice resource')

def ogg_page(seq,total,granule,segments,data):
    flags=2 if seq==0 else 4 if seq==total-1 else 0
    require(0<len(segments)<=255)
    raw=bytearray(struct.pack('<4sBBQIIIB',b'OggS',0,flags,granule,1,seq,0,len(segments))+segments+data)
    # Ogg uses non-reflected CRC32 with no initial/final xor.
    crc=zlib.crc32(raw.translate(REV),0xffffffff)^0xffffffff
    raw[22:26]=crc.to_bytes(4,'big').translate(REV)
    return raw

def vorbis_resource(b):
    # Accept just the observed two-object RSRC v6 layout. Additional properties
    # (loop, beats, scripts etc.) change the trailer and are left untouched.
    # Match actual serialization, not a release number or a fixed UID length.
    require(b[:12]==b'RSRC'+bytes(8) and b[24:49]==U.pack(21)+b'AudioStreamOggVorbis\0')
    marker=U.pack(18)+b'OggPacketSequence\0'+struct.pack('<III',4,2,30)
    start=b.find(marker,49,16384)
    require(start>=57)
    pos=start+len(marker)
    def num():
        nonlocal pos
        x=U.unpack_from(b,pos)[0];pos+=4
        return x
    pages=num();require(3<=pages<=2048)
    chunks=[]
    for _ in range(pages):
        require(num()==30)
        count=num();require(1<=count<=255)
        segments=bytearray();data=bytearray()
        for _ in range(count):
            require(num()==31)
            n=num();require(0<n<=65024 and pos+n<=len(b))
            segments.extend(b'\xff'*(n//255));segments.append(n%255)
            require(len(segments)<=255)
            data.extend(b[pos:pos+n]);pos+=(n+3)&~3
        chunks.append((segments,data))
    require((num(),num(),num())==(3,48,pages))
    gp=struct.unpack_from('<%dQ'%pages,b,pos);pos+=8*pages
    require(gp[:2]==(0,0) and 0<gp[-1]<=48000*120 and tuple(sorted(gp))==gp)
    require(pos+20==struct.unpack_from('<Q',b,start-8)[0])
    trailer=(struct.pack('<IIfIII',4,4,48000,5,1,21)+b'AudioStreamOggVorbis\0'
        +struct.pack('<10I',3,6,24,2,0,10,26,1,5,8)+b'encoder\0'
        +struct.pack('<II',5,11)+b'libsndfile\0'+struct.pack('<II',5,1)+b'RSRC')
    require(b[pos:]==trailer)
    stream=b''.join(ogg_page(i,pages,gp[i],*chunk) for i,chunk in enumerate(chunks))
    require(vorbis_info(stream)==(1,48000,gp[-1],[]))
    return stream,gp[-1]

def dco(data,n):
    verify_opus(data,1,48000,n)
    delay=struct.unpack_from('<H',data,38)[0]
    require(0<=delay<=5760)
    output=bytearray(struct.pack('<4sIII',b'DCO1',1,n,delay))
    pos=count=0
    while pos<len(data):
        require(data[pos:pos+5]==b'OggS\0' and not data[pos+5]&1)
        start=pos+27;pos=start+data[pos+26]
        length=0
        for k in data[start:pos]:
            length+=k
            if k==255:continue
            require(0<length and pos+length<=len(data))
            if count>=2:
                require(length<=1275)
                output.extend(struct.pack('<H',length));output.extend(data[pos:pos+length])
            count+=1;pos+=length;length=0
        require(length==0)
    require((count-3)*960<n+delay<=(count-2)*960)
    return output

def discover(pack):
    # Only consider remapped Vorbis streams. Exclude explicit non-speech roles.
    candidates={}
    excluded=set()
    typed=set()
    # A WAV resource cannot be assigned to an AudioStreamOggVorbis export.
    # Conservatively retain every Vorbis stream in a scene with a concrete type.
    with pack.path.open('rb') as f:
        for e in pack.entries:
            if e.name.lower().endswith(('.tscn','.tres','.scn','.res')) and e.size<=64<<20:
                data=pack.read_bytes(f,e)
                if b'AudioStreamOggVorbis' in data:
                    typed.update(n.decode('utf8','replace') for n in re.findall(rb'res://([^"\x00\r\n]+?\.ogg)(?=["\x00])',data,re.I))
    with pack.path.open('rb') as f:
        pack.check(f)
        for e in pack.entries:
            if not e.name.lower().endswith('.import') or e.size>65536:continue
            refs=re.findall(rb'(?m)^path(?:\.[\w-]+)?="res://([^"\r\n]+\.oggvorbisstr)"',pack.read_bytes(f,e))
            if len(refs)!=1:continue
            item=pack.by_name.get(refs[0].decode('utf8','replace'))
            if not item or not 4096<=item.size<=4<<20:continue
            if e.name[:-7] in typed or re.search(r'(?:^|[/_. -])(?:loops?|bgm|music|sfx|effects?|ambience|ost|se|音效|音乐)(?:$|[/_. -])',e.name,re.I):
                excluded.add(item.name)
            else:candidates[item.name]=item
    for name in excluded:candidates.pop(name,None)
    return candidates

def encode_voices(pack,output,names,workers,progress,rate,ff,cache):
    if type(rate)!=int or not 24<=rate<=128:raise ValueError('配音码率仅支持 24–128 kbps')
    if names is not None and (not isinstance(names,list) or not names or len(names)!=len(set(names))):
        raise ValueError('需要不重复的配音资源清单')
    payload = pack.read_bytes
    candidates=discover(pack)
    if names is not None and not set(names)<=candidates.keys():raise ValueError('仅支持已映射的 单声道 Vorbis 配音')
    rows=sorted((candidates[x] for x in (names or candidates)),key=lambda e:-e.size)
    if shutil.disk_usage(output.parent).free<pack.info['bytes']+sum(e.size for e in rows)+(256<<20):
        raise OSError('没有足够空间生成配音副本')
    def convert(item):
        i,e=item
        with pack.path.open('rb') as f:b=payload(f,e)
        try:
            src,n=vorbis_resource(b)
            encoded=ff_audio(ff,src,rate)
            data=dco(encoded,n)
            if len(data)*20>e.size*19:return None
            ff_audio(ff,encoded)
        except (ValueError,IndexError,struct.error,subprocess.SubprocessError):
            return None
        target=cache/f'{i}.dco'
        target.write_bytes(data)
        return target,dict(sha256=hashlib.sha256(data).hexdigest(),samples=n)
    replacements={}
    with ThreadPoolExecutor(max_workers=max(1,min(int(workers),16))) as pool:
        for i,result in enumerate(pool.map(convert,enumerate(rows)),1):
            if result:replacements[rows[i-1].name]=result
            if progress and (i%50==0 or i==len(rows)):
                print(json.dumps(dict(event='progress',phase='opus',completed=i,total=len(rows))),flush=True)
    return replacements,len(rows)-len(replacements)
