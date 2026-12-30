"""Godot 4.6 standalone v3 / native AudioStreamMP3. No new runtime."""
import json, os, struct, subprocess, collections
from pathlib import Path
from concurrent.futures import ThreadPoolExecutor
from tempfile import TemporaryDirectory

def _split(blob):
    if not blob.startswith(b'RSRC'+struct.pack('<6I',0,0,4,6,6,15)+b'AudioStreamMP3\0'):
        return
    if blob[292:307]!=b'AudioStreamMP3\0' or len(blob)<336:
        return
    count,key,kind,size=struct.unpack_from('<4I',blob,307)
    if key!=2 or kind!=31 or count not in (2,3) or not 4096<=size<=16<<20:
        return
    end=323+((size+3)&~3)
    suffix=(struct.pack('<3I',6,2,1) if count==3 else b'')+struct.pack('<II',8,1)+b'RSRC'
    if blob[end:]!=suffix or any(blob[323+size:end]):
        return
    return blob[323:323+size],suffix

def _run(*args):
    return subprocess.run(args,stdout=subprocess.PIPE,stderr=subprocess.DEVNULL,check=True,
                          creationflags=getattr(subprocess,'CREATE_NO_WINDOW',0),timeout=90).stdout

def _probe(ff,path):
    data=json.loads(_run(ff.with_name('ffprobe'+ff.suffix),'-v','error','-protocol_whitelist','file',
        '-f','mp3','-show_entries','stream=codec_name,channels,sample_rate:format=duration','-of','json',path))
    st,=data['streams']
    length=float(data['format']['duration'])
    if st['codec_name']!='mp3' or st['channels'] not in (1,2) or not 0.75<=length<=360:
        raise ValueError('unsupported')
    return st['channels'],int(st['sample_rate']),length

def _samples(ff,path):
    # Count decoded PCM frames, including gapless trim. Bound decoder output.
    raw=_run(ff,'-nostdin','-v','error','-xerror','-protocol_whitelist','file','-f','mp3',
        '-i',path,'-t','361','-map','0:a:0','-ac','1','-f','s16le','-')
    return len(raw)//2

def prepare(pack,work,workers):
    from delta import audio_encoder
    ff=audio_encoder()
    if pack.info['version']!=3 or not pack.info['godot'].startswith('4.6.') or pack.protected:
        raise ValueError('仅用于未加密的 4.6 独立 PCK v3')
    entries=[e for e in pack.entries if e.name.endswith('.mp3str')]
    def one(pair):
        i,e=pair
        if not ff:return '无 FFmpeg'
        if e.size>17<<20:return '超限'
        with pack.path.open('rb') as src:blob=pack.read_bytes(src,e)
        fields=_split(blob)
        if not fields:return '非标准布局'
        audio,suffix=fields
        try:
            with TemporaryDirectory(dir=work) as tmp:
                p=Path(tmp)/'in.mp3';q=Path(tmp)/'new.mp3';p.write_bytes(audio)
                channels,rate,duration=_probe(ff,p)
                target=128 if channels==2 else 80
                if len(audio)*8<=duration*target*1100:return '低码率'
                _run(ff,'-nostdin','-v','error','-xerror','-protocol_whitelist','file','-f','mp3','-i',p,
                     '-map','0:a:0','-map_metadata','-1','-c:a','libmp3lame','-b:a',str(target)+'k',
                     '-write_xing','1',q)
                if q.stat().st_size*100>len(audio)*95:return '收益不足'
                ch,hz,sec=_probe(ff,q)
                if (ch,hz)!=(channels,rate) or abs(sec-duration)>0.06:return '流参数变化'
                before=_samples(ff,p)
                if before<=0 or before>=360*rate or before!=_samples(ff,q):return '采样数变化'
                out=q.read_bytes()
        except (ValueError,KeyError,TypeError,OSError,subprocess.SubprocessError):
            return '格式或解码失败'
        result=blob[:319]+struct.pack('<I',len(out))+out+bytes(-len(out)%4)+suffix
        if _split(result)!=(out,suffix):raise ValueError('MP3 回读失败')
        path=work/('native-%d.rsrc'%i);path.write_bytes(result)
        if path.read_bytes()!=result:raise IOError('MP3 写入复核失败')
        return path
    changes={};skipped=collections.Counter()
    with ThreadPoolExecutor(max_workers=min(3,workers)) as pool:
        for e,res in zip(entries,pool.map(one,enumerate(entries))):
            if isinstance(res,Path):changes[e.name]=res
            else:skipped[res]+=1
    return changes,dict(native_mp3=len(changes),native_total=len(entries),native_skipped=dict(skipped))
