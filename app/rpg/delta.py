"""MV/MZ loose-file image deltas. Build in a unique sibling, never mutate input."""
from pathlib import Path
from concurrent.futures import ThreadPoolExecutor
import hashlib, io, json, os, re, shutil, stat, sys, uuid
import base64, subprocess, tempfile, zlib
from collections import Counter, OrderedDict
from threading import Lock
import numpy as np
from PIL import Image
import pixels, codec, translation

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

def rgba(path):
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
        result=im.convert('RGBA');pos=8;colors=[]
        while pos+12<=len(buf):
            n=int.from_bytes(buf[pos:pos+4],'big');tag=buf[pos+4:pos+8]
            if tag==b'IDAT':break
            if tag in (b'iCCP',b'gAMA',b'cHRM',b'sRGB',b'cICP'):colors.append(buf[pos:pos+12+n])
            pos+=12+n
        result.info['cgt_color']=b''.join(colors)
        result.info['cgt_prefix']=prefix
        return result

def feature(path):
    try:im=rgba(path)
    except (ValueError,OSError,Image.DecompressionBombError):return None
    sm=im.resize((9,8),Image.Resampling.LANCZOS)
    gray=np.asarray(Image.alpha_composite(Image.new('RGBA',(9,8),(127,127,127,255)),sm).convert('L'))
    dh=int.from_bytes(np.packbits(gray[:,1:]>gray[:,:-1]).tobytes(),'big')
    w,h=im.size
    sample=np.asarray(im).view('<u4')[::max(1,h//48),::max(1,w//48),0].copy()
    return dict(width=w,height=h,dhash=dh,sample=sample)

def plan(paths,pool):
    index=pixels.CandidateIndex(6);refs={};pairs=[];skips=0
    for i,r in enumerate(pool.map(lambda p:feature(p),paths)):
        if not r:skips+=1;continue
        near=index.query(r,16)
        if near:
            distance,j=min((np.count_nonzero(r['sample']!=refs[j]),j) for j in near)
            if distance<=0.6*r['sample'].size:
                pairs.append((paths[i],paths[j]));continue
        refs[i]=r['sample'];index.add(i,r)
    print('候选配对',len(pairs),'保留特殊格式或超大图片',skips,flush=True)
    return pairs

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

def webp_bytes(p,web,key,lossy,method,quality):
    if lossy and p.relative_to(web/'img').parts[0].lower() not in LOSSY_FOLDERS:return None
    try:im=rgba(p)
    except (ValueError,OSError,Image.DecompressionBombError):return None
    if max(im.size)>16383:return None
    wrapper=bytes.fromhex(im.info['cgt_prefix'])
    if wrapper:
        if not key or wrapper!=MV_HEADER+bytes(a^b for a,b in zip(PNG_START,key)):return None
    elif p.suffix.lower()!='.png':return None
    # Preserve embedded profiles. Do not silently discard custom gamma/primaries.
    meta=im.info
    if (b'cICP' in meta['cgt_color'] or ('icc_profile' in meta and not meta['icc_profile'])
            or (not meta.get('icc_profile') and 'srgb' not in meta and
                (meta.get('gamma',0.45455)!=0.45455 or 'chromaticity' in meta))):return None
    stream=io.BytesIO()
    im.save(stream,format='WEBP',lossless=not lossy,quality=quality,method=method,
            exact=True,alpha_quality=100,icc_profile=meta.get('icc_profile',b''))
    data=stream.getvalue()
    if len(data)+(16 if wrapper else 0)>=p.stat().st_size:return None
    with Image.open(io.BytesIO(data)) as check:
        if check.format!='WEBP' or check.size!=im.size or check.info.get('icc_profile')!=meta.get('icc_profile'):return None
        decoded=check.convert('RGBA')
        if lossy:
            if decoded.getchannel('A').tobytes()!=im.getchannel('A').tobytes():return None
        elif decoded.tobytes()!=im.tobytes():return None
    if wrapper:data=MV_HEADER+bytes(a^b for a,b in zip(data[:16],key))+data[16:]
    return data

# Approximate source bitrate floors (mono, stereo), not constant output targets.
# The engine's native Ogg reader uses Vorbis comments and sample positions.
AUDIO_FLOORS={1:(64,88),2:(72,104),3:(80,120),4:(88,144),5:(96,176),6:(112,208),7:(128,248),8:(160,288),9:(192,352)}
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
    if quality is None:args+=['-f','null','-']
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
    if len(data)*8*rate<=samples*1000*AUDIO_FLOORS[quality][channels-1]:return None,'低码率'
    try:
        packed=ff_audio(exe,data,quality)
        if len(packed)*100>len(data)*95:return None,'收益不足'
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
        print('未找到 FFmpeg，音频保留原样。请将含 libvorbis 的 ffmpeg.exe 放入启动器 tools/ffmpeg 或加入 PATH。',flush=True)
        return 0,0
    key=image_key(web);tracks=[p for p in files if web/'audio' in p.parents and p.suffix.lower() in AUDIO_EXT
                               and 'save' not in (s.lower() for s in p.relative_to(web).parts[:-1])]
    mono,stereo=AUDIO_FLOORS[quality]
    print('音频 · Ogg Vorbis Q%d · %d 个候选 · 源码率门槛：单声道 >%d / 双声道 >%d kbps'%(quality,len(tracks),mono,stereo),flush=True)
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


def _embed_loader(js):
    # Install the optional native addon once, next to the bridge (see below).
    shutil.copytree(HERE/'cgt-png',js/'cgt-png',ignore=shutil.ignore_patterns(PNG_ADDON))
    shutil.copyfile(HERE/'delta-bridge.js',js/'cgt-delta.js')
    addon=HERE/'cgt-png'/PNG_ADDON
    if not addon.is_file():addon=HERE/PNG_ADDON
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


def write_notices(root,engine,webp,audio,help_needed=True,external=False):
    if help_needed:
        text=('Diffcut Tool · RPG Maker MV / MZ 游戏库与裁剪工具\n'+REPO+'\n\n'
              '本工具支持图片差分、WebP、音频压缩和共享 NW.js 运行库。\n'
              '请完整解压游戏，保留所有目录和隐藏文件。已导出并合回运行库的版本可从游戏主程序启动。\n'
              '没有主程序或提示缺少公共运行库？请联系提供者使用原游戏库的「导出游戏」，不要单独复制裁剪目录。\n'
              '仅下载工具不会补齐缺失的游戏资源或运行库。\n\n'+DISTRIBUTION+'\n')
        if external:
            text=('Diffcut Tool · RPG Maker MV / MZ 裁剪版（需要 DCTool 2.4.1 或更新版本）\n'+REPO+'\n\n'
                  '已包含游戏运行库 NW.js，未附带图片差分加载组件。请勿双击游戏 EXE。\n'
                  '完整解压并保留隐藏文件，把整个游戏文件夹放入 DCTool 游戏库，或拖入工具后选择「原样加入」。\n'
                  '请从游戏库启动。若要直接运行 EXE，请在工具中重新导出为「独立运行版」。\n\n'+DISTRIBUTION+'\n')
        path=root/HELP_FILE
        if path.exists() and REPO not in translation.read(path,65536).decode('utf-8-sig'):
            raise ValueError('已有同名说明文件，未覆盖：'+HELP_FILE)
        path.write_text(text,encoding='utf-8-sig',newline='\r\n')
    if not (audio or (webp and webp['lossy'])):return
    record={'tool':'Diffcut Tool','schema':1,'engine':engine,'notice':'有损处理不可逆，完全还原不能恢复原始画质或音质。请勿将有损压缩后的游戏进行分发。'}
    if webp and webp['lossy']:
        record['image']={'codec':'WebP','lossy':True,**{k:webp[k] for k in ('method','quality','count','saved')}}
    if audio:
        record['audio']={'codec':'Ogg Vorbis','mode':'VBR','quality':audio['quality'],'count':audio['count'],'saved':audio['saved']}
    path=root/PARAM_FILE
    if path.exists():
        old=json.loads(translation.read(path,1<<20).decode('utf-8-sig'))
        if old==record:return
        if not isinstance(old,dict) or old.get('tool')!='Diffcut Tool' or old.get('schema')!=1:raise ValueError('已有同名参数文件，未覆盖：'+PARAM_FILE)
        if all(old.get(k)==v for k,v in record.items()):return
        previous=old.pop('previous',[])
        record['previous']=[*previous,old]
    path.write_text(json.dumps(record,ensure_ascii=False,indent=2)+'\n',encoding='utf8')


def build(root,engine,dest,shared=False,exe=None,level=3,workers=8,webp=0,webp_method=4,webp_quality=90,audio=0):
    if type(audio) is not int or (audio!=0 and audio not in AUDIO_FLOORS):raise ValueError('无效的音频质量')
    if (type(webp) is not int or webp not in (0,1,2) or type(webp_method) is not int or not 0<=webp_method<=6
            or type(webp_quality) is not int or not 0<=webp_quality<=100):raise ValueError('无效的 WebP 参数')
    if webp:
        from PIL import features
        if not features.check('webp'):raise ValueError('当前 Python 缺少 WebP 编码器')
    if type(level) is not int or level not in (1,3,6,9) or type(workers) is not int or not 1<=workers<=16:
        raise ValueError('无效的图片差分参数')
    root=Path(root).resolve(strict=True);dest=Path(dest).resolve()
    if engine not in ('MV','MZ'):raise ValueError('仅支持 RPG Maker MV/MZ')
    if os.path.lexists(dest) or root in dest.parents:raise ValueError('请选择独立、未存在的输出目录')
    web=root/'www' if engine=='MV' else root
    js=web/'js';html=(web/'index.html').read_bytes();body=re.search(br'<body\b[^>]*>',html,re.I)
    if not body or not (js/('rpg_core.js' if engine=='MV' else 'rmmz_core.js')).is_file():raise ValueError('不支持的网页结构')
    if (root/EXTERNAL_MARKER).exists():raise ValueError('请选择未裁剪的原版游戏')
    if (root/'game.rvf').exists() or any((js/n).exists() for n in ['cgt-index.json','cgt-delta.js','cgt-png',PNG_ADDON,'cgt-webp.json','cgt-audio.json']):raise ValueError('请选择原版游戏')
    # Database may be in a plugin-specific format. Preserve it verbatim.
    directories=[];files=sorted(walk(root,web/'img',directories))
    paths=[p for p in files if (web/'img') in p.parents
           and not any(part.lower()=='save' for part in p.relative_to(web/'img').parts[:-1])
           and p.suffix.lower() in ('.rpgmvp','.png_','.png') and p.stat().st_size>620]
    paths.sort(key=lambda p:p.as_posix())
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
    if not paths and not key and not audio:raise ValueError('未找到可处理的 PNG 图片')
    print('正在分析图片',len(paths),flush=True)
    dest.parent.mkdir(parents=True,exist_ok=True);stage=dest.parent/('.delta-'+uuid.uuid4().hex);stage.mkdir()
    try:
        output=stage/web.relative_to(root);members=[];replaced=set()
        base_cache=OrderedDict(); cache_lock=Lock(); cache_bytes=0
        def reference(path):
            nonlocal cache_bytes
            with cache_lock:
                if path in base_cache:
                    base_cache.move_to_end(path);return base_cache[path]
            image=rgba(path);size=image.size;data=image.tobytes()
            with cache_lock:
                if path in base_cache:return base_cache[path]
                while base_cache and cache_bytes+len(data)>128*1024*1024:
                    cache_bytes-=len(base_cache.popitem(last=False)[1][1])
                base_cache[path]=(size,data);cache_bytes+=len(data)
            return size,data
        def encode(pair):
            p,base=pair;im=rgba(p);size,ref=reference(base);w,h=im.size
            if size!=im.size:raise ValueError('图片尺寸已变化')
            raw=im.tobytes();payload=pixels.encode(ref,raw,w,h,level)
            color=base64.b64encode(im.info['cgt_color']).decode('ascii')
            if len(payload)+len(color)+512>=p.stat().st_size:return None
            q=stage/p.relative_to(root);q.parent.mkdir(parents=True,exist_ok=True)
            with q.open('xb') as f:f.write(payload)
            if codec.decode(ref,q.read_bytes(),w,h)!=raw:raise ValueError('像素校验失败')
            return dict(name=p.relative_to(web).as_posix(),base=base.relative_to(web).as_posix(),width=w,height=h,color=color,prefix=im.info['cgt_prefix']),p
        def copy(p):
            q=stage/p.relative_to(root);q.parent.mkdir(parents=True,exist_ok=True)
            with p.open('rb') as a,q.open('xb') as b:shutil.copyfileobj(a,b,1<<20)
            if q.stat().st_size!=p.stat().st_size:raise ValueError('复制失败 '+str(p))
        print('无损差分 · zlib %d · %d 线程'%(level,workers),flush=True)
        with ThreadPoolExecutor(workers) as pool:
            pairs=plan(paths,pool)
            for i,result in enumerate(pool.map(encode,pairs),1):
                if result:
                    m,p=result;members.append(m);replaced.add(p)
                if i%500==0:print('差分还原校验',i,'/',len(pairs),flush=True)
            converted=0;saved=0;webp_names=[]
            if webp:
                imagekey=image_key(web)
                bases={web/m['base'] for m in members}
                pending=[p for p in paths if p not in replaced and p not in bases]
                mode='有损' if webp==2 else '无损'
                print('WebP %s · 级别 %d · 质量 %d · 保护 %d 张基准图'%(mode,webp_method,webp_quality,len(bases)),flush=True)
                def convert(p):
                    data=webp_bytes(p,web,imagekey,webp==2,webp_method,webp_quality)
                    if data is None:return None
                    q=stage/p.relative_to(root);q.parent.mkdir(parents=True,exist_ok=True)
                    with q.open('xb') as f:f.write(data)
                    if q.read_bytes()!=data:raise ValueError('WebP 写入校验失败')
                    return p,p.stat().st_size-len(data)
                for i,result in enumerate(pool.map(convert,pending),1):
                    if result:
                        p,gain=result;replaced.add(p);converted+=1;saved+=gain
                        webp_names.append(p.relative_to(web).as_posix())
                    if i%100==0:print('WebP 检查',i,'/',len(pending),flush=True)
                print('WebP %s %d 张，额外减少 %.2f MiB'%(mode,converted,saved/1048576),flush=True)
            tracks=audio_saved=0
            if audio:tracks,audio_saved=audio_pass(files,root,web,stage,replaced,audio,workers)
            if not members and not key and not converted and not tracks:raise ValueError('没有可节省空间的资源，未生成副本')
            print('复制基准图、保留的音频、数据库、程序和存档',flush=True)
            list(pool.map(copy,(p for p in files if p not in replaced and p not in excluded)))
        for folder in directories:
            if key and folder.relative_to(root).parts[0].lower() in ('locales','swiftshader'):continue
            (stage/folder.relative_to(root)).mkdir(parents=True,exist_ok=True)
        if key:
            (stage/nw_runtime.MARKER).write_text(key,encoding='ascii')
            (stage/nw_runtime.RECEIPT).write_text(json.dumps(receipt,ensure_ascii=False,indent=2),encoding='utf8')
            print('公共 NW.js：游戏目录减少 %.2f MiB，公共库新增 %.2f MiB'%(sum(p.stat().st_size for p in excluded)/1048576,added/1048576),flush=True)
        scripts=[]
        audio_meta=dict(version=1,codec='vorbis',quality=audio,count=tracks,saved=audio_saved) if tracks else None
        webp_meta=dict(version=1,lossy=webp==2,method=webp_method,quality=webp_quality,count=converted,saved=saved,files=webp_names) if converted else None
        for filename,meta in [('cgt-audio.json',audio_meta),('cgt-webp.json',webp_meta)]:
            if meta:(output/'js'/filename).write_text(json.dumps(meta,ensure_ascii=False,separators=(',',':')),encoding='utf8')
        write_notices(stage,engine,webp_meta,audio_meta)
        if members:
            guarded=engine=='MV' and guard_empty_slot(output)
            target=output/'js';_embed_loader(target)
            index=dict(version=2,files=members)
            if guarded:index['slot_guard']=hashlib.sha256((output/'js/plugins/BB_CustomSaveWindow.js').read_bytes()).hexdigest()
            (target/'cgt-index.json').write_text(json.dumps(index,ensure_ascii=False,separators=(',',':')),encoding='utf8')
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
        native=output/'js'/PNG_ADDON
        if members and after>=total and native.is_file():
            after-=native.stat().st_size;native.unlink()
        if after>=total:raise ValueError('计入运行组件后无净收益，未生成副本')
        if os.path.lexists(dest):raise FileExistsError(dest)
        stage.rename(dest)
        status=('已新建公共库' if added else '已复用公共库') if key else '未共享：'+reason
        print('差分图片 %d 张，游戏目录减少 %.2f MiB (%.2f%%)；%s'%(len(members),(total-after)/1048576,100*(1-after/total),status),flush=True)
        if key:print('扣除公共库新增空间后净节省 %.2f MiB'%round((total-after-added)/1048576,2),flush=True)
        return dict(ok=True,engine=engine,dest=str(dest),deltas=len(members),webp=converted,webp_saved=saved,audio=tracks,audio_saved=audio_saved,before=total,after=after,runtime=key,added=added)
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


def _save_png(path,im,prefix=b'',colors=b''):
    if prefix and (len(prefix)!=32 or not prefix.startswith(MV_HEADER)):raise ValueError('图片封装无效')
    pos=0
    while pos<len(colors):
        end=pos+12+int.from_bytes(colors[pos:pos+4],'big')
        if (end>len(colors) or colors[pos+4:pos+8] not in (b'iCCP',b'gAMA',b'cHRM',b'sRGB',b'cICP')
                or zlib.crc32(colors[pos+4:end-4])!=int.from_bytes(colors[end-4:end],'big')):
            raise ValueError('PNG 色彩信息损坏')
        pos=end
    buf=io.BytesIO();im.save(buf,format='PNG',compress_level=3,icc_profile=None if colors else im.info.get('icc_profile'))
    data=buf.getvalue()
    if colors:data=data[:33]+colors+data[33:]
    if prefix:data=prefix+data[16:]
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
            raw=codec.decode(im.tobytes(),translation.read(payload,66<<20),w,h)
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
    if index is not None:tags.append(DELTA_TAG)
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
    for name in ('cgt-webp.json','cgt-audio.json'):(js/name).unlink(missing_ok=True)


def _switch_loader(stage,web,external,index):
    js=web/'js';loader=js/'cgt-delta.js';png=js/'cgt-png';flag=stage/EXTERNAL_MARKER
    page=web/'index.html';html=translation.read(page,4<<20)
    if flag.exists():
        if (translation.read(flag,64)!=EXTERNAL_VALUE or index is None or loader.exists() or png.exists() or (js/PNG_ADDON).exists()
                or html.count(EXTERNAL_TAG)!=1 or DELTA_TAG in html):
            raise ValueError('DCTool 版的标记、差分索引或加载入口不完整')
        if external:return
        _embed_loader(js)
        page.write_bytes(html.replace(EXTERNAL_TAG,DELTA_TAG));flag.unlink()
    elif external:
        if index is None:raise ValueError('没有图片差分，请直接导出独立运行版')
        if html.count(DELTA_TAG)!=1 or EXTERNAL_TAG in html:raise ValueError('差分加载入口不符合预期')
        if not loader.is_file() or not (png/'png.js').is_file():raise ValueError('差分加载组件不完整')
        loader.unlink();shutil.rmtree(png);(js/PNG_ADDON).unlink(missing_ok=True)
        page.write_bytes(html.replace(DELTA_TAG,EXTERNAL_TAG));flag.write_bytes(EXTERNAL_VALUE)


def _export_rpg(stage,engine,full,entry,external=False):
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
    if not external and ((index is not None)!=(js/'cgt-delta.js').is_file() or (index is not None and not (js/'cgt-png/png.js').is_file())):
        raise ValueError('差分加载组件不完整')
    for m in (meta,audio):
        if m is not None and (m.get('version')!=1 or type(m.get('count')) is not int or m['count']<=0):raise ValueError('压缩参数损坏')
    if meta and type(meta.get('lossy')) is not bool:raise ValueError('缺少 WebP 模式')
    processed=shared or receipt.exists() or index is not None or meta or audio
    if processed:write_notices(stage,engine,meta,audio,not full,external)
    if index is not None and (EXTERNAL_TAG if external else DELTA_TAG) not in translation.read(web/'index.html',4<<20):raise ValueError('网页缺少差分入口')
    if index is not None or meta or full:
        key=image_key(web);jobs,webps=_image_plan(web,index,meta,key)
        _validate_or_expand(web,jobs,webps,key,full)
    if full:
        _remove_loader(web,index)
        if (stage/HELP_FILE).is_file() and REPO.encode() in translation.read(stage/HELP_FILE,65536):(stage/HELP_FILE).unlink()
    if shared or receipt.exists():receipt.unlink(missing_ok=True)
    (stage/'.diffcut-entry').unlink(missing_ok=True)
    return entry


def export_game(root,engine,dest,mode,entry,include_saves=False,library=None):
    import nw_runtime as nw
    if mode not in ('copy','keep','full','dctool') or type(include_saves) is not bool:raise ValueError('导出选项无效')
    rpg=engine in ('MV','MZ')
    if not rpg and mode!='copy':raise ValueError('仅 MV/MZ 支持还原')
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
        def collect(folder):
            for p in folder.iterdir():
                rel=p.relative_to(root);parts=tuple(x.lower() for x in rel.parts)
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
        if rpg and mode!='copy':entry=_export_rpg(stage,engine,mode=='full',entry,mode=='dctool')
        if not (stage/entry).is_file():raise ValueError('导出入口缺失')
        if os.path.lexists(dest):raise FileExistsError(dest)
        stage.rename(dest)
    print('导出完成：'+str(dest/entry),flush=True)
    return dict(ok=True,entry=entry,mode=mode)


if __name__=='__main__':
    try:
        args=json.loads(sys.stdin.readline().lstrip('\ufeff'))
        action=export_game if args.pop('action','build')=='export' else build
        print(json.dumps(action(**args),ensure_ascii=False))
    except Exception as exc:
        print(json.dumps(dict(ok=False,error=str(exc)),ensure_ascii=False),file=sys.stderr);sys.exit(1)
