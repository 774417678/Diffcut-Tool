"""MV/MZ loose-file image deltas. Build in a unique sibling, never mutate input."""
from pathlib import Path
from concurrent.futures import FIRST_COMPLETED, ThreadPoolExecutor, wait
from contextlib import nullcontext
import hashlib, io, json, os, re, shutil, stat, sys, uuid
import base64, subprocess, tempfile, zlib
from collections import Counter, deque
import image_pipeline as pipeline
from PIL import Image
import pixels, codec, translation, canvas_codec, image_storage

HERE=Path(__file__).resolve().parent

def walk(folder, images, directories, in_save=False):
    for p in folder.iterdir():
        # Save trees are copied verbatim, including any nested logs and empty folders.
        name=p.name.lower()
        if not in_save and images not in p.parents and name in {'logs','errorlog.txt','.rvf-user','.delta-user'}:continue
        s=p.lstat()
        if stat.S_ISLNK(s.st_mode) or getattr(s,'st_file_attributes',0)&1024:raise ValueError('不支持链接 '+str(p))
        if stat.S_ISDIR(s.st_mode):
            directories.append(p)
            yield from walk(p,images,directories,in_save or name=='save')
        elif stat.S_ISREG(s.st_mode):yield p
        else:raise ValueError(str(p))

PNG_START=b'\x89PNG\r\n\x1a\n\x00\x00\x00\rIHDR'
MV_HEADER=bytes.fromhex('5250474d560000000003010000000000')

def _read_image(path,fast,analyze):
    buf=path.read_bytes();prefix=''
    if buf.startswith(MV_HEADER):
        prefix=buf[:32].hex()
        buf=PNG_START+buf[32:]
    if not buf.startswith(b'\x89PNG\r\n\x1a\n') or buf[24:25]!=b'\x08':raise ValueError('not 8bit PNG')
    with Image.open(io.BytesIO(buf)) as im:
        codec._size(*im.size)
        if im.is_animated or im.info.get('exif'):raise ValueError('preserve metadata')
        # pngjs clears hidden RGB for these transparency keys while Pillow retains it.
        if im.mode in ('L','RGB') and 'transparency' in im.info:raise ValueError('preserve color-key transparency')
        pos=8;colors=[]
        while pos+12<=len(buf):
            n=int.from_bytes(buf[pos:pos+4],'big');tag=buf[pos+4:pos+8]
            if tag==b'IDAT':break
            if tag in (b'iCCP',b'gAMA',b'cHRM',b'sRGB',b'cICP'):colors.append(buf[pos:pos+12+n])
            pos+=12+n
        raw,features=pixels.analyze_png(buf,*im.size,analyze) if fast else (None,None)
        if raw is None:
            raw = im.convert('RGBA').tobytes()
        metadata = dict(color=b''.join(colors), prefix=prefix, info=im.info.copy())
        return pipeline.Frame(im.size, raw, metadata, features)


def rgba(path, fast=False):
    frame = _read_image(path, fast, False)
    image = frame.image()
    image.info.update(frame.metadata['info'])
    image.info.update(cgt_color=frame.metadata['color'], cgt_prefix=frame.metadata['prefix'])
    if fast:
        image.info['cgt_raw'] = frame.raw
    return image


def feature(path, keep_pixels=False):
    try:
        frame = _read_image(path, keep_pixels, keep_pixels)
    except (ValueError, OSError, Image.DecompressionBombError):
        return None
    record = pipeline.describe(frame, keep_pixels)
    if keep_pixels:
        metadata = record.pop('metadata')
        record.update(color=metadata['color'], prefix=metadata['prefix'], info=metadata['info'])
    return record


def plan(paths, pool, on_pair=None, window=8, on_base=None, duplicates=None):
    def analyze(path):
        return feature(path, on_pair is not None or on_base is not None)

    records = pipeline.ordered_map(pool, analyze, paths, window, duplicates)
    return pipeline.match(paths, records, on_pair, on_base)


def _spine_texture(path,web):
    # Spine reads the entire file through Image.src instead of MV Bitmap.
    return path.relative_to(web).parts[1].lower()=='spines'


class RPGImages(pipeline.ImageAdapter):
    def __init__(self, root, web, stage, fmt='png', method=4, quality=90, wrapped_level=None):
        self.wrapped_level = wrapped_level
        self.fmt, self.method, self.quality = fmt, method, quality
        self.root = root
        self.web = web
        self.stage = stage

    def plan(self, paths, pool, on_pair, window, on_base, duplicates):
        return plan(paths, pool, on_pair, window, on_base, duplicates)

    def decode(self, path):
        return _read_image(path, True, False)

    def prepare(self, path, base, record):
        color = base64.b64encode(record['color']).decode('ascii')
        limit = path.stat().st_size - len(color) - 513
        member = dict(name=path.relative_to(self.web).as_posix(),
                      base=base.relative_to(self.web).as_posix(),
                      width=record['width'], height=record['height'],
                      color=color, prefix=record['prefix'])
        return limit, member

    def exact_copy(self,path,base,member,payload,limit):
        if (len(payload)!=108 or payload[9]!=2 or limit<len(payload)
                or base.stat().st_size!=path.stat().st_size):
            return
        data=base.read_bytes()
        prefix=member['prefix']
        if prefix:
            if not data.startswith(MV_HEADER) or data[:32].hex()!=prefix:return
        elif path.suffix.lower()!='.png' or base.suffix.lower()!='.png' or not data.startswith(PNG_START):return
        if data==path.read_bytes():
            # The reserved 513 bytes already include index metadata. Check the real
            # serialized size for small images instead of charging for it twice.
            if limit<len(payload)+170:
                card=len(json.dumps(member,ensure_ascii=False,separators=(',',':')).encode('utf8'))
                if len(payload)+card+149>=len(data):return
            member['exactFile']=[canvas_codec.digest(data),canvas_codec.digest(payload)]

    def write_atlas(self,path,base,record,ref,member,limit):
        # MV 1.6: the atlas reader only accepts loose PNG. For a pair
        # of MV containers use the existing lossless delta reader instead.
        # Identical files are already handled by the pipeline before this call.
        if (self.wrapped_level is not None and record['prefix']
                and path.suffix.lower()==base.suffix.lower()=='.rpgmvp'
                and not _spine_texture(path,self.web) and not _spine_texture(base,self.web)):
            payload=pixels.encode(ref.raw,record['raw'],*ref.size,self.wrapped_level,
                                  max_size=limit,base_digest=ref.digest,strategy=0)
            if payload is None:return None
            stored=self.write(path,payload)
            if codec.decode(ref.raw,stored,*ref.size,restore=pixels.restore)!=record['raw']:
                raise ValueError('MV 兼容差分回读不一致')
            return member
        # Only the tested loose PNG format. Keep color management identical
        # for base and patch; never reuse a different profile on the base.
        if path.suffix.lower()!='.png' or base.suffix.lower()!='.png' or record['prefix'] or limit<350:
            return None
        if _spine_texture(path,self.web):
            return None
        file=base.read_bytes()
        if not file.startswith(PNG_START) or file[24:26] not in (b'\x08\x06',b'\x08\x02'):
            return None
        if canvas_codec.color_chunks(file)!=record['color']:
            return None
        raw=record['raw']
        image,rects=canvas_codec.atlas(ref.raw,raw,*ref.size)
        fmt=image_storage.choose(self.fmt,image)
        if fmt.endswith('-lossy') and not _webp_eligible(path,self.web,True):
            fmt=fmt.split('-')[0]
        profile=record['info'].get('icc_profile')
        if fmt.startswith('webp') and (max(image.size)>16383 or not _webp_color_ok(record['color'],record['info'])):
            fmt='png'
        payload,decoded=image_storage.encode_atlas(image,fmt,self.method,self.quality,profile)
        if len(payload)>limit:return None
        if fmt.endswith('-lossy'):
            raw=canvas_codec.compose(ref.raw,decoded,*ref.size,rects)
        meta=dict(size=list(image.size),rects=rects,baseFile=canvas_codec.digest(file),format=fmt,
                  signature=canvas_codec.signature(payload,rects),baseRaw=ref.digest.hex(),
                  target=canvas_codec.digest(raw))
        if len(payload)+len(json.dumps(meta,separators=(',',':')))>limit:return None
        member['atlas']=meta
        stored=self.write(path,payload)
        if canvas_codec.restore(ref.raw,stored,*ref.size,meta)!=raw:
            raise ValueError('图集回读不一致')
        return member

    def write(self, path, payload):
        output = self.stage / path.relative_to(self.root)
        with output.open('xb') as stream:
            stream.write(payload)
        return output.read_bytes()


def guard_empty_slot(web):
    # This specific plugin draws slot 1 unconditionally even on a fresh install.
    path=web/'js/plugins/BB_CustomSaveWindow.js'
    if not path.is_file():return False
    code=path.read_bytes()
    old=b'if(index == 0 && SceneManager._scene.constructor === Scene_Save){'
    if (code.count(old)!=1 or b'var info = DataManager.loadSavefileInfo(id);' not in code
            or b'this.drawContents(info, rect, valid);' not in code or b'info.title' not in code):return False
    fixed=code.replace(old,b'if(info && index == 0 && SceneManager._scene.constructor === Scene_Save){')
    tmp=path.with_name(path.name+'.'+uuid.uuid4().hex+'.tmp')
    with tmp.open('xb') as stream:stream.write(fixed)
    os.replace(tmp,path)
    print('已兼容 BB_CustomSaveWindow 首个存档槽为空的情况',flush=True)
    return True


# Keep native MV/MZ paths. NW.js sniffs the image after the engine unwraps it.
# Never transcode a delta or a reference: both hashes depend on exact RGBA.
LOSSY_FOLDERS={'pictures','parallaxes','titles1','titles2','battlebacks1','battlebacks2'}

def image_key(web):
    try:
        info=json.loads((web/'data/System.json').read_text('utf-8-sig'))
        key=info.get('encryptionKey') if isinstance(info,dict) else None
        if isinstance(key,str) and re.fullmatch('[0-9a-fA-F]{32}',key):return bytes.fromhex(key)
    except (OSError,ValueError):pass
    return None

def _available_memory():
    if os.name=='nt':
        import ctypes
        # MEMORYSTATUSEX starts with two DWORDs followed by eight-byte fields.
        status=(ctypes.c_uint64*8)()
        status[0]=ctypes.sizeof(status)
        if ctypes.windll.kernel32.GlobalMemoryStatusEx(ctypes.byref(status)):
            return status[2]
    return 2<<30

