"""Opt-in Windows Godot 4.7 export optimization. Never touches the input tree."""
from pathlib import Path
from concurrent.futures import ThreadPoolExecutor
import subprocess as sp,struct,hashlib,json,io,math,re
from delta import audio_encoder,verify_opus
from godot_voice import require
from PIL import Image,ImageChops,ImageStat
import pixels,codec
def run(args,inp=None):
    return sp.run(args,input=inp,capture_output=True,check=True,timeout=100,creationflags=sp.CREATE_NO_WINDOW).stdout
def pix(b):return Image.open(io.BytesIO(b[56:])).convert('RGBA')

def prepare_media(pack,work,workers,quality,rate,diff,tick,runtime_cost=0):
    if type(quality)!=int or not 0<=quality<=100 or type(diff)!=bool or type(rate)!=int or (rate and not 24<=rate<=128):
        raise ValueError('Godot 有损参数超出范围')
    if not __debug__:raise ValueError('必须开启媒体校验')
    d=work/'candidates'
    d.mkdir()
    changes={}
    info=dict(mp3_total=0,mp3=0,lossy_ctex=0,image_delta=0,mp3_saved=0,lossy_saved=0,delta_saved=0,omitted={})
    def read(e):
        with pack.path.open('rb') as stream:
            pack.check(stream)
            return pack.read_bytes(stream,e)
    refs=set()
    for e in pack.entries:
        if e.name.endswith('.import') and e.size<=8192:
            m=re.search(rb'(?m)^path="res://([^"\r\n]+)"',read(e))
            if m:refs.add(m[1].decode('utf8','replace'))
    def choose(suffix,limit):
        return sorted([e for e in pack.entries if e.name in refs and e.name.endswith(suffix) and 100<e.size<=limit],key=lambda e:(-e.size,e.name))
    kb=rate
    ff=Path(audio_encoder()) if rate and audio_encoder() else None
    def sound(i):
        f=paths[i];data=read(f)
        item=dict(name=f.name,before=len(data),use=False)
        out=d/f'{i}.dco'
        if len(data)<340 or not data.startswith(b'RSRC'+struct.pack('<6I',0,0,4,7,6,15)+b'AudioStreamMP3\0') or data[295:319]!=b'ioStreamMP3\0'+struct.pack('<III',2,2,31):
            return dict(item,reason='layout')
        size,=struct.unpack_from('<I',data,319)
        if size<=0 or size>len(data)-335 or data[323+((size+3)&~3):]!=struct.pack('<II',8,1)+b'RSRC':return dict(item,reason='extra properties')
        tmp=d/f'{i}.mp3'
        tmp.write_bytes(data[323:323+size])
        try:
            info=json.loads(run([ff.with_name('ffprobe.exe'),'-v','error','-protocol_whitelist','file','-f','mp3','-show_entries','stream=codec_name,channels:format=duration','-of','json',tmp]))
            track,=info['streams'];ch=int(track['channels'])
            if ch not in (1,2) or track['codec_name']!='mp3' or float(info['format']['duration'])>119.8:return dict(item,reason='format')
            dec=[ff,'-v','error','-nostdin','-xerror','-threads','1','-protocol_whitelist','file,pipe','-i']
            tail=['-ar','48000','-ac',str(ch),'-f','s16le','-']
            pcm=run(dec[:-1]+['-f','mp3','-i',tmp,'-t','120.01']+tail);n=len(pcm)//(ch*2)
            if not 0<n<=5760000:return dict(item,reason='length')
            rate=min(kb*ch,192)
            ogg=run([ff,'-v','error','-nostdin','-xerror','-f','s16le','-ar','48000','-ac',str(ch),'-i','-','-c:a','libopus','-b:a',f'{rate}k','-frame_duration','20','-threads','1','-f','ogg','-'],pcm)
            audio=dco(ogg,n,ch)
            decoded=run(dec+['pipe:0']+tail,ogg)
            assert len(decoded)==len(pcm)
            item.update(samples=n,channels=ch,rate=kb,kbps=rate,after=len(audio))
            if len(audio)*20>len(data)*19:return dict(item,reason='saving')
            out.write_bytes(audio);item.update(file=out.name,sha=hashlib.sha256(audio).hexdigest(),use=True)

            return item
        finally:tmp.unlink(missing_ok=True)

    def attempt(i):
        try:return sound(i)
        except (ValueError,IndexError,KeyError,sp.SubprocessError,struct.error):
            return dict(use=False,reason="decode")
    if rate and not ff:raise ValueError('MP3 转码需要 FFmpeg')
    if rate and ff:
        paths=choose('.mp3str',8<<20)
        info['mp3_total']=len(paths)
        with ThreadPoolExecutor(min(6,workers)) as pool:
            for j,item in enumerate(pool.map(attempt,range(len(paths))),1):
                if item['use']:
                    changes[item['name']]=d/item['file']
                    info['mp3']+=1
                    info['mp3_saved']+=item['before']-item['after']
                else:
                    r=item['reason']
                    info['omitted'][r]=info['omitted'].get(r,0)+1
                tick('MP3 → Opus')(j,len(paths))
    if not quality and not diff:return changes,info
    paths=choose('.ctex',64<<20)
    pairs={};bases=set();delta_names=[]
    def prepare(i):
        f=paths[i];b=read(f)
        if b[:4]!=b'GST2' or b[64:68]!=b'WEBP' or b[68:72] not in (b'VP8 ',b'VP8X',b'VP8L'):return None
        enc,dims,mips,fmt,n=struct.unpack_from('<5I',b,36)
        version,w,h=struct.unpack_from('<III',b,4)
        if version!=1 or enc!=2 or mips or fmt not in (4,5) or dims!=((h<<16)|w) or w*h>16777216 or n!=len(b)-56:return None
        with Image.open(io.BytesIO(b[56:])) as src:
            if src.size!=(w,h) or src.n_frames!=1:return None
            im=src.convert('RGBA')
        a=im.tobytes()
        t=dict(name=f.name,before=len(b),width=w,height=h,sha=f.md5,fmt=b[68:72].decode().strip(),use=False,rgba=hashlib.sha256(a).hexdigest())
        if diff:t['dhash']=pixels.features(a,w,h)[0]
        return t
    def encode(i):
        t=rows[i];f=d/f'{i}.ctex'
        x=read(paths[i]);im=pix(x);a=im.tobytes()
        item=dict(t,quality=quality,pairs=pairs[i])
        new=None
        for j in pairs[i]:
            base=pix(read(paths[j])).tobytes()
            bname=rows[j]['name'].encode()
            lim=int(len(x)*.91)-6-len(bname)
            if len(bname)>1024 or lim<120:continue
            patch=pixels.encode(base,a,*im.size,level=5,max_size=lim,strategy=1)
            if patch and len(patch)<=lim:
                if bytes(codec.decode(base,patch,*im.size,restore=pixels.restore))!=a:continue
                candidate=b'DCD1'+struct.pack('<H',len(bname))+bname+patch
                if new is None or len(candidate)<len(new):
                    new=candidate;item.update(mode='delta',base=rows[j]['name'],out_rgba=t['rgba'])
                if not quality:break
        if quality and t['fmt'] in ('VP8','VP8X') and len(x)>4096 and struct.unpack_from('<I',x,48)[0] in (4,5):
            buf=io.BytesIO();im.save(buf,format='WEBP',quality=quality,method=4,exact=True)
            stream=buf.getvalue()
            if len(stream)+56<len(x)*.9:
                enc=x[:52]+struct.pack('<I',len(stream))+stream
                out=pix(enc)
                if out.getchannel('A').tobytes()==im.getchannel('A').tobytes():
                    dif=ImageChops.difference(im.convert('RGB'),out.convert('RGB'))
                    mse=sum(ImageStat.Stat(dif).sum2)/(3*im.width*im.height)
                    psnr=10*math.log10(65025/max(.00001,mse))
                    item['psnr']=psnr
                    if psnr>=36:
                        web=dict(t,mode='webp',out_rgba=hashlib.sha256(out.tobytes()).hexdigest(),
                                 after=len(enc),file=f.name,use=True,psnr=psnr)
                        f.write_bytes(enc)
                        if new is None or len(enc)<=len(new):return web
                        item['independent']=web
        if new:
            f=f.with_suffix('.dcd');f.write_bytes(new)
            item.update(after=len(new),file=f.name,use=True,outsha=hashlib.sha256(new).hexdigest())

        return item

    with ThreadPoolExecutor(min(5,workers)) as pool:
        def safe(i):
            try:return prepare(i)
            except (OSError,Image.DecompressionBombError):return None
        rows=list(pool.map(safe,range(len(paths))))
        idx=pixels.CandidateIndex(12)
        for i,t in enumerate(rows):
            if not t:continue
            hits=[j for j in idx.query(t,4) if rows[j]['sha']!=t['sha']] if diff else []
            pairs[i]=hits
            if not hits and diff:
                # Match native/godot/assets.hpp: only a directly readable CTEX
                # below .godot/imported can ever serve as a DCD1 base.
                name=t['name']
                if (name.startswith('.godot/imported/') and name.endswith('.ctex')
                        and not any(c in name for c in ('..',':',chr(92)))
                        and len(name.encode('utf8'))<=1024):
                    idx.add(i,t)
        options={};groups={}
        for j,item in enumerate(pool.map(encode,pairs),1):
            options[item['name']]=item
            if item.get('mode')=='delta':groups.setdefault(item['base'],[]).append(item)
            tick('CTEX 差分与有损候选')(j,len(pairs))
        # Each referenced base must retain its original RGBA. Release it if the
        # group saves less than independently encoding that base and its targets.
        net={}
        for name,targets in groups.items():
            ref=options[name]
            penalty=ref['before']-ref.get('after',ref['before'])
            saving=sum(t.get('independent',{}).get('after',t['before'])-t['after'] for t in targets)
            net[name]=saving-penalty
        payable=info['mp3'] or sum(max(0,v) for v in net.values())>runtime_cost
        for name,targets in groups.items():
            if payable and net[name]>0:
                bases.add(name);options.pop(name)
            else:
                for t in targets:options[t['name']]=t.get('independent',dict(use=False))
        for item in options.values():
            if not item['use']:continue
            changes[item['name']]=d/item['file']
            delta=item['mode']=='delta'
            if delta:delta_names.append(item['name'])
            info['image_delta' if delta else 'lossy_ctex']+=1
            info['delta_saved' if delta else 'lossy_saved']+=item['before']-item['after']
    info.update(delta_bases=sorted(bases),delta_names=delta_names)
    return changes,info

def dco(data,n,ch):
    verify_opus(data,ch,48000,n)
    delay=struct.unpack_from('<H',data,38)[0]
    require(0<=delay<=5760)
    output=bytearray(struct.pack('<4sIII',b'DCO1',ch,n,delay))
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
