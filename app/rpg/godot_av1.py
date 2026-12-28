"""DCTool Windows AV1 export. Creates a separate application folder. Never launches game code."""
from pathlib import Path
import os,subprocess as sp,time,json,hashlib,shutil,struct,tempfile
from time import perf_counter as now
from concurrent.futures import ThreadPoolExecutor
from godot_pck import Pack,exact,RECORD,CHUNK
import nw_runtime as nw
from delta import audio_encoder
lib=Path(__file__).resolve().parent/'dct-godot'
extension='.godot/extension_list.cfg'
expected={'dav1d.dll': '8d082862647edd33242dc22bbe2ac91462d6e2f92c3e9dd19dc65a233acefb35', 'dct.gdextension': '80a25cc33229638d595caec0a70cc8ca71f3e8e65be33ede5ddcaed9c99bd76e', 'dctgodot.dll': '36fc745b77abbb14254def73d1ccecfdcb693c8a8e7a1b80df31f1106d936be9', 'deflate.dll': '72726e846fa7481c7dfe258967659d4565f88d0af6b15a9623dc603e5c9a1f3e', 'THIRD-PARTY.txt': 'cac4b095251a939b36dc90e634486194650325159ddeed16277837450989e8d0'}
def read(p):return json.loads(Path(p).read_text('utf8'))
def store(p,data):
    p=Path(p)
    tmp=p.with_suffix(p.suffix+'.part')
    tmp.write_text(json.dumps(data,ensure_ascii=False,indent=1),'utf8')
    for i in range(16):
        try:tmp.replace(p);return
        except PermissionError:time.sleep(.1)
    tmp.replace(p)
def digest(p,algo='sha256'):
    with Path(p).open('rb') as f:return hashlib.file_digest(f,algo).hexdigest()
def cmd(args,**kw):
    r=sp.run(args,capture_output=True,creationflags=sp.CREATE_NO_WINDOW,**kw)
    if r.returncode:raise RuntimeError(r.stderr.decode('utf8','replace')[-700:])
    return r.stdout