def _webp_workers(limit,largest,available):
    # Budget for libwebp's intermediate planes, verification and the RGBA source.
    per_image=(16<<20)+largest*10
    return max(1,min(limit,os.cpu_count() or limit,available//3//per_image))

def _webp_eligible(path,web,lossy):
    return not lossy or path.relative_to(web/'img').parts[0].lower() in LOSSY_FOLDERS

def _duplicate_images(sizes,pool,window=16):
    # Hash only candidates of the same size and format, in source order.
    counts=Counter(sizes.values())
    candidates=[p for p,key in sizes.items() if counts[key]>1]
    def identify(path):
        with path.open('rb') as stream:
            return sizes[path],hashlib.file_digest(stream,'sha256').digest()
    first={}
    duplicates={}
    for path,key in zip(candidates,pipeline.ordered_map(pool,identify,candidates,window)):
        if key in first:duplicates[path]=first[key]
        else:first[key]=path
    return duplicates

def _webp_groups(paths,duplicates):
    groups={}
    for path in paths:
        groups.setdefault(duplicates.get(path,path),[]).append(path)
    return list(groups.values())

def _webp_jobs(pool,convert,groups,parallel):
    source=iter(groups)
    active={}
    while True:
        while len(active)<2*parallel:
            group=next(source,None)
            if group is None:break
            active[pool.submit(convert,group)]=group
        if not active:return
        done,_=wait(active,return_when=FIRST_COMPLETED)
        for job in done:
            yield active.pop(job),job.result()

def _webp_color_ok(colors,meta):
    return not (b'cICP' in colors or ('icc_profile' in meta and not meta['icc_profile'])
            or (not meta.get('icc_profile') and 'srgb' not in meta and
                (meta.get('gamma',0.45455)!=0.45455 or 'chromaticity' in meta)))


def independent_bytes(path,web,key,fmt,method,quality,compensate=False):
    if fmt.startswith('webp'):
        return webp_bytes(path,web,key,fmt=='webp-lossy',method,quality), 'webp'
    try:frame=_read_image(path,True,False)
    except (ValueError,OSError,Image.DecompressionBombError):return None,'png'
    image=frame.image()
    color,info=frame.metadata['color'],frame.metadata['info']
    # Match delta-bridge.js dimensions and canCompensateWebP. Keep profiled
    # translucent images on PNG, since the bridge needs straight RGBA.
    allowed=(compensate and fmt=='auto' and not color and not info.get('icc_profile')
             and image.width*image.height*4<=64*1024*1024 and max(image.size)<=16383
             and path.stat().st_size<=80*1024*1024)
    if (allowed or image_storage.choose(fmt,image)=='webp') and _webp_color_ok(color,info):
        return webp_bytes(path,web,key,False,method,quality,frame), 'webp'
    if fmt=='png-lossy':
        image=image_storage.reduce_rgb(image,quality)
    prefix=bytes.fromhex(frame.metadata['prefix'])
    data=_png_bytes(image,prefix,frame.metadata['color'],level=9)
    if len(data)>=path.stat().st_size:return None,'png'
    with Image.open(io.BytesIO(PNG_START+data[32:] if prefix else data)) as check:
        if check.convert('RGBA').tobytes()!=image.tobytes():
            raise ValueError('PNG 图像校验失败')
    return data,'png'


def webp_bytes(p,web,key,lossy,method,quality,frame=None):
    if not _webp_eligible(p,web,lossy):return None
    try:frame=frame or _read_image(p,True,False)
    except (ValueError,OSError,Image.DecompressionBombError):return None
    if max(frame.size)>16383:return None
    wrapper=bytes.fromhex(frame.metadata['prefix'])
    if wrapper:
        if not key or wrapper!=MV_HEADER+bytes(a^b for a,b in zip(PNG_START,key)):return None
    elif p.suffix.lower()!='.png':return None
    # Preserve embedded profiles. Do not silently discard custom gamma/primaries.
    meta=frame.metadata['info']
    if not _webp_color_ok(frame.metadata['color'],meta):return None
    limit = p.stat().st_size - (16 if wrapper else 0)
    data = pipeline.encode_webp(frame, lossy, method, quality, meta.get('icc_profile'), limit)
    if data is None:return None
    if wrapper:data=MV_HEADER+bytes(a^b for a,b in zip(data[:16],key))+data[16:]
    return data

# Approximate source bitrate floors (mono, stereo), not constant output targets.
# The engine's native Ogg reader uses Vorbis comments and sample positions.
AUDIO_FLOORS={1:(64,88),2:(72,104),3:(80,120),4:(88,144),5:(96,176),6:(112,208),7:(128,248),8:(160,288),9:(192,352)}
OPUS_RATES=(128,160,192,256)
OPUS_RUNTIMES={
    ('5077ebcc6e44db34e9c16746f57dad43a0d503454b50aca60ab87659ee539750', '3ef9b9a996ea9536959721fe3073a1eb9ccb5119e88271261515b9a4fa776979'),
    ('11cda20edee3774371137fb7d104463d7ef6a0c99c4b0b3c6813203d1e3264df', '0e30ec7e3549e9ce2cd38c4b275c24fe67ecf808a504dccef57348859de81cd6'),
    ('4a3f39e9476288d109dbfe0b0c245f032ebf920c5142af36a2a15b31f9ff2139', '0e09a91038273416e9c759a74d7febabcabd815aff8090bae384c2402f3cff27'),
    ('dbb533037434e1c4fef54a1e3d01b3499f652beb727864ac35eff33a03dd2a40', '44917512b58d193b4361f2d07b723346feb7bc69f2b0ff51002b3c76f88d0f71'),
}

def opus_runtime(root,key):
    import nw_runtime
    from video_compression import fingerprint
    folder=nw_runtime.locate(key) if key else root
    try:
        return tuple(fingerprint(folder/name) for name in ('nw.dll','ffmpeg.dll')) in OPUS_RUNTIMES
    except OSError:
        return False

def verify_opus(data,channels,rate,samples):
    if len(data)<47 or data[:4]!=b'OggS' or data[28:36]!=b'OpusHead' or data[37]!=channels:
        raise ValueError('Opus header')
    skip=int.from_bytes(data[38:40],'little')
    end=data.rfind(b'OggS')
    if end<47 or end+27>len(data) or not data[end+5]&4:
        raise ValueError('Opus EOS')
    length=int.from_bytes(data[end+6:end+14],'little')-skip
    if abs(length*rate-samples*48000)>rate:
        raise ValueError('Opus duration')

AUDIO_EXT={'.ogg','.rpgmvo','.ogg_'}

def audio_encoder():
    # Only use an explicitly installed tool, never one from the game or cwd.
    for folder in [HERE.parent/'tools'/'ffmpeg',*(Path(s.strip('"')) for s in os.get_exec_path() if s)]:
        if not folder.is_absolute():continue
        exe=folder/('ffmpeg.exe' if os.name=='nt' else 'ffmpeg')
        if exe.is_file():return exe
    return None

def vorbis_info(data):
    # Reject chained, multiplexed, truncated and non-Vorbis streams. Only a
    # single unbroken header/comment packet is supported for loop preservation.
    pos=seq=0;serial=None;comments=None;last=-1
    while pos<len(data):
        if data[pos:pos+5]!=b'OggS\0' or pos+27>len(data):raise ValueError('page')
        flags=data[pos+5];sid=data[pos+14:pos+18];n=data[pos+26]
        start=pos+27+n;end=start+sum(data[pos+27:start])
        if (not n or end>len(data) or (serial is not None and serial!=sid)
                or int.from_bytes(data[pos+18:pos+22],'little')!=seq
                or bool(flags&4)!=(end==len(data)) or bool(flags&2)!=(seq==0)):raise ValueError('stream')
        serial=sid
        if seq==0:
            if data[start:start+11]!=b'\x01vorbis\0\0\0\0' or end-start!=30:raise ValueError('header')
            channels=data[start+11];rate=int.from_bytes(data[start+12:start+16],'little')
            if channels not in (1,2) or rate not in (44100,48000):raise ValueError('format')
        if seq==1:
            if data[start:start+7]!=b'\x03vorbis':raise ValueError('comment')
            cursor=start+7
            def number():
                nonlocal cursor
                if cursor+4>end:raise ValueError('length')
                cursor+=4
                return int.from_bytes(data[cursor-4:cursor],'little')
            vendor=number();cursor+=vendor
            count=number();comments=[]
            if count>512:raise ValueError('count')
            for _ in range(count):
                size=number()
                if cursor+size>end:raise ValueError('tag')
                tag=data[cursor:cursor+size];cursor+=size
                if b'LOOP' in tag.upper():
                    if not re.fullmatch(rb'(?i)LOOP(?:START|LENGTH|END)=[0-9]{1,12}',tag):raise ValueError('loop')
                    comments.append(tag)
            if cursor>=end or not data[cursor]&1:raise ValueError('framing')
        last=int.from_bytes(data[pos+6:pos+14],'little',signed=True)
        seq+=1;pos=end
    if comments is None or last<=0 or last>rate*1200:raise ValueError('duration')
    return channels,rate,last,sorted(comments)

def ff_audio(exe,data,quality=None,tail=0):
    args=[str(exe),'-nostdin','-hide_banner','-loglevel','error','-xerror','-threads','1',
          '-protocol_whitelist','pipe','-f','ogg','-i','pipe:0','-map','0:a:0','-threads','1']
    if quality is not None and quality>9:  # Opus kbps after adjusting for channels
        args+=['-af','asettb=1/sr,asetpts=N','-ar','48000','-map_metadata','-1',
               '-c:a','libopus','-application','audio','-vbr','on','-compression_level','10',
               '-b:a',str(quality)+'k','-f','ogg','pipe:1']
    elif quality is None:args+=['-f','null','-']
    else:
        # N is an integer sample position. N/SR/TB could round down a sample.
        filters='asettb=1/sr,asetpts=N'
        if tail:filters+=',apad=pad_len=%d'%tail
        args+=['-af',filters,'-map_metadata:s:a:0','0:s:a:0','-c:a','libvorbis','-q:a',str(quality),'-f','ogg','pipe:1']
    return subprocess.run(args,input=data,capture_output=True,check=True,timeout=180,
                          creationflags=getattr(subprocess,'CREATE_NO_WINDOW',0)).stdout

def compress_audio(path,key,quality,exe):
    size=path.stat().st_size
    if not 32768<=size<=64*1024*1024:return None,'范围外'
    data=path.read_bytes();wrapped=path.suffix.lower()!='.ogg'
    if wrapped:
        if not key or not data.startswith(MV_HEADER):return None,'非标准封装'
        data=bytes(a^b for a,b in zip(data[16:32],key))+data[32:]
    try:original=vorbis_info(data)
    except ValueError:return None,'不支持'
    channels,rate,samples,loops=original
    if samples<rate*2:return None,'短音'
    opus=quality in OPUS_RATES
    if opus:
        if loops:return None,'保留循环'
        quality=quality*channels//2
        floor=quality
    else:
        floor=AUDIO_FLOORS[quality][channels-1]
    if len(data)*8*rate<=samples*1000*floor:return None,'低码率'
    try:
        packed=ff_audio(exe,data,quality)
        if len(packed)*100>len(data)*95:return None,'收益不足'
        if opus:
            verify_opus(packed,channels,rate,samples)
        else:
            check=vorbis_info(packed)
            # Some sources decode a fraction short of their container duration.
            # Only compact presets can retry from the ORIGINAL, never trim or
            # pad a tagged loop, and still require exact metadata after retry.
            missing=samples-check[2]
            if (quality<=3 and not loops and not check[3] and check[:2]==original[:2]
                    and 0<missing<=rate//500):
                packed=ff_audio(exe,data,quality,tail=missing)
                if len(packed)*100>len(data)*95:return None,'收益不足'
                check=vorbis_info(packed)
            if check!=original:return None,'时长或循环信息不符'
        ff_audio(exe,packed)  # Full decode, not only container inspection.
    except (ValueError,OSError,subprocess.SubprocessError):return None,'编码或复核失败'
    if wrapped:packed=MV_HEADER+bytes(a^b for a,b in zip(packed[:16],key))+packed[16:]
    return packed,'已压缩'

def audio_pass(files,root,web,stage,replaced,quality,workers):
    exe=audio_encoder()
    if not exe:
        print('未找到 FFmpeg，音频保留原样。请将含 libopus / libvorbis 的 ffmpeg.exe 放入启动器 tools/ffmpeg 或加入 PATH。',flush=True)
        return 0,0
    key=image_key(web);tracks=[p for p in files if web/'audio' in p.parents and p.suffix.lower() in AUDIO_EXT
                               and 'save' not in (s.lower() for s in p.relative_to(web).parts[:-1])]
    if not key:
        wrapped=sum(p.suffix.lower()!='.ogg' for p in tracks)
        if wrapped:print('音频 · %d 个封装文件缺少标准项目配置，保留原件。可在右侧磁盘压缩选择「仅影音和资源包」做无损 LZX。'%wrapped,flush=True)
    if quality in OPUS_RATES:
        mono,stereo=quality//2,quality
        label='Opus VBR'
    else:
        mono,stereo=AUDIO_FLOORS[quality]
        label='Vorbis Q%d'%quality
    print('音频 · Ogg %s · %d 个候选 · 源码率门槛：单声道 >%d / 双声道 >%d kbps'%(label,len(tracks),mono,stereo),flush=True)
    def process(p):
        b,reason=compress_audio(p,key,quality,exe)
        if not b:return None,reason,0
        q=stage/p.relative_to(root);q.parent.mkdir(parents=True,exist_ok=True)
        with q.open('xb') as f:f.write(b)
        if q.read_bytes()!=b:raise ValueError('音频写入校验失败')
        return p,reason,p.stat().st_size-len(b)
    totals=Counter();saved=0
    with ThreadPoolExecutor(min(4,workers)) as pool:
        for i,(p,reason,gain) in enumerate(pool.map(process,tracks),1):
            totals[reason]+=1;saved+=gain
            if p:replaced.add(p)
            if i%100==0:print('音频复核',i,'/',len(tracks),flush=True)
    print('音频减少 %.2f MiB · '%(saved/1048576)+'，'.join('%s %d'%item for item in totals.items()),flush=True)
    return totals['已压缩'],saved

HELP_FILE='下载游戏后打不开点我.txt'
PARAM_FILE='有损压缩参数.json'
REPO='https://github.com/774417678/Diffcut-Tool'
DISTRIBUTION='严禁将裁剪后的RPG Maker游戏直接分发，必须使用导出游戏。请勿将有损压缩后的游戏进行分发。'
DELTA_TAG=b'<script src="js/cgt-delta.js"></script>'
PNG_ADDON='cgt-png-native.node'
PNG_IA32='cgt-png-ia32.node'


WEBP_SUPPORT=('libwebpdecoder.dll','libwebp-COPYING.txt')

def _webp_atlas(members):
    return any(m.get('atlas',{}).get('format','').startswith('webp') for m in members)

def _embed_loader(js,webp_atlas=False):
    shutil.copytree(HERE/'cgt-png',js/'cgt-png',ignore=shutil.ignore_patterns(PNG_ADDON))
    shutil.copyfile(HERE/'delta-bridge.js',js/'cgt-delta.js')
    addon=HERE/'cgt-png'/PNG_ADDON
    if not addon.is_file():addon=HERE/PNG_ADDON
    if webp_atlas:
        if not addon.is_file():raise ValueError('缺少图集解码组件')
        for support in WEBP_SUPPORT:shutil.copyfile(HERE/support,js/'cgt-png'/support)
    if addon.is_file():
        with (js/PNG_ADDON).open('xb') as output, addon.open('rb') as source:
            shutil.copyfileobj(source,output)


EXTERNAL_MARKER='.diffcut-loader'
EXTERNAL_VALUE=b'diffcut-rpg-v1'
# A small hand-off only: no decoder, absolute machine path or game-provided module path.
EXTERNAL_TAG='''<script id="diffcut-external-v1">(function(){try{
var home=process.env.DIFFCUT_RPG_HOME,path=require('path');
if(!home||!path.isAbsolute(home))throw Error('DCTool required');
require(path.join(home,'delta-bridge.js')).attach(window);
}catch(e){window.stop();document.body.textContent='此裁剪版需要使用 Diffcut Tool 2.4.1 或更新版本启动，请将游戏目录添加到工具的游戏库。';console.error(e);}})();</script>'''.encode('utf8')


def _select_images(root,web,mv16,members,choices,alternate,method,quality,cache):
    """One-hop references stay byte-identical. Ties release the reference."""
    def size(obj):return len(json.dumps(obj,ensure_ascii=False,separators=(',',':')).encode('utf8'))
    def gain(p):return alternate.get(p,(None,0))[1]
    def cost(p):return p.stat().st_size-gain(p)
    def label(p):return size(p.relative_to(web).as_posix())+1 if p in alternate else 0
    def lists(excluded):
        result=0
        for kind in ('png','webp'):
            names=[p.relative_to(web).as_posix() for p,(k,_) in alternate.items() if k==kind and p not in excluded]
            if names:
                meta=dict(version=1,lossy=True,method=9 if kind=='png' else method,quality=quality,
                          count=len(names),saved=sum(gain(web/n) for n in names),files=names)
                if kind=='png':meta['codec']='PNG'
                result+=size(meta)
        return result
    clean=lists(set());bridge=(HERE/'delta-bridge.js').stat().st_size+len(DELTA_TAG)+2
    support=HERE/'cgt-png'
    js=sum(f.stat().st_size for f in support.iterdir() if f.is_file() and f.name not in (PNG_IA32,PNG_ADDON))
    native=support/PNG_ADDON
    if not native.is_file():native=HERE/PNG_ADDON
    addon=native.stat().st_size if native.is_file() else 0
    x86=(support/PNG_IA32).stat().st_size if (support/PNG_IA32).is_file() else 0
    shared_bridge=mv16 and any(k=='webp' for k,_ in alternate.values())
    groups={};benefit={};sizes={}
    for m in members:
        p=web/m['name'];ref=web/m['base'];sizes[p]=choices[p].stat().st_size
        benefit[p]=cost(p)+label(p)-sizes[p]-size(m)-1
        if benefit[p]>0:groups.setdefault(ref,[]).append(m)
    best=0;selected=[];compact=False
    # Charge the WebP atlas decoder only if an atlas actually survives.
    for allow in ([False,True] if _webp_atlas(members) else [False]):
        refs=set();targets=set()
        for ref,rows in groups.items():
            paths=[web/m['name'] for m in rows if allow or not _webp_atlas([m])]
            if sum(benefit[p] for p in paths)>gain(ref)+label(ref):
                refs.add(ref);targets.update(paths)
        if not targets:continue
        rows=[m for m in members if web/m['name'] in targets]
        index=dict(version=2,files=rows);extra=js+(0 if shared_bridge else bridge)
        if any('atlas' in m for m in rows):
            pkg=cache/'package.json';shutil.copyfile(root/pkg.name,pkg)
            before=pkg.stat().st_size;canvas_codec.configure(cache,index);extra+=pkg.stat().st_size-before
        plugin=web/'js/plugins/BB_CustomSaveWindow.js'
        if web!=root and plugin.is_file():
            probe=cache/'js/plugins'/plugin.name;probe.parent.mkdir(parents=True,exist_ok=True)
            shutil.copyfile(plugin,probe)
            if guard_empty_slot(cache):
                extra+=probe.stat().st_size-plugin.stat().st_size
                index['slot_guard']=hashlib.sha256(probe.read_bytes()).hexdigest()
        required=_webp_atlas(rows)
        if required:extra+=addon+sum((HERE/f).stat().st_size for f in WEBP_SUPPORT)
        net=sum(cost(p)-sizes[p] for p in targets)-sum(gain(p) for p in refs)
        net+=clean-lists(refs|targets)-size(index)-extra
        optional=x86+(0 if required else addon)
        if net>best:
            best=net;selected=rows;compact=net<=optional
    print('有损择优 · 差分候选 %d · 单图胜出 %d · 最终差分 %d · 回退 %d · 扣除基准与必需组件净省 %d 字节'%
          (len(members),sum(v>0 for v in benefit.values()),len(selected),len(members)-len(selected),best),flush=True)
    return selected,compact


def write_notices(root,engine,webp,audio,help_needed=True,external=False,video=None):
    if help_needed:
        text=('Diffcut Tool · RPG Maker MV / MZ 游戏库与裁剪工具\n'+REPO+'\n\n'
              '本工具支持图片差分、WebP、音频压缩和共享 NW.js 运行库。\n'
              '请完整解压游戏，保留所有目录和隐藏文件。已导出并合回运行库的版本可从游戏主程序启动。\n'
              '没有主程序或提示缺少公共运行库？请联系提供者使用原游戏库的「导出游戏」，不要单独复制裁剪目录。\n'
              '仅下载工具不会补齐缺失的游戏资源或运行库。\n\n'+DISTRIBUTION+'\n')
        if external:
            text=('Diffcut Tool · RPG Maker MV / MZ 裁剪版（兼容模式需要 DCTool 2.4.1 或更新版本，掩码及图集模式需要相应的 Windows 测试版）\n'+REPO+'\n\n'
                  '已包含游戏运行库 NW.js，未附带图片差分加载组件。请勿双击游戏 EXE。\n'
                  '完整解压并保留隐藏文件，把整个游戏文件夹放入 DCTool 游戏库，或拖入工具后选择「原样加入」。\n'
                  '请从游戏库启动。若要直接运行 EXE，请在工具中重新导出为「独立运行版」。\n\n'+DISTRIBUTION+'\n')
        path=root/HELP_FILE
        if path.exists() and REPO not in translation.read(path,65536).decode('utf-8-sig'):
            raise ValueError('已有同名说明文件，未覆盖：'+HELP_FILE)
        path.write_text(text,encoding='utf-8-sig',newline='\r\n')
    if not (video or audio or (webp and webp['lossy'])):return
    record={'tool':'Diffcut Tool','schema':1,'engine':engine,'notice':'有损处理不可逆，完全还原不能恢复原始画质或音质。请勿将有损压缩后的游戏进行分发。'}
    if webp and webp['lossy']:
        record['image']={'codec':webp.get('codec','WebP'),'lossy':True,**{k:webp[k] for k in ('method','quality','count','saved')}}
    if audio:
        record['audio']={'codec':'Ogg Vorbis','mode':'VBR','count':audio['count'],'saved':audio['saved']}
        if audio.get('codec')=='opus':
            record['audio'].update(codec='Ogg Opus',mono_kbps=audio['mono_kbps'],stereo_kbps=audio['stereo_kbps'])
        else:
            record['audio']['quality']=audio['quality']
    if video:record["video"]=video
    path=root/PARAM_FILE
    if path.exists():
        old=json.loads(translation.read(path,1<<20).decode('utf-8-sig'))
        if old==record:return
        if not isinstance(old,dict) or old.get('tool')!='Diffcut Tool' or old.get('schema')!=1:raise ValueError('已有同名参数文件，未覆盖：'+PARAM_FILE)
        if all(old.get(k)==v for k,v in record.items()):return
        previous=old.pop('previous',[])
        record['previous']=[*previous,old]
    path.write_text(json.dumps(record,ensure_ascii=False,indent=2)+'\n',encoding='utf8')


def build(root,engine,dest,shared=False,exe=None,level=3,workers=8,webp=0,webp_method=4,webp_quality=90,audio=0,delta_mode=0,image_format=None,image_reencode=False,video=None,video_preset=None,video_crf=None,diffcut=True,webp_compensation=False):
    # Older clients supply only webp and delta_mode. Keep that protocol intact.
    if type(diffcut) is not bool:raise ValueError('无效的 Diffcut 选项')
    managed=image_format is not None
    if type(webp_compensation) is not bool or type(image_reencode) is not bool or (managed and image_format not in image_storage.FORMATS):
        raise ValueError('无效的图像存储设置')
    if type(delta_mode) is not int or delta_mode not in (0,1,2,3):raise ValueError('无效的差分模式')
    if diffcut and (not managed or image_reencode) and delta_mode in (1,2):print('像素掩码差分 · '+('快速' if delta_mode==1 else '体积优先'),flush=True)
    if video not in (None,"av1","hevc"):raise ValueError("无效的视频编码")
    if video_preset is not None or video_crf is not None:
        if video not in ('av1','hevc'):raise ValueError('请先选择视频编码器')
        from video_compression import parameters
        parameters(video,video_preset,video_crf)
    if type(audio) is not int or (audio!=0 and audio not in AUDIO_FLOORS and audio not in OPUS_RATES):raise ValueError('无效的音频质量')
    if (type(webp) is not int or webp not in (0,1,2) or type(webp_method) is not int or not 0<=webp_method<=6
            or type(webp_quality) is not int or not 0<=webp_quality<=100):raise ValueError('无效的 WebP 参数')
    if type(level) is not int or level not in (1,3,6,9) or type(workers) is not int or not 1<=workers<=16:
        raise ValueError('无效的图片差分参数')
    root=Path(root).resolve(strict=True);dest=Path(dest).resolve()
    if engine in ('XP','VX','VX Ace'):
        import rgss
        return rgss.build(root,engine,dest,exe,workers,level,diffcut=diffcut)
    if engine not in ('MV','MZ'):raise ValueError('仅支持 RPG Maker MV/MZ')
    if os.path.lexists(dest) or root in dest.parents:raise ValueError('请选择独立、未存在的输出目录')
    web=root/'www' if engine=='MV' else root
    js=web/'js';html=(web/'index.html').read_bytes();body=re.search(br'<body\b[^>]*>',html,re.I)
    if not body or not (js/('rpg_core.js' if engine=='MV' else 'rmmz_core.js')).is_file():raise ValueError('不支持的网页结构')
    core=(js/'rpg_core.js').read_bytes() if engine=='MV' else b''
    mv16=bool(re.search(rb'RPGMAKER_VERSION\s*=\s*["\x27]1\.6\.',core))
    standalone=not diffcut
    if not diffcut:
        delta_mode=0
        print('Diffcut 已关闭 · 独立存储图片',flush=True)
    elif managed:
        if image_reencode:
            if delta_mode==3:delta_mode=1
            print('图像重编码已开启 · 保存编码差分，性能开销大幅增加',flush=True)
        else:
            delta_mode=3
    if delta_mode==3:
        if not mv16 or (managed and not (root/'package.json').is_file()):
            delta_mode=0
            # Atlas eligibility is not the user's DiffCut switch.
            print('不满足 MV 图集条件 · 使用兼容无损差分',flush=True)
    guard_webp = (js/'plugins'/'PixiApngAndGif.js').is_file()
    if not guard_webp and (js/'plugins.js').is_file():
        plugins=(js/'plugins.js').read_text(encoding='utf-8-sig', errors='replace')
        try:
            assignment=re.search(r'\$plugins\s*=\s*',plugins)
            entries,_=json.JSONDecoder().raw_decode(plugins[assignment.end() if assignment else plugins.index('['):])
            guard_webp=isinstance(entries,list) and any(isinstance(p,dict) and p.get('status') is True
                and str(p.get('name')).lower()=='pixiapngandgif' for p in entries)
        except ValueError:
            guard_webp=re.search(r'"name"\s*:\s*"PixiApngAndGif"\s*,\s*"status"\s*:\s*true\b', plugins, re.I)
    fmt,atlas_fmt,compensate='png','png',False
    if managed:
        requested='png' if guard_webp and image_format!='png-lossy' else image_format
        fmt,atlas_fmt,compensate=image_storage.resolve_formats(root,requested,
            webp_compensation and mv16 and (root/'package.json').is_file()
            and all(b'Bitmap.prototype.'+method in core for method in
                    (b'_requestImage',b'decode',b'_clearImgInstance',b'_createCanvas',
                     b'_createBaseTexture',b'_callLoadListeners',b'_onLoad')))
    if guard_webp:
        print('检测到 PixiApngAndGif.js，保留 PNG 格式，跳过 WebP 转码。', flush=True)
        webp=0
    if managed:
        webp={'png':0,'png-lossy':0,'webp':1,'webp-lossy':2,'auto':1}[fmt]
        print('图像存储格式 · '+fmt,flush=True)
    if managed and delta_mode==3 and atlas_fmt in ('webp','webp-lossy','auto') and not image_storage.native_webp_supported(root):
        # IA-32 PNG is supported, but there is no x86 synchronous WebP DLL.
        # Keep independent conversions intact and never emit an unreadable atlas.
        atlas_fmt='png'
        print('此 NW.js 不支持 64 位 WebP 图集，使用 PNG 图集和重复图像复用',flush=True)
    if delta_mode==3 and not standalone:print('MV 1.6 差分图集 · 浏览器解码 · 软件 2D Canvas',flush=True)
    convert_images=managed or bool(webp)
    lossy=fmt.endswith('-lossy') if managed else webp==2
    if webp:
        from PIL import features
        if not features.check('webp'):raise ValueError('当前 Python 缺少 WebP 编码器')
    if (root/EXTERNAL_MARKER).exists():raise ValueError('请选择未裁剪的原版游戏')
    if (root/'game.rvf').exists() or any((js/n).exists() for n in [HOST_PROFILE,'cgt-index.json','cgt-delta.js','cgt-png',PNG_ADDON,'cgt-webp.json','cgt-image.json','cgt-audio.json','cgt-video.json']):raise ValueError('请选择原版游戏')
    # Database may be in a plugin-specific format. Preserve it verbatim.
    directories=[];files=sorted(walk(root,web/'img',directories))
    sizes={}
    for p in files:
        if (web/'img') not in p.parents or p.suffix.lower() not in ('.rpgmvp','.png_','.png'):continue
        if any(part.lower()=='save' for part in p.relative_to(web/'img').parts[:-1]):continue
        size=p.stat().st_size
        if diffcut and managed and not image_reencode and _spine_texture(p,web):continue
        if size>620:sizes[p]=(p.suffix.lower(),size)
    paths=sorted(sizes,key=lambda p:p.as_posix())
    if (root/'.diffcut-nw').exists() or (root/'.diffcut-nw.json').exists():raise ValueError('请选择未共享的原版游戏')
    key=None;excluded=set();added=0;reason='未启用共享'
    if shared:
        import nw_runtime
        try:
            receipt,excluded,added=nw_runtime.prepare(root,engine,exe,files)
            key=receipt['key']
        except (ValueError,OSError,KeyError) as exc:
            reason=str(exc)
            print('保留游戏自带运行库：'+reason,flush=True)
    movies={p for p in files if video and web/'movies' in p.parents and p.suffix.lower() in ('.webm','.mp4')
            and 'save' not in (part.lower() for part in p.relative_to(web).parts[:-1])}
    if not paths and not key and not audio and not movies:raise ValueError('未找到可处理的 PNG 图片')
    print('正在分析图片',len(paths),flush=True)
    dest.parent.mkdir(parents=True,exist_ok=True);stage=dest.parent/('.delta-'+uuid.uuid4().hex);stage.mkdir()
    try:
        output=stage/web.relative_to(root)
        for folder in directories:
            if key and folder.relative_to(root).parts[0].lower() in ('locales','swiftshader'):continue
            (stage/folder.relative_to(root)).mkdir(parents=True,exist_ok=True)
        def copy(p):
            q=stage/p.relative_to(root)
            if key and not q.parent.exists():q.parent.mkdir(parents=True,exist_ok=True)
            with p.open('rb') as a,q.open('xb') as b:shutil.copyfileobj(a,b,1<<20)
            if q.stat().st_size!=p.stat().st_size:raise ValueError('复制失败 '+str(p))
        backend='C++' if pixels.native_diff else 'NumPy'
        decoder='C++ PNG / Pillow' if pixels.native_decode else 'Pillow'
        encoder='libdeflate' if pixels.native_compress else 'zlib'
        if not standalone:print(f'图片解码 · {decoder}，无损差分 · {backend}，压缩 · {encoder} {level}，{workers} 线程',flush=True)
        with ThreadPoolExecutor(workers) as pool, ThreadPoolExecutor(min(workers,3)) as copier:
            copying = set()
            copy_jobs = deque()

            def start_copy(path):
                if path in excluded:
                    return
                if len(copy_jobs) >= 4 * workers:
                    copy_jobs.popleft().result()
                copying.add(path)
                copy_jobs.append(copier.submit(copy, path))

            # A base cannot itself become a delta. WebP eligibility, however,
            # depends on whether any of its candidate deltas actually survived.
            candidates=set(paths)
            for p in files:
                if p not in candidates and p not in movies and not (audio and p.suffix.lower() in AUDIO_EXT):
                    start_copy(p)
            duplicates = _duplicate_images(sizes, pool, 2 * workers) if diffcut else {}
            if standalone:
                members,replaced,image_sizes=[],set(),{}
            else:
                wrapped_level=level if (engine=='MV' and delta_mode==3 and managed
                                        and any(p.suffix.lower()=='.rpgmvp' for p in paths)) else None
                if wrapped_level is not None:
                    print('MV · 容器图片尝试无损兼容差分，普通 PNG 使用图集',flush=True)
                members, replaced, image_sizes = pipeline.run(
                    paths, pool, workers, level, duplicates,
                    RPGImages(root, web, stage, atlas_fmt, webp_method, webp_quality, wrapped_level),
                    start_copy, defer_copy=convert_images, strategy=delta_mode)
            compact=False
            converted=0;saved=0;webp_names=[];png_names=[];png_saved=0
            if convert_images:
                imagekey=image_key(web)
                compare=bool(lossy and members)
                bases={web/m['base'] for m in members}
                # Stage only competing payloads outside their final paths. Encode each
                # independent image once, including references that might be released.
                choices={}; alternate={}
                if compare:
                    cache=stage/('.choices-'+uuid.uuid4().hex);cache.mkdir()
                    for i,m in enumerate(members):
                        p=web/m['name'];choices[p]=cache/str(i)
                        (output/m['name']).rename(choices[p])
                    replaced.clear();bases.clear()
                pending=[p for p in paths if p not in replaced and p not in bases and not (delta_mode==3 and _spine_texture(p,web)) and _webp_eligible(p,web,lossy)]
                for p in bases:start_copy(p)
                groups=_webp_groups(pending,duplicates)
                largest=max((image_sizes.get(p,64<<20) for p in pending),default=0)
                parallel=_webp_workers(workers,largest,_available_memory())
                mode='有损' if lossy else '无损'
                if fmt=='png' and managed:
                    print(f'PNG 无损 · 级别 9 · {parallel} 线程 · 保护 {len(bases)} 张基准图',flush=True)
                else:
                    print(f'图片 {mode} · 级别 {webp_method} · 质量 {webp_quality} · {parallel} 线程 · 保护 {len(bases)} 张基准图',flush=True)
                def convert(group):
                    p=group[0]
                    if managed:
                        data,kind=independent_bytes(p,web,imagekey,fmt,webp_method,webp_quality,compensate)
                    else:
                        kind='webp'
                        data=webp_bytes(p,web,imagekey,webp==2,webp_method,webp_quality)
                    if data is None:return None
                    for path in group:
                        q=stage/path.relative_to(root)
                        with q.open('xb') as f:f.write(data)
                        if q.read_bytes()!=data:raise ValueError('图像写入校验失败')
                    return kind,p.stat().st_size-len(data)
                with nullcontext(pool) if parallel==workers else ThreadPoolExecutor(parallel) as encoders:
                    checked=0
                    for group,gain in _webp_jobs(encoders,convert,groups,parallel):
                        if gain is None:
                            if not compare:
                                for path in group:start_copy(path)
                        else:
                            for path in group:alternate[path]=gain
                        checked+=len(group)
                        if checked%100<len(group):print('图片检查',checked,'/',len(pending),flush=True)
                if compare:
                    members,compact=_select_images(root,web,mv16,members,choices,alternate,
                                                  webp_method,webp_quality,cache)
                    for m in members:
                        p=web/m['name'];ref=web/m['base']
                        if alternate.pop(ref,None):(output/m['base']).unlink()
                        alternate.pop(p,None);choices[p].replace(output/m['name']);replaced.add(p)
                    shutil.rmtree(cache)
                for path,(kind,amount) in alternate.items():
                    replaced.add(path);name=path.relative_to(web).as_posix()
                    if kind=='png':png_names.append(name);png_saved+=amount
                    else:webp_names.append(name);converted+=1;saved+=amount
                webp_names.sort();png_names.sort()
                print('独立图片 %s · WebP %d 张 · PNG %d 张 · 减少 %.2f MiB'%(mode,converted,len(png_names),(saved+png_saved)/1048576),flush=True)
            if not standalone:
                exact=sum('exactFile' in m for m in members)
                atlases=sum('atlas' in m for m in members)
                print('DiffCut · 兼容差分 %d 张 · 重复复用 %d 张 · 图集 %d 张'%
                      (len(members)-exact-atlases,exact,atlases),flush=True)
            tracks=audio_saved=0
            if audio in OPUS_RATES and not opus_runtime(root,key):
                print('未验证此运行库的 Opus 播放能力，保留原音频。',flush=True)
            elif audio:tracks,audio_saved=audio_pass(files,root,web,stage,replaced,audio,workers)
            video_meta=None
            if movies:
                import video_compression
                video_meta=video_compression.compress(sorted(movies),root,stage,replaced,video,audio_encoder(),workers,video_preset,video_crf)
            if not video_meta and not members and not key and not converted and not png_names and not tracks:raise ValueError('没有可节省空间的资源，未生成副本')
            print('复制基准图、保留的音频、数据库、程序和存档',flush=True)
            remaining = (p for p in files if p not in replaced and p not in excluded and p not in copying)
            for _ in pipeline.ordered_map(pool, copy, remaining, 2 * workers):
                pass
            for job in copy_jobs:
                job.result()
        if key:
            (stage/nw_runtime.MARKER).write_text(key,encoding='ascii')
            (stage/nw_runtime.RECEIPT).write_text(json.dumps(receipt,ensure_ascii=False,indent=2),encoding='utf8')
            print('公共 NW.js：游戏目录减少 %.2f MiB，公共库新增 %.2f MiB'%(sum(p.stat().st_size for p in excluded)/1048576,added/1048576),flush=True)
        scripts=[]
        audio_meta=None
        if tracks:
            audio_meta=dict(version=1,count=tracks,saved=audio_saved)
            if audio in OPUS_RATES:
                audio_meta.update(codec='opus',mono_kbps=audio//2,stereo_kbps=audio)
            else:
                audio_meta.update(codec='vorbis',quality=audio)
        webp_meta=dict(version=1,lossy=webp==2,method=webp_method,quality=webp_quality,count=converted,saved=saved,files=webp_names) if converted else None
        png_meta=dict(version=1,codec='PNG',lossy=fmt=='png-lossy',method=9,quality=webp_quality,
                      count=len(png_names),saved=png_saved,files=png_names) if png_names else None
        for filename,meta in [('cgt-image.json',png_meta),('cgt-audio.json',audio_meta),('cgt-video.json',video_meta),('cgt-webp.json',webp_meta)]:
            if meta:(output/'js'/filename).write_text(json.dumps(meta,ensure_ascii=False,separators=(',',':')),encoding='utf8')
        atlas_lossy=[m for m in members if m.get('atlas',{}).get('format','').endswith('-lossy')]
        notice=webp_meta or png_meta
        if atlas_lossy and notice is None:
            notice=dict(codec='PNG' if fmt=='png-lossy' else 'WebP',lossy=True,method=webp_method,
                        quality=webp_quality,count=len(atlas_lossy),saved=sum((web/m['name']).stat().st_size-(output/m['name']).stat().st_size for m in atlas_lossy))
        write_notices(stage,engine,notice,audio_meta,video=video_meta)
        requires_webp=_webp_atlas(members)
        if members:
            guarded=engine=='MV' and guard_empty_slot(output)
            target=output/'js';_embed_loader(target,requires_webp)
            if compact:
                (target/'cgt-png'/PNG_IA32).unlink(missing_ok=True)
                if not requires_webp:(target/PNG_ADDON).unlink(missing_ok=True)
            index=dict(version=2,files=members)
            count=sum('atlas' in m for m in members)
            if count:
                canvas_codec.configure(stage,index)
                print('已生成差分图集',count,flush=True)
            if guarded:index['slot_guard']=hashlib.sha256((output/'js/plugins/BB_CustomSaveWindow.js').read_bytes()).hexdigest()
            (target/'cgt-index.json').write_text(json.dumps(index,ensure_ascii=False,separators=(',',':')),encoding='utf8')
            scripts.append(DELTA_TAG)
        elif mv16 and converted:
            shutil.copyfile(HERE/'delta-bridge.js',output/'js'/'cgt-delta.js')
            scripts.append(DELTA_TAG)
        # Attach only to opted-in copies, including shared-only games with no deltas.
        if any((stage/name).is_file() for name in ('lastLoadedTrsFile','diffcut-translation.json','ManualTransFile.json')):
            with (output/'js'/translation.SCRIPT).open('xb') as stream:
                stream.write(translation.BRIDGE.read_bytes())
            scripts.append(translation.TAG)
            print('副本已启用「加载翻译」，启动时读取游戏目录中的 JSON',flush=True)
        if scripts:
            (output/'index.html').write_bytes(html[:body.end()]+b'\n'+b'\n'.join(scripts)+b'\n'+html[body.end():])
        total=sum(p.stat().st_size for p in files);after=sum(p.stat().st_size for p in stage.rglob('*') if p.is_file())
        # The launcher supplies its own copy. Avoid embedding a duplicate if
        # it would erase the net disk savings of a small compressed game.
        small=output/'js'/'cgt-png'/PNG_IA32
        if members and after>=total and small.is_file():
            after-=small.stat().st_size;small.unlink()
        native=output/'js'/PNG_ADDON
        if members and not requires_webp and after>=total and native.is_file():
            after-=native.stat().st_size;native.unlink()
        if after>=total:raise ValueError('计入运行组件后无净收益，未生成副本')
        if os.path.lexists(dest):raise FileExistsError(dest)
        stage.rename(dest)
        status=('已新建公共库' if added else '已复用公共库') if key else '未共享：'+reason
        print('差分图片 %d 张，游戏目录减少 %.2f MiB (%.2f%%)；%s'%(len(members),(total-after)/1048576,100*(1-after/total),status),flush=True)
        if key:print('扣除公共库新增空间后净节省 %.2f MiB'%round((total-after-added)/1048576,2),flush=True)
        return dict(ok=True,engine=engine,dest=str(dest),deltas=len(members),png=len(png_names),png_saved=png_saved,image_format=fmt if managed else None,webp=converted,webp_saved=saved,audio=tracks,audio_saved=audio_saved,video=(video_meta or {}).get("count",0),video_saved=(video_meta or {}).get("saved",0),before=total,after=after,runtime=key,added=added)
    finally:
        if stage.exists():shutil.rmtree(stage)

# Export works exclusively on a private, unpublished copy. Never restore in place.
def _metadata(path,limit=32<<20):
    if not path.exists():return None
    obj=json.loads(translation.read(path,limit).decode('utf-8-sig'))
    if not isinstance(obj,dict):raise ValueError('清单格式错误：'+path.name)
    return obj


def _asset(web,name):
    # Resolve only canonical forward-slash image names from the copied tree.
    if not isinstance(name,str) or not name.startswith('img/') or re.search(r'[\\:\x00-\x1f<>"|?*]',name):
        raise ValueError('图像路径无效')
    for part in name.split('/'):
        reserved=os.path.isreserved(part) if hasattr(os.path,'isreserved') else Path(part).is_reserved()
        if not part or part.endswith(('.', ' ')) or part.lower()=='save' or reserved:
            raise ValueError('禁止的图像路径：'+name)
    p=web/name
    if p.suffix.lower() not in ('.png','.png_','.rpgmvp') or web/'img' not in p.parents:
        raise ValueError('非图像路径：'+name)
    return p


def _png_prefix(key):
    if not key:raise ValueError('无法按游戏配置恢复标准图片封装')
    return MV_HEADER+bytes(a^b for a,b in zip(PNG_START,key))


def _png_bytes(im,prefix=b'',colors=b'',level=3):
    if prefix and (len(prefix)!=32 or not prefix.startswith(MV_HEADER)):raise ValueError('图片封装无效')
    pos=0
    while pos<len(colors):
        end=pos+12+int.from_bytes(colors[pos:pos+4],'big')
        if (end>len(colors) or colors[pos+4:pos+8] not in (b'iCCP',b'gAMA',b'cHRM',b'sRGB',b'cICP')
                or zlib.crc32(colors[pos+4:end-4])!=int.from_bytes(colors[end-4:end],'big')):
            raise ValueError('PNG 色彩信息损坏')
        pos=end
    buf=io.BytesIO();im.save(buf,format='PNG',compress_level=level,icc_profile=None if colors else im.info.get('icc_profile'))
    data=buf.getvalue()
    if colors:data=data[:33]+colors+data[33:]
    if prefix:data=prefix+data[16:]
    return data


def _save_png(path,im,prefix=b'',colors=b''):
    data=_png_bytes(im,prefix,colors)
    path.write_bytes(data)
    check=rgba(path)
    if check.size!=im.size or check.tobytes()!=im.tobytes() or check.info['cgt_prefix']!=prefix.hex():
        raise ValueError('还原像素校验失败：'+path.name)


def _image_plan(web,index,meta,key):
    jobs={};bases=set();suffix=''
    if index is not None:
        if index.get('version') not in (1,2) or not isinstance(index.get('files'),list):raise ValueError('不支持的差分索引')
        suffix='.cgtd' if index['version']==1 else ''
        for row in index['files']:
            target=_asset(web,row['name']);base=_asset(web,row['base']);codec._size(row['width'],row['height'])
            payload=Path(str(target)+suffix)
            if target in jobs or not payload.is_file() or not base.is_file() or (suffix and target.exists()):
                raise ValueError('差分文件缺失或冲突：'+row['name'])
            jobs[target]=(base,payload,row);bases.add(base)
        if bases.intersection(jobs):raise ValueError('不允许链式差分')
    names=meta.get('files') if meta else None
    if names is not None and not isinstance(names,list):raise ValueError('WebP 文件列表无效')
    expected={_asset(web,n) for n in names} if names is not None else None
    found=set();seen=set()
    for p in (web/'img').rglob('*'):
        if not p.is_file() or 'save' in (s.lower() for s in p.relative_to(web).parts[:-1]):continue
        if p.suffix.lower() not in ('.png','.png_','.rpgmvp','.cgtd'):continue
        with p.open('rb') as stream:head=stream.read(48)
        if p in jobs and 'atlas' in jobs[p][2]:
            webp_atlas=jobs[p][2]['atlas'].get('format','png').startswith('webp')
            valid=head.startswith(b'RIFF') and head[8:12]==b'WEBP' if webp_atlas else head.startswith(PNG_START)
            if suffix or p.suffix.lower()!='.png' or not valid:raise ValueError('图集文件不匹配')
            seen.add(p);continue
        if head.startswith(b'CGTDELTA'):
            seen.add(p);continue
        if not meta or (expected is not None and p not in expected):continue
        wrapped=head.startswith(MV_HEADER)
        if wrapped:
            if not key:continue
            head=bytes(a^b for a,b in zip(head[16:32],key))+head[32:]
        if head[:4]==b'RIFF' and head[8:12]==b'WEBP':
            if p in bases or p in jobs:raise ValueError('WebP 与差分路径冲突')
            found.add(p)
    if seen!={v[1] for v in jobs.values()}:raise ValueError('差分索引与文件不符，已停止导出')
    if meta and (len(found)!=meta['count'] or (expected is not None and expected!=found)):
        raise ValueError('WebP 文件与记录不符，无法确认哪些是原始资源')
    return jobs,found


def _validate_or_expand(web,jobs,webps,key,full):
    def expand(target):
        if target in jobs:
            base,payload,row=jobs[target];w,h=row['width'],row['height']
            im=rgba(base)
            if im.size!=(w,h):raise ValueError('基准图尺寸不符')
            if 'atlas' in row:
                if canvas_codec.digest(translation.read(base,80<<20))!=row['atlas']['baseFile']:
                    raise ValueError('图集基准文件不匹配')
                raw=canvas_codec.restore(im.tobytes(),translation.read(payload,80<<20),w,h,row['atlas'])
            else:
                raw=codec.decode(im.tobytes(),translation.read(payload,codec._HEADER.size+codec._MAX_COMPRESSED),w,h)
            prefix=bytes.fromhex(row['prefix']) if 'prefix' in row else (_png_prefix(key) if target.suffix.lower()!='.png' else b'')
            if not full:return
            _save_png(target,Image.frombytes('RGBA',(w,h),raw),prefix,base64.b64decode(row.get('color',''),validate=True))
            if target!=payload:payload.unlink()
        else:
            data=translation.read(target,80<<20);prefix=b''
            if data.startswith(MV_HEADER):
                prefix=_png_prefix(key);data=bytes(a^b for a,b in zip(data[16:32],key))+data[32:]
            with Image.open(io.BytesIO(data)) as im:
                if im.format!='WEBP' or im.is_animated:raise ValueError('不是静态 WebP')
                codec._size(*im.size);im.load()
                if full:_save_png(target,im.convert('RGBA'),prefix)
    with ThreadPoolExecutor(4) as pool:
        for i,_ in enumerate(pool.map(expand,[*jobs,*webps]),1):
            if i%100==0:print('已展开图片' if full else '已核验图片',i,'/',len(jobs)+len(webps),flush=True)


def _remove_loader(web,index):
    js=web/'js';page=web/'index.html';html=translation.read(page,4<<20)
    tags=[]
    loose_loader=index is None and (js/'cgt-webp.json').is_file() and (js/'cgt-delta.js').is_file() and DELTA_TAG in html
    if index is not None or loose_loader:tags.append(DELTA_TAG)
    for script in (translation.SCRIPT,translation.LEGACY):
        tag=f'<script src="js/{script}"></script>'.encode('ascii')
        if tag in html and (js/script).is_file():
            tags.append(tag);(js/script).unlink()
    if tags:
        for tag in tags:
            if html.count(tag)!=1:raise ValueError('网页入口脚本发生变化，已停止还原')
        block=b'\n'+b'\n'.join(tags)+b'\n'
        if block in html:html=html.replace(block,b'',1)
        else:
            for tag in tags:html=html.replace(tag,b'',1)
        if b'cgt-delta.js' in html:raise ValueError('网页仍引用差分加载器')
        page.write_bytes(html)
    if index is not None:
        if index.get('slot_guard'):
            plugin=js/'plugins/BB_CustomSaveWindow.js';data=plugin.read_bytes()
            if hashlib.sha256(data).hexdigest()!=index['slot_guard']:raise ValueError('存档插件已修改，无法撤销兼容处理')
            plugin.write_bytes(data.replace(b'if(info && index == 0 && SceneManager._scene.constructor === Scene_Save){',b'if(index == 0 && SceneManager._scene.constructor === Scene_Save){',1))
        (js/'cgt-index.json').unlink();(js/'cgt-delta.js').unlink()
        shutil.rmtree(js/'cgt-png');(js/PNG_ADDON).unlink(missing_ok=True)
    if loose_loader:(js/'cgt-delta.js').unlink()
    for name in ('cgt-webp.json','cgt-image.json','cgt-audio.json','cgt-video.json'):(js/name).unlink(missing_ok=True)


def _switch_loader(stage,web,external,index):
    js=web/'js';loader=js/'cgt-delta.js';png=js/'cgt-png';flag=stage/EXTERNAL_MARKER
    page=web/'index.html';html=translation.read(page,4<<20)
    if flag.exists():
        if (translation.read(flag,64)!=EXTERNAL_VALUE or index is None or loader.exists() or png.exists() or (js/PNG_ADDON).exists()
                or html.count(EXTERNAL_TAG)!=1 or DELTA_TAG in html):
            raise ValueError('DCTool 版的标记、差分索引或加载入口不完整')
        if external:return
        _embed_loader(js,_webp_atlas(index['files']))
        page.write_bytes(html.replace(EXTERNAL_TAG,DELTA_TAG));flag.unlink()
    elif external:
        if index is None:raise ValueError('没有图片差分，请直接导出独立运行版')
        if html.count(DELTA_TAG)!=1 or EXTERNAL_TAG in html:raise ValueError('差分加载入口不符合预期')
        if not loader.is_file() or not (png/'png.js').is_file():raise ValueError('差分加载组件不完整')
        loader.unlink();shutil.rmtree(png);(js/PNG_ADDON).unlink(missing_ok=True)
        page.write_bytes(html.replace(DELTA_TAG,EXTERNAL_TAG));flag.write_bytes(EXTERNAL_VALUE)


# Only run on the launcher's unpublished import copy.
def import_loader(root,engine):
    stage=Path(root)
    if engine not in ('MV','MZ') or (stage/EXTERNAL_MARKER).exists():
        return dict(ok=True,shared=False)
    core='rpg_core.js' if engine=='MV' else 'rmmz_core.js'
    web=stage/'www' if (stage/'www/js'/core).is_file() else stage
    js=web/'js'
    try:
        translation.checked(js/core)
        translation.checked(HERE/'cgt-png/png.js')
        def fingerprint(path):
            data = translation.read(path, 2 << 20)
            if path.suffix in ('.js', '.txt') or path.name == 'LICENSE':
                data = data.replace(b'\r\n', b'\n')
            return hashlib.sha256(data).hexdigest()
        bundled=fingerprint(HERE/'delta-bridge.js')
        if bundled!=BRIDGE_ID:
            raise ValueError('本机加载器版本未经核验')
        if fingerprint(js/'cgt-delta.js') not in PREVIOUS_BRIDGES|{bundled}:
            raise ValueError('未知差分脚本')
        png=js/'cgt-png'
        license_name='libdeflate-LICENSE.txt'
        expected={p.name for p in (HERE/'cgt-png').iterdir() if p.is_file() and p.name not in (PNG_ADDON,PNG_IA32,license_name)}
        actual={p.name for p in png.iterdir()}
        for support in WEBP_SUPPORT:
            if support in actual:
                if fingerprint(png/support)!=fingerprint(HERE/support):raise ValueError('WebP 组件校验失败')
                actual.remove(support)
        if not expected.issubset(actual) or actual-expected-{PNG_ADDON,PNG_IA32,license_name}:
            raise ValueError('PNG 库缺失或含附加文件')
        if PNG_IA32 in actual and fingerprint(png/PNG_IA32)!=fingerprint(HERE/'cgt-png'/PNG_IA32):
            raise ValueError('未知 32 位 PNG 原生组件')
        for name in expected:
            current=fingerprint(png/name)
            if name=='parser-sync.js' and current==MTOOL_PARSER_ID:continue
            if current!=fingerprint(HERE/'cgt-png'/name):
                raise ValueError('PNG 库校验失败 '+name)
        if license_name in actual and fingerprint(png/license_name)!='4ad69099cb4374836fd27583d9991e2838cd86b6e4666ab26b2d32582c91e73a':
            raise ValueError('未知许可文件')
        native=HERE/'cgt-png'/PNG_ADDON
        if not native.is_file():
            native=HERE/PNG_ADDON
        known_native={'b7bc6cad9b9617edf273eeb3b4ce25229e8284482a22125072c414572eef4a45','d4ed72ad39a595c6168c9dffa15f3677225a4edc1f0b349b589b24af693953bb'}
        if native.is_file():
            known_native.add(fingerprint(native))
        for addon in (js/PNG_ADDON,png/PNG_ADDON):
            if addon.exists() and fingerprint(addon) not in known_native:
                raise ValueError('未知 PNG 原生组件')
        page=translation.read(web/'index.html',4<<20)
        if page.count(b'cgt-delta.js')!=1 or b'cgt-png' in page or b'diffcut-external-v1' in page:
            raise ValueError('存在其他加载入口')
        if page.count(DELTA_TAG)!=1 or EXTERNAL_TAG in page:
            raise ValueError('差分入口不匹配')
        index=_metadata(js/'cgt-index.json',128<<20)
        if not index or not index.get('files'):
            raise ValueError('缺少差分记录')
        key=image_key(web)
        jobs,webps=_image_plan(web,index,_metadata(js/'cgt-webp.json'),key)
        _validate_or_expand(web,jobs,webps,key,False)
    except (OSError,ValueError,KeyError,TypeError,AttributeError,OverflowError,zlib.error,Image.DecompressionBombError) as exc:
        print('保留独立版组件：'+str(exc),flush=True)
        return dict(ok=True,shared=False)
    _drop_host_profile(js)
    _switch_loader(stage,web,True,index)
    print('已核验 %d 张差分，使用工具公共解码组件'%len(jobs),flush=True)
    return dict(ok=True,shared=True)


def import_delta(root,engine,entry):
    import nw_runtime as nw
    stage=Path(root).resolve(strict=True)
    work=stage.parent
    if (stage.name!='out' or not re.fullmatch(r'\.dt-[0-9a-f]{16}',work.name)
            or work!=Path(os.environ['DIFFCUT_STAGE']).resolve(strict=True)
            or engine not in ('MV','MZ')):
        raise ValueError('Invalid import staging directory')
    nw.directory(stage)
    if (stage/nw.MARKER).exists() or (stage/nw.RECEIPT).exists():
        print('检测到现有运行库记录，保留原组件',flush=True)
        return dict(ok=True,shared=False)
    if (stage/EXTERNAL_MARKER).exists():
        core='rpg_core.js' if engine=='MV' else 'rmmz_core.js'
        web=stage/'www' if (stage/'www/js'/core).is_file() else stage
        _switch_loader(stage,web,True,_metadata(web/'js/cgt-index.json',128<<20))
    elif not import_loader(stage,engine)['shared']:
        return dict(ok=True,shared=False)
    try:
        receipt,components,added=nw.prepare(stage,engine,entry,list(walk(stage,stage/'img',[])))
    except (OSError,ValueError,KeyError,TypeError) as exc:
        print('保留游戏内 NW.js：'+str(exc),flush=True)
        return dict(ok=True,shared=False)
    key=receipt['key']
    (stage/nw.RECEIPT).write_text(json.dumps(receipt,ensure_ascii=False,indent=2),encoding='utf8')
    (stage/nw.MARKER).write_text(key,encoding='ascii')
    nw.manage(stage,key)
    removed=sum(path.stat().st_size for path in components)
    for path in components:
        path.unlink()
    print('已分离 NW.js %d 字节，公共库新增 %d 字节'%(removed,added),flush=True)
    return dict(ok=True,shared=True,key=key,removed=removed,added=added)


HOST_PROFILE='cgt-mtool-host.json'
BRIDGE_ID='28dc8e9bda740e674ac68f7f1195fa44fbe1dd58856f822d9594b7ed279d4b29'
MTOOL_BRIDGE_ID='21ec49bbcca81222b0e05d3b19a57f8b160abdd98696cf387d8825a973ecb2be'
MTOOL_PARSER_ID='b4aec6605c1a91ef5ecf87566047197eeff930c9fc38948f5f7e6dbc52649d11'
LEGACY_PARSER_ID='266c9fb230b90075022b3f54f5710a9cacb71ca565f83fce66e7cbd1b7e9b507'
PREVIOUS_BRIDGES={
    'e38561f1b794e5218808420925553bd23a18091306aa50c9de7fa2b02329e2b8', 'e95885a75a76708e004989aa0d74eac3ed2c480b794b75ed84821a14bc16e272',
    '888fcafd4f81b70ea0aa9c970ab2ccd059380b8315451e8bad50f3766b23295d',
    MTOOL_BRIDGE_ID,
    '85f939e92bc2fe7bfa499c5e0078230240e124b1830ae1c24c13020f6aa6aa14',
    '50a59f2cab8d71aa083ff1cf41574704cc3637bc1b320b3f371de16f0ead588f',
    'f4a3f672bfb1ef6f5be8513be4283b4b72848131b7ad5a7c33cae5fbec2680e8',
    'a20eb5dd08973e4b0233d3a1d56999bcb85597ac031e33d318f1e99a6db9f5af',
    '5d549a1d195949ff60a84a8e3c1c381243fded921539f04ab41b8a8d6e3f8359',
    '5154fa2a4ce2fd66fd29b4d6d71b12a934772041244c3cc6a527d608dfcb23bd',
    '40afc301f9679ac3b7a9f80cd4edb336bd9277a5f1e8df31faba6a4c4f55ee11',
    'bb5e11b21f6099bdda5a3d34aad2e7cbea871dc91776bbd4925897a19bc29979',
}

def _host_options(options):
    if not isinstance(options,dict) or options.keys()-{'workers','direct','compensate','reuse'}:
        raise ValueError('无效的 MTool 启动选项')
    cfg=dict(tool='Diffcut Tool',schema=1,workers=2,direct=True,compensate=False)
    cfg.update(options)
    if (type(cfg['workers']) is not int or not 0<=cfg['workers']<=4 or
            type(cfg.get('reuse',True)) is not bool or type(cfg['direct']) is not bool or type(cfg['compensate']) is not bool):
        raise ValueError('无效的 MTool 图片设置')
    return cfg

def _drop_host_profile(js):
    profile=js/HOST_PROFILE
    if profile.exists():
        old=_metadata(profile,512)
        if old.get('tool')!='Diffcut Tool' or old.get('schema')!=1:
            raise ValueError('存在同名文件，未覆盖 '+HOST_PROFILE)
        profile.unlink()

def _prepare_mtool(stage,web,entry,video,options,index,loader):
    # Called only on an unpublished copy, after restoring the game's own runtime.
    import video_compression as media
    cfg=_host_options(options)
    if any(not (stage/n).is_file() for n in ('nw.dll','ffmpeg.dll','package.json',entry)):
        raise ValueError('缺少 NW.js 或游戏入口，无法从 MTool 独立启动')
    manifest=_metadata(stage/'package.json',4<<20)
    main=manifest.get('main','')
    expected=(web/'index.html').relative_to(stage).as_posix()
    if not isinstance(main,str) or main.partition('?')[0].partition('#')[0].removeprefix('./')!=expected:
        raise ValueError('NW.js 网页入口不匹配，无法保证 MTool 加载差分脚本')
    if video:
        codec=video.get('codec')
        version=media.runtime_support(stage,codec)
        if not version:
            raise ValueError('当前 NW.js 未通过 '+str(codec)+' 播放验证，请恢复转码时的运行库后重试')
        print('MTool · NW.js '+version+' 已验证 '+codec+' 播放能力',flush=True)
    js=web/'js'
    if loader:
        page=translation.read(web/'index.html',4<<20)
        if page.count(DELTA_TAG)!=1 or EXTERNAL_TAG in page:
            raise ValueError('MTool 需要唯一的内置差分入口')
        target=js/'cgt-delta.js'
        def bridge_id(p):
            return hashlib.sha256(translation.read(p,256<<10).replace(b'\r\n',b'\n')).hexdigest()
        if bridge_id(HERE/'delta-bridge.js')!=BRIDGE_ID or bridge_id(target) not in PREVIOUS_BRIDGES|{BRIDGE_ID}:
            raise ValueError('未知差分脚本，未覆盖，请检查加载器版本')
        # Export-only NodeWeb variant. Keep the launcher's pinned desktop bridge intact.
        mobile=HERE/'mtool-nodeweb'
        if bridge_id(mobile/'delta-bridge.js')!=MTOOL_BRIDGE_ID:
            raise ValueError('MTool NodeWeb 加载组件不匹配')
        shutil.copyfile(mobile/'delta-bridge.js',target)
        if index:
            # Refresh only a known pngjs parser in the unpublished export copy.
            parser=js/'cgt-png/parser-sync.js'
            public_parser=mobile/'parser-sync.js'
            if bridge_id(public_parser)!=MTOOL_PARSER_ID or bridge_id(parser) not in {LEGACY_PARSER_ID,MTOOL_PARSER_ID}:
                raise ValueError('MTool PNG 解析组件版本不匹配，未覆盖')
            shutil.copyfile(public_parser,parser)
            # The DCTool launcher normally supplies its own current native addon.
            # Ship it beside the decoder for external starts (JS PNG is still a fallback).
            native=HERE/'cgt-png'/PNG_ADDON
            if not native.is_file():native=HERE/PNG_ADDON
            if native.is_file():shutil.copyfile(native,js/PNG_ADDON)
            ia32=HERE/'cgt-png'/PNG_IA32
            if ia32.is_file():shutil.copyfile(ia32,js/'cgt-png'/PNG_IA32)
            if _webp_atlas(index['files']):
                if not native.is_file():raise ValueError('缺少图集解码组件')
                for name in WEBP_SUPPORT:shutil.copyfile(HERE/name,js/'cgt-png'/name)
        with (js/HOST_PROFILE).open('x',encoding='ascii') as f:json.dump(cfg,f)
    print('MTool · 请在主页选择导出目录中的 '+entry,flush=True)


def _export_rpg(stage,engine,full,entry,external=False,mtool=None):
    import nw_runtime as nw
    core='rpg_core.js' if engine=='MV' else 'rmmz_core.js'
    web=stage/'www' if (stage/'www/js'/core).is_file() else stage
    js=web/'js';marker=stage/nw.MARKER;receipt=stage/nw.RECEIPT
    if not (js/core).is_file():raise ValueError('未找到游戏引擎入口')
    shared=marker.is_file()
    if shared:
        key=translation.read(marker,80).decode('ascii').strip()
        if not receipt.exists() and key in nw.CATALOG:
            # Older official builds did not store the original EXE name.
            nw.manage(stage,key)
            rows=[dict(original='Game.exe' if n=='nw.exe' else n,library=n,sha256=h) for n,h in nw.CATALOG[key]['files'].items()]
            nw.restore(stage,dict(key=key,entry='Game.exe',files=rows))
        else:nw.manage(stage,key,rollback=True)
        entry=translation.read(stage/'.diffcut-entry',1024).decode('utf-8-sig').strip()
    if not nw.valid_exe(entry) or not (stage/entry).is_file():raise ValueError('未找到独立游戏主程序')
    index=_metadata(js/'cgt-index.json',128<<20);meta=_metadata(js/'cgt-webp.json');audio=_metadata(js/'cgt-audio.json')
    _switch_loader(stage,web,external,index)
    loader=(js/'cgt-delta.js').is_file()
    loose_loader=(engine=='MV' and index is None and meta is not None and loader
                  and translation.read(web/'index.html',4<<20).count(DELTA_TAG)==1)
    if not external and (((index is not None or loose_loader)!=loader)
                         or (index is not None and not (js/'cgt-png/png.js').is_file())):
        raise ValueError('差分加载组件不完整')
    video=_metadata(js/'cgt-video.json')
    for m in (meta,audio,video):
        if m is not None and (m.get('version')!=1 or type(m.get('count')) is not int or m['count']<=0):raise ValueError('压缩参数损坏')
    if meta and type(meta.get('lossy')) is not bool:raise ValueError('缺少 WebP 模式')
    png_meta=_metadata(js/'cgt-image.json')
    if png_meta and (png_meta.get('version')!=1 or png_meta.get('codec')!='PNG' or
                     len(png_meta.get('files',[]))!=png_meta.get('count')):
        raise ValueError('PNG 清单无效')
    processed=shared or receipt.exists() or index is not None or meta or audio or video or png_meta
    if processed:write_notices(stage,engine,meta or png_meta,audio,not full,external,video)
    if index is not None and (EXTERNAL_TAG if external else DELTA_TAG) not in translation.read(web/'index.html',4<<20):raise ValueError('网页缺少差分入口')
    if index is not None or meta or full:
        key=image_key(web);jobs,webps=_image_plan(web,index,meta,key)
        _validate_or_expand(web,jobs,webps,key,full)
    if full or external or mtool is not None:_drop_host_profile(js)
    if mtool is not None:_prepare_mtool(stage,web,entry,video,mtool,index,loader)
    if full:
        if index and 'canvasPackage' in index:
            canvas_codec.rollback(stage,index)
        _remove_loader(web,index)
        if (stage/HELP_FILE).is_file() and REPO.encode() in translation.read(stage/HELP_FILE,65536):(stage/HELP_FILE).unlink()
    if shared or receipt.exists():receipt.unlink(missing_ok=True)
    (stage/'.diffcut-entry').unlink(missing_ok=True)
    return entry


def export_game(root,engine,dest,mode,entry,include_saves=False,library=None,mtool_options=None):
    import nw_runtime as nw
    if mode not in ('copy','keep','full','dctool','mtool') or type(include_saves) is not bool:raise ValueError('导出选项无效')
    rpg=engine in ('MV','MZ')
    rgss=engine in ('XP','VX','VX Ace') and (Path(root)/'.diffcut-rgss/index.json').is_file()
    if not rpg and mode!='copy' and not (rgss and mode=='full'):raise ValueError('仅 MV/MZ 支持还原')
    root=Path(root);nw.directory(root);root=root.resolve(strict=True)
    dest=Path(dest);nw.directory(dest.parent)
    if os.path.lexists(dest):raise FileExistsError('目标已存在，未覆盖：'+str(dest))
    dest=dest.resolve();blocked=[root,nw.CACHE.resolve(),HERE.parent]
    if library:blocked.append(Path(library).resolve(strict=True))
    if any(x==dest or x in dest.parents for x in blocked):raise ValueError('请选择游戏库和工具目录之外的位置')
    if mode=='copy' and (root/nw.MARKER).exists():raise ValueError('共享副本必须先合回运行库')
    if mode=='copy' and (not nw.valid_exe(entry) or not (root/entry).is_file()):raise ValueError('无效的游戏主程序')
    with tempfile.TemporaryDirectory(prefix='.diffcut-export-',dir=dest.parent) as temp:
        stage=Path(temp)/'game';stage.mkdir();files=[]
        pooled=engine=='Godot' and os.path.lexists(root/'.diffcut-godot-runtime')
        if pooled:
            import godot_shared as shared
            shared.materialize(root,stage)
            transient={n.lower() for n in (*shared.FILES,shared.MARKER)}
        def collect(folder):
            for p in folder.iterdir():
                rel=p.relative_to(root);parts=tuple(x.lower() for x in rel.parts)
                if pooled and len(parts)==1 and parts[0] in transient:continue
                if parts[0] in ('.delta-user','.rvf-user','.diffcut-translation-backup'):continue
                if rpg and not include_saves and (parts[:1]==('save',) or parts[:2]==('www','save')):continue
                if nw.regular(p):files.append(p)
                else:(stage/rel).mkdir();collect(p)
        collect(root)
        def copy(p):
            target=stage/p.relative_to(root)
            with p.open('rb') as src,target.open('xb') as dst:shutil.copyfileobj(src,dst,1<<20)
            if target.stat().st_size!=p.stat().st_size:raise ValueError('复制不完整：'+p.name)
        print('导出游戏 · 复制 %d 个文件'%len(files),flush=True)
        with ThreadPoolExecutor(4) as pool:list(pool.map(copy,files))
        if pooled and (stage/'.diffcut-godot.json').is_file():
            receipt=stage/'.diffcut-godot.json';info=_metadata(receipt)
            info.pop('runtime_shared_bytes',None)
            info['runtime_bytes']=sum((stage/n).stat().st_size for n in shared.FILES)
            receipt.write_text(json.dumps(info,ensure_ascii=False),encoding='utf8')
        if rgss and mode=='full':
            import rgss as legacy
            legacy.expand(stage,[])
            shutil.rmtree(stage/legacy.MARKER)
        if rpg and mode!='copy':entry=_export_rpg(stage,engine,mode=='full',entry,mode=='dctool',
                ({} if mtool_options is None else mtool_options) if mode=='mtool' else None)
        if not (stage/entry).is_file():raise ValueError('导出入口缺失')
        if os.path.lexists(dest):raise FileExistsError(dest)
        stage.rename(dest)
    print('导出完成：'+str(dest/entry),flush=True)
    return dict(ok=True,entry=entry,mode=mode)


if __name__=='__main__':
    try:
        args=json.loads(sys.stdin.readline().lstrip('\ufeff'))
        operation=args.pop('action','build')
        if operation=='build':
            legacy=args.pop('rgssDelta',False)
            enabled=args.get('diffcut',legacy)
            if args.get('engine') in ('XP','VX Ace') and enabled is not True:
                print(json.dumps(dict(ok=True,skipped=True)))
                sys.exit(0)
        if operation=='import-delta':
            action=import_delta
        elif operation=='rgss-launch':
            from rgss import launch as action
        else:
            action=export_game if operation=='export' else build
        print(json.dumps(action(**args),ensure_ascii=False))
    except Exception as exc:
        print(json.dumps(dict(ok=False,error=str(exc)),ensure_ascii=False),file=sys.stderr);sys.exit(1)
