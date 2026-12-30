"""Conservative loose movie conversion. Never execute an input game's runtime."""
from pathlib import Path
import os, hashlib, json, subprocess, tempfile
from concurrent.futures import ThreadPoolExecutor
from contextlib import suppress

# Pairs of nw.dll and ffmpeg.dll tested with local HTMLVideoElement playback.
RUNTIMES = {('5077ebcc6e44db34e9c16746f57dad43a0d503454b50aca60ab87659ee539750', '3ef9b9a996ea9536959721fe3073a1eb9ccb5119e88271261515b9a4fa776979'): '0.48.1', ('11cda20edee3774371137fb7d104463d7ef6a0c99c4b0b3c6813203d1e3264df', '0e30ec7e3549e9ce2cd38c4b275c24fe67ecf808a504dccef57348859de81cd6'): '0.82.0', ('dbb533037434e1c4fef54a1e3d01b3499f652beb727864ac35eff33a03dd2a40', '44917512b58d193b4361f2d07b723346feb7bc69f2b0ff51002b3c76f88d0f71'): '0.48.4'}
SETTINGS = {'av1': ('libsvtav1', '8', 32), 'hevc': ('libx265', 'medium', 26)}

HEVC_PRESETS = ('ultrafast','superfast','veryfast','faster','fast','medium','slow','slower','veryslow','placebo')

def parameters(codec,preset=None,crf=None):
    enc, speed, quality = SETTINGS[codec]
    if preset is not None:
        allowed = tuple(map(str,range(4,13))) if codec=='av1' else HEVC_PRESETS
        if preset not in allowed:
            raise ValueError('无效的视频 preset')
        speed = preset
    if crf is not None:
        if type(crf) is not int or not 0 <= crf <= (63 if codec=='av1' else 51):
            raise ValueError('无效的视频 CRF')
        quality = crf
    return enc, speed, quality

def fingerprint(p):
    h=hashlib.sha256()
    with p.open('rb') as f:
        for block in iter(lambda:f.read(1<<20),b''):h.update(block)
    return h.hexdigest()

def run(exe,*args):
    p=subprocess.run([str(exe),'-v','error',*args],stdin=subprocess.DEVNULL,
                     env=dict(os.environ,SVT_LOG="0"),capture_output=True,timeout=7200,creationflags=getattr(subprocess,'CREATE_NO_WINDOW',0))
    if p.returncode or p.stderr:
        raise ValueError(p.stderr.decode('utf8','replace')[-240:] or '媒体工具失败')
    return p.stdout

def inspect(probe,path):
    info=json.loads(run(probe,'-count_frames','-show_streams','-show_format','-show_chapters','-of','json',path))
    streams=info['streams']
    v=streams[0]
    if (v['codec_type']!='video' or v['pix_fmt']!='yuv420p' or v.get('field_order','unknown') not in ('unknown','progressive')
        or v.get('side_data_list') or info.get('chapters') or v['disposition']['attached_pic']
        or any(k.lower()=='alpha_mode' and val!='0' for k,val in v.get('tags',{}).items())
        or any(s['codec_type']!='audio' for s in streams[1:])):
        raise ValueError('保留透明、特殊像素格式或复杂流')
    return (v['codec_name'],(v['width'],v['height'],int(v['nb_read_frames'])),
            float(info['format']['duration']),[(s['codec_name'],s['sample_rate'],s['channels']) for s in streams[1:]])

def audio_hash(ff,path):
    return run(ff,'-i',path,'-map','0:a','-c:a','copy','-f','streamhash','-hash','sha256','-')

def encode(ff,probe,p,q,codec,preset=None,crf=None):
    if codec=='hevc' and p.suffix.lower()!='.mp4':raise ValueError('H.265 仅处理 MP4')
    src,shape,duration,audio=inspect(probe,p)
    if src==codec:raise ValueError('已是目标编码')
    if any(a[0] not in (('opus','vorbis') if p.suffix.lower()=='.webm' else ('aac',)) for a in audio):
        raise ValueError('未验证的音轨格式')
    enc,preset,crf=parameters(codec,preset,crf)
    opts=['-svtav1-params','lp=4'] if codec=='av1' else ['-tag:v','hvc1','-x265-params','pools=4:log-level=error']
    with tempfile.TemporaryDirectory(dir=q.parent) as temp:
        out=Path(temp)/('encoded'+p.suffix)
        run(ff,'-nostdin','-xerror','-i',p,'-map','0:v:0','-map','0:a?','-c:a','copy',
            '-c:v',enc,'-preset',preset,'-crf',str(crf),'-fps_mode','passthrough',*opts,out)
        size=p.stat().st_size
        gain=size-out.stat().st_size
        if gain*20<size:raise ValueError('节省不足 5%')
        target,frames,seconds,tracks=inspect(probe,out)
        if (target!=codec or frames!=shape or abs(seconds-duration)>0.08 or audio!=tracks
            or (audio and audio_hash(ff,p)!=audio_hash(ff,out))):
            raise ValueError('帧数、尺寸、时长或音轨校验失败')
        run(ff,'-xerror','-i',out,'-map','0','-f','null','-')
        out.rename(q)
        return gain

def runtime_support(root,codec):
    # The same tested pair must be present at conversion and MTool export.
    with suppress(OSError):
        runtime=RUNTIMES.get(tuple(fingerprint(root/n) for n in ('nw.dll','ffmpeg.dll')))
        if codec=='av1' or (codec=='hevc' and runtime=='0.82.0'):
            return runtime
    return None

def compress(files,root,stage,replaced,codec,ff,workers,preset=None,crf=None):
    enc,preset,crf=parameters(codec,preset,crf)
    if not files:return None
    probe=ff.with_name('ffprobe'+ff.suffix) if ff else None
    if not probe or not probe.is_file():
        print('未找到 FFmpeg / ffprobe，保留视频',flush=True)
        return None
    if not runtime_support(root,codec):
        print('运行库未通过 '+codec+' 播放验证，保留视频',flush=True)
        return None
    def process(p):
        try:return encode(ff,probe,p,stage/p.relative_to(root),codec,preset,crf)
        except (OSError,ValueError,IndexError,KeyError,TypeError,subprocess.SubprocessError) as exc:
            print('视频保留',p.name,str(exc),flush=True)
            return 0
    saved=count=0
    with ThreadPoolExecutor(min(workers,2)) as pool:
        for p,gain in zip(files,pool.map(process,files)):
            if gain:
                replaced.add(p)
                saved+=gain
                count+=1
                print('视频已压缩',p.name,gain,'bytes',flush=True)
    if count:
        return dict(version=1,codec=codec,encoder=enc,preset=preset,crf=crf,audio='copy',saved=saved,count=count)