def convert(pack,dest,names,workers,progress,preset=8,crf=35,voice_rate=None,voice_names=None,video_mode=None,quality=6):
    if type(preset) is not int or not 4<=preset<=12 or type(crf) is not int or not 0<=crf<=63:
        raise ValueError('AV1 preset 或 CRF 超出范围')
    if not __debug__:raise RuntimeError("This adapter requires verification enabled")
    if pack.info['version']!=4 or not pack.info['godot'].startswith('4.7.') or extension not in pack.by_name:
        raise ValueError('仅验证过有扩展清单的 Godot 4.7 独立 PCK v4')
    if 'dct.gdextension' in pack.by_name or (voice_rate is None and not names) or not dest:
        raise ValueError('需要原包、有效的媒体清单和新输出目录')
    source=pack.path
    exe=source.with_suffix('.exe')
    if not nw.regular(exe):raise ValueError('需要同名游戏 EXE')
    output=Path(dest).absolute()
    if os.path.lexists(output):raise FileExistsError(output)
    for parent in output.parents:nw.directory(parent)
    videos=pack.videos(names) if names else []
    if any(not e.name.endswith('.ogv') for e in videos):raise ValueError('仅支持 OGV')
    if not audio_encoder():raise RuntimeError('需要安装 FFmpeg')
    ff=Path(audio_encoder()).resolve(strict=True)
    probe=ff.with_name('ffprobe.exe')
    if not probe.is_file():raise FileNotFoundError(probe)
    for filename,sha in expected.items():
        if digest(lib/filename)!=sha:raise ValueError('运行库文件不匹配 '+filename)
    if shutil.disk_usage(output.parent).free < pack.info['bytes'] + sum(e.size for e in videos) + exe.stat().st_size + 128*1024**2:
        raise OSError('空间不足')
    def runtime(d):
        d.mkdir()
        shutil.copy2(exe,d/exe.name)
        for filename in ('dctgodot.dll','dav1d.dll','deflate.dll','THIRD-PARTY.txt'):
            shutil.copy2(lib/filename,d/filename)
    def payload(e,src=source):
        with src.open('rb') as f:
            f.seek(e.offset)
            b=exact(f,e.size)
            assert hashlib.md5(b).hexdigest()==e.md5
            return b
    def info(f):
        return json.loads(cmd([probe,'-v','error','-count_frames','-show_entries','stream=codec_name,width,height,nb_read_frames,r_frame_rate,time_base,duration:format=duration','-of','json',f]))
    def process(i):
        t=now();e=videos[i];rec=cache/f'{i:03}.json';out=rec.with_suffix('.ivf')
        if rec.exists() and out.exists():
            prev=read(rec)
            if prev['md5']==e.md5 and digest(out)==prev['sha256']:return prev
        with tempfile.TemporaryDirectory(dir=cache) as d:
            src=Path(d)/'orig.ogv';src.write_bytes(payload(e))
            m=info(src);v,=m['streams'];assert v['codec_name']=='theora' and v['width']<=4096 and v['height']<=2160
            rate=round(1/float(__import__('fractions').Fraction(v['time_base'])))
            duration=float(m['format']['duration']);n=round(duration*rate)
            assert 1<=n<=60000 and rate in (24,60) and abs(n/rate-duration)<.001,(i,v)
            f=Path(d)/'new.ivf'
            cmd([ff,'-v','error','-nostdin','-xerror','-i',src,'-map','0:v:0','-an','-vf',f'tpad=stop_mode=clone:stop_duration=0.25,fps={rate}:start_time=0','-frames:v',str(n),'-pix_fmt','yuv420p','-c:v','libsvtav1','-preset',str(preset),'-crf',str(crf),'-svtav1-params','lp=2','-f','ivf',f],timeout=180)
            u,=info(f)['streams']
            assert (int(u['nb_read_frames']),u['width'],u['height'],u['codec_name'])==(n,v['width'],v['height'],'av1'),(i,u)
            with f.open('rb') as fp:
                head=struct.unpack('<4sHH4sHHIIII',exact(fp,32))
                assert head[:4]==(b'DKIF',0,32,b'AV01') and head[6:9]==(rate,1,n),head
                for j in range(n):
                    size,pts=struct.unpack('<IQ',exact(fp,12))
                    assert pts==j and 0<size<=16777216
                    exact(fp,size)
                assert not fp.read(1)
            cmd([ff,'-nostdin','-v','error','-xerror','-threads','2','-c:v','libdav1d','-i',f,'-f','null','-'])
            assert f.stat().st_size < 96<<20
            f.replace(out)
        r=dict(i=i,name=e.name,size=e.size,md5=e.md5,output=out.stat().st_size,frames=n,source_decoded=int(v['nb_read_frames']),width=v['width'],height=v['height'],rate=rate,duration=duration,sha256=digest(out),seconds=now()-t)
        store(rec,r)
        return r
    def repack(folder,media,tag):
        t=now()
        assert pack.info['version']==4 and extension in pack.by_name and 'dct.gdextension' not in pack.by_name
        runtime(folder);target=folder/source.name
        assert not target.exists()
        with tempfile.TemporaryDirectory(dir=folder) as tmp:
            output=Path(tmp)/'new.pck'
            with source.open('rb') as f,output.open('xb') as dst:
                pack.check(f)
                f.seek(24);base,table=struct.unpack('<QQ',exact(f,16))
                f.seek(table);toc=bytearray(f.read());pos=4;fields={}
                for e in pack.entries:
                    pos+=4+struct.unpack_from('<I',toc,pos)[0];fields[e.name]=pos;pos+=RECORD.size
                assert pos==len(toc)
                f.seek(0)
                def copy(end):
                    while f.tell()<end:dst.write(exact(f,min(end-f.tell(),CHUNK)))
                shift=0
                for e in sorted(pack.entries,key=lambda x:(x.offset,x.size)):
                    off=e.offset-base+shift
                    if e.name in media or e.name==extension:
                        copy(e.offset)
                        assert dst.tell()==base+off
                        b=(payload(e).rstrip()+b'\nres://dct.gdextension\n') if e.name==extension else media[e.name][0].read_bytes()
                        if e.name!=extension:assert hashlib.sha256(b).hexdigest()==media[e.name][1]['sha256']
                        RECORD.pack_into(toc,fields[e.name],off,len(b),hashlib.md5(b).digest(),0)
                        dst.write(b);pad=(e.size-len(b))%16;dst.write(bytes(pad))
                        shift+=len(b)+pad-e.size;f.seek(e.offset+e.size)
                    else:
                        if not e.size and e.offset<f.tell():off=dst.tell()-base
                        struct.pack_into('<Q',toc,fields[e.name],off)
                copy(table)
                b=(lib/'dct.gdextension').read_bytes()
                name=b'dct.gdextension';name+=bytes(-len(name)%4)
                dst.write(bytes((-dst.tell())%16))
                toc+=struct.pack('<I',len(name))+name+RECORD.pack(dst.tell()-base,len(b),hashlib.md5(b).digest(),0)
                struct.pack_into('<I',toc,0,len(pack.entries)+1)
                dst.write(b);pos=dst.tell();dst.write(toc);dst.seek(32);dst.write(struct.pack('<Q',pos))
                pack.check(f)
            split=now();out=Pack(output)
            assert list(out.by_name)==list(pack.by_name)+['dct.gdextension']
            assert {e.name for e in pack.entries if e.md5!=out.by_name[e.name].md5}==set(media)|{extension}
            receipt=out.process(out.entries,workers=6)
            output.rename(target)
        result=dict(replacements=len(media),verified=receipt['verified'],before=source.stat().st_size,after=target.stat().st_size,write=split-t,verify=now()-split,wall=now()-t,runtime_bytes=sum(f.stat().st_size for f in folder.glob('*.dll')))
        return result

    with tempfile.TemporaryDirectory(dir=output.parent,prefix='.dt-av1-') as tmp:
        cache=Path(tmp)
        stage=cache/'release'
        media={}
        skipped={}
        if video_mode in ('intra','inter') and videos:
            from godot_video import compress
            def collect(replacements):
                for i,(name,path) in enumerate(replacements.items()):
                    saved=cache/f'{i}.ogv'
                    path.rename(saved)
                    media[name]=(saved,dict(sha256=digest(saved)))
            def tick(n,total,*args):
                if progress:print(json.dumps(dict(event='progress',phase='theora',completed=n,total=total)),flush=True)
            skipped=compress(source,cache/'theora.pck',names=names,ff=ff,quality=quality,workers=workers,
                             progress=tick,pack=pack,theora_mode=video_mode,collect=collect)
        elif videos:
            with ThreadPoolExecutor(max_workers=max(1,min(int(workers),5))) as pool:
                for done,r in enumerate(pool.map(process,range(len(videos))),1):
                    if r['output']*20<=r['size']*19:
                        media[r['name']]=(cache/f"{r['i']:03}.ivf",r)
                    else:skipped[r['name']]='节省不足 5%'
                    if progress:print(json.dumps(dict(event='progress',phase='av1',completed=done,total=len(videos))),flush=True)
        stats=dict(codec='av1',preset=preset,crf=crf,skipped=skipped)
        if voice_rate is not None:
            from godot_voice import encode_voices
            voices,omitted=encode_voices(pack,output,voice_names,workers,progress,voice_rate,ff,cache)
            stats=dict(codec=(video_mode+'+' if video_mode else '')+'opus',kbps=voice_rate,voices=len(voices),
                       videos=len(media),skipped_voices=omitted,skipped=skipped)
            if video_mode=='av1':stats.update(preset=preset,crf=crf)
            elif video_mode:stats.update(quality=quality)
            media.update(voices)
        if not media:return dict(stats,count=0)
        result=repack(stage,media,'export')
        if os.path.lexists(output):raise FileExistsError(output)
        stage.rename(output)
        return dict(result,count=len(media),**stats)
