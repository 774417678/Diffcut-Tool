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
expected={'dav1d.dll': '8d082862647edd33242dc22bbe2ac91462d6e2f92c3e9dd19dc65a233acefb35', 'dct.gdextension': '80a25cc33229638d595caec0a70cc8ca71f3e8e65be33ede5ddcaed9c99bd76e', 'dctgodot.dll': 'be42853a7c2295a0d50d4b84eba3123fe9c6e51b5fb375f1a1b652a70b49039f', 'deflate.dll': '72726e846fa7481c7dfe258967659d4565f88d0af6b15a9623dc603e5c9a1f3e', 'THIRD-PARTY.txt': 'cac4b095251a939b36dc90e634486194650325159ddeed16277837450989e8d0'}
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

def convert(pack,dest,names,workers,progress,preset=8,crf=35,voice_rate=None,voice_names=None,video_mode=None,quality=6,extra=None,embedded_source=False):
    if type(preset) is not int or not 4<=preset<=12 or type(crf) is not int or not 0<=crf<=63:
        raise ValueError('AV1 preset 或 CRF 超出范围')
    if not __debug__:raise RuntimeError("This adapter requires verification enabled")
    from godot_gpu import supported
    if not supported(pack,lib):raise ValueError('目标引擎低于扩展所声明的最低 ABI')
    if 'dct.gdextension' in pack.by_name or (voice_rate is None and not names and not extra) or not dest:
        raise ValueError('需要原包、有效的媒体清单和新输出目录')
    source=pack.path
    exe=source.with_suffix('.exe')
    if not embedded_source and not nw.regular(exe):raise ValueError('需要同名游戏 EXE')
    output=Path(dest).absolute()
    if os.path.lexists(output):raise FileExistsError(output)
    for parent in output.parents:nw.directory(parent)
    videos=pack.videos(names) if names else []
    if any(not e.name.endswith('.ogv') for e in videos):raise ValueError('仅支持 OGV')
    if (videos or voice_rate is not None) and not audio_encoder():raise RuntimeError('需要安装 FFmpeg')
    ff=Path(audio_encoder()).resolve(strict=True) if videos or voice_rate is not None else None
    probe=ff.with_name('ffprobe.exe') if videos else None
    if videos and not probe.is_file():raise FileNotFoundError(probe)
    for filename,sha in expected.items():
        if digest(lib/filename)!=sha:raise ValueError('运行库文件不匹配 '+filename)
    if shutil.disk_usage(output.parent).free < pack.info['bytes'] + sum(e.size for e in videos) + (0 if embedded_source else exe.stat().st_size) + 128*1024**2:
        raise OSError('空间不足')
    def runtime(d):
        d.mkdir()
        if not embedded_source:shutil.copy2(exe,d/exe.name)
        for filename in ('dctgodot.dll','dav1d.dll','deflate.dll','THIRD-PARTY.txt'):
            shutil.copy2(lib/filename,d/filename)
    def payload(e,src=source):
        with src.open('rb') as f:
            pack.check(f)
            return pack.read_bytes(f, e)
    def info(f):
        return json.loads(cmd([probe,'-v','error','-count_frames','-show_entries','stream=codec_name,channels,start_time,width,height,nb_read_frames,r_frame_rate,time_base,duration:format=duration','-of','json',f]))
    def process(i):
        t=now();e=videos[i];rec=cache/f'{i:03}.json';out=rec.with_suffix('.ivf')
        if rec.exists() and out.exists():
            prev=read(rec)
            if prev['md5']==e.md5 and digest(out)==prev['sha256']:return prev
        with tempfile.TemporaryDirectory(dir=cache) as d:
            src=Path(d)/'orig.ogv';src.write_bytes(payload(e))
            m=info(src)
            v,*audio=m['streams']
            if v['codec_name']!='theora' or not (1<=v['width']<=4096 and 1<=v['height']<=2160):
                raise ValueError('需要标准 Theora 视频')
            rate=__import__('fractions').Fraction(v['r_frame_rate'])
            if rate.denominator!=1 or rate not in (24,25,30,50,60):
                raise ValueError('暂不支持此帧率')
            rate=int(rate)
            duration=float(v.get('duration',int(v['nb_read_frames'])/rate if audio else m['format']['duration']))
            n=round(duration*rate)
            if not 1<=n<=60000 or abs(n/rate-duration)>.001:
                raise ValueError('视频时长与帧率不匹配')
            if audio:
                if len(audio)!=1 or audio[0]['codec_name']!='vorbis' or audio[0]['channels'] not in (1,2):
                    raise ValueError('仅支持单条单声道或双声道 Vorbis 音轨')
                if abs(float(audio[0].get('start_time',0)))>.04 or abs(float(v.get('start_time',0)))>.04 or abs(float(audio[0]['duration'])-duration)>.12:
                    raise ValueError('音视频时间轴不匹配')
                track=Path(d)/'track.ogg'
                cmd([ff,'-v','error','-nostdin','-xerror','-i',src,'-map','0:a:0','-c:a','copy',track])
                from video_compression import audio_hash
                if audio_hash(ff,src)!=audio_hash(ff,track):raise ValueError('Vorbis 音轨校验失败')
                cmd([ff,'-v','error','-nostdin','-xerror','-i',track,'-f','null','-'])
            f=Path(d)/'new.ivf'
            cmd([ff,'-v','error','-nostdin','-xerror','-i',src,'-map','0:v:0','-an','-vf',f'tpad=stop_mode=clone:stop_duration=0.25,fps={rate}:start_time=0','-frames:v',str(n),'-pix_fmt','yuv420p','-c:v','libsvtav1','-preset',str(preset),'-crf',str(crf),'-svtav1-params','lp=2','-f','ivf',f],timeout=3600)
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
            if audio:
                with f.open('r+b') as fp,track.open('rb') as sound:
                    fp.seek(28);fp.write(b'DCA1')
                    fp.seek(0,2);shutil.copyfileobj(sound,fp)
                    fp.write(struct.pack('<I',track.stat().st_size))
            if f.stat().st_size >= 96<<20:raise ValueError('超过扩展的单片上限')
            f.replace(out)
        r=dict(i=i,name=e.name,sound=bool(audio),size=e.size,md5=e.md5,output=out.stat().st_size,frames=n,source_decoded=int(v['nb_read_frames']),width=v['width'],height=v['height'],rate=rate,duration=duration,sha256=digest(out),seconds=now()-t)
        store(rec,r)
        return r
    def repack(folder,media,tag):
        t=now()
        from godot_pck import _rewrite_blocks
        runtime(folder)
        target=folder/source.name
        changes={}
        for name,(path,meta) in media.items():
            if digest(path)!=meta['sha256']:raise ValueError('候选摘要不符 '+name)
            changes[name]=path
        added={'dct.gdextension':(lib/'dct.gdextension').read_bytes()}
        line=b'res://dct.gdextension'
        if extension in pack.by_name:
            original=payload(pack.by_name[extension])
            if line not in original.splitlines():
                cfg=cache/'extension_list.cfg'
                cfg.write_bytes(original.rstrip()+b'\n'+line+b'\n')
                changes[extension]=cfg
        else:added[extension]=line+b'\n'
        _rewrite_blocks(pack,target,replacements=changes,added=added)
        out=pack.reopen(target)
        receipt=out.process(out.entries,workers=workers)
        if set(out.by_name)!=set(pack.by_name)|set(added):raise ValueError('回封清单不符')
        for e in pack.entries:
            new=out.by_name[e.name]
            expected_md5=digest(changes[e.name],'md5') if e.name in changes else e.md5
            if new.md5!=expected_md5 or e.flags!=new.flags:raise ValueError('回封资源不符 '+e.name)
        return dict(replacements=len(media),verified=receipt['verified'],before=source.stat().st_size,
                    after=target.stat().st_size,wall=now()-t,runtime_bytes=sum(f.stat().st_size for f in folder.glob('*.dll')))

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
            def attempt(i):
                try:return process(i)
                except (ValueError,KeyError,AssertionError,RuntimeError,sp.SubprocessError) as exc:
                    return dict(name=videos[i].name,reason=str(exc)[:200] or 'AV1 校验未通过')
            with ThreadPoolExecutor(max_workers=max(1,min(int(workers),5))) as pool:
                for done,r in enumerate(pool.map(attempt,range(len(videos))),1):
                    if 'reason' in r:skipped[r['name']]=r['reason']
                    elif r['output']*20<=r['size']*19:
                        media[r['name']]=(cache/f"{r['i']:03}.ivf",r)
                    else:skipped[r['name']]='节省不足 5%'
                    if progress:print(json.dumps(dict(event='progress',phase='av1',completed=done,total=len(videos))),flush=True)
        stats=dict(codec='av1',preset=preset,crf=crf,skipped=skipped)
        soundtracks=sum(bool(r.get('sound')) for _,r in media.values())
        if voice_rate is not None:
            from godot_voice import encode_voices
            voices,omitted=encode_voices(pack,output,voice_names,workers,progress,voice_rate,ff,cache)
            stats=dict(codec=(video_mode+'+' if video_mode else '')+'opus',kbps=voice_rate,voices=len(voices),
                       voice_saved=sum(pack.by_name[k].size-v[0].stat().st_size for k,v in voices.items()),videos=len(media),skipped_voices=omitted,skipped=skipped)
            if video_mode=='av1':stats.update(preset=preset,crf=crf)
            elif video_mode:stats.update(quality=quality)
            media.update(voices)
        if extra:
            if set(media).intersection(extra):raise ValueError('媒体重复')
            media.update({name:(file,dict(sha256=digest(file))) for name,file in extra.items()})
        stats.update(soundtracks=soundtracks)
        if not media:return dict(stats,count=0)
        result=repack(stage,media,'export')
        if os.path.lexists(output):raise FileExistsError(output)
        stage.rename(output)
        return dict(result,count=len(media),**stats)
