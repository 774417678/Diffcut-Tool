"""MV/MZ loose-file image deltas. Build in a unique sibling, never mutate input."""
from pathlib import Path
from concurrent.futures import ThreadPoolExecutor
import hashlib, io, json, os, re, shutil, stat, sys, uuid
from collections import OrderedDict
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


def build(root,engine,dest,shared=False,exe=None,level=3,workers=8):
    if type(level) is not int or level not in (1,3,6,9) or type(workers) is not int or not 1<=workers<=16:
        raise ValueError('无效的图片差分参数')
    root=Path(root).resolve(strict=True);dest=Path(dest).resolve()
    if engine not in ('MV','MZ'):raise ValueError('仅支持 RPG Maker MV/MZ')
    if os.path.lexists(dest) or root in dest.parents:raise ValueError('请选择独立、未存在的输出目录')
    web=root/'www' if engine=='MV' else root
    js=web/'js';html=(web/'index.html').read_bytes();body=re.search(br'<body\b[^>]*>',html,re.I)
    if not body or not (js/('rpg_core.js' if engine=='MV' else 'rmmz_core.js')).is_file():raise ValueError('不支持的网页结构')
    if (root/'game.rvf').exists() or any((js/n).exists() for n in ['cgt-index.json','cgt-delta.js','cgt-png']):raise ValueError('请选择原版游戏')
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
    if not paths and not key:raise ValueError('未找到可处理的 PNG 图片')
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
            import base64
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
            if not members and not key:raise ValueError('没有可节省空间的图片，未生成副本')
            print('复制原始基准图、音频、数据库、程序和存档',flush=True)
            list(pool.map(copy,(p for p in files if p not in replaced and p not in excluded)))
        for folder in directories:
            if key and folder.relative_to(root).parts[0].lower() in ('locales','swiftshader'):continue
            (stage/folder.relative_to(root)).mkdir(parents=True,exist_ok=True)
        if key:
            (stage/nw_runtime.MARKER).write_text(key,encoding='ascii')
            (stage/nw_runtime.RECEIPT).write_text(json.dumps(receipt,ensure_ascii=False,indent=2),encoding='utf8')
            print('公共 NW.js：游戏目录减少 %.2f MiB，公共库新增 %.2f MiB'%(sum(p.stat().st_size for p in excluded)/1048576,added/1048576),flush=True)
        scripts=[]
        if members:
            if engine=='MV':guard_empty_slot(output)
            target=output/'js';shutil.copytree(HERE/'cgt-png',target/'cgt-png');shutil.copyfile(HERE/'delta-bridge.js',target/'cgt-delta.js')
            (target/'cgt-index.json').write_text(json.dumps(dict(version=2,files=members),ensure_ascii=False,separators=(',',':')),encoding='utf8')
            scripts.append(b'<script src="js/cgt-delta.js"></script>')
        # Attach only to opted-in copies, including shared-only games with no deltas.
        if any((stage/name).is_file() for name in ('lastLoadedTrsFile','diffcut-translation.json','ManualTransFile.json')):
            with (output/'js'/translation.SCRIPT).open('xb') as stream:
                stream.write(translation.BRIDGE.read_bytes())
            scripts.append(translation.TAG)
            print('副本已启用「加载翻译」，启动时读取游戏目录中的 JSON',flush=True)
        if scripts:
            (output/'index.html').write_bytes(html[:body.end()]+b'\n'+b'\n'.join(scripts)+b'\n'+html[body.end():])
        total=sum(p.stat().st_size for p in files);after=sum(p.stat().st_size for p in stage.rglob('*') if p.is_file())
        if after>=total:raise ValueError('计入运行组件后无净收益，未生成副本')
        if os.path.lexists(dest):raise FileExistsError(dest)
        stage.rename(dest)
        status=('已新建公共库' if added else '已复用公共库') if key else '未共享：'+reason
        print('差分图片 %d 张，游戏目录减少 %.2f MiB (%.2f%%)；%s'%(len(members),(total-after)/1048576,100*(1-after/total),status),flush=True)
        if key:print('扣除公共库新增空间后净节省 %.2f MiB'%round((total-after-added)/1048576,2),flush=True)
        return dict(ok=True,engine=engine,dest=str(dest),deltas=len(members),before=total,after=after,runtime=key,added=added)
    finally:
        if stage.exists():shutil.rmtree(stage)

if __name__=='__main__':
    try:print(json.dumps(build(**json.loads(sys.stdin.readline().lstrip('\ufeff'))),ensure_ascii=False))
    except Exception as exc:
        print(json.dumps(dict(ok=False,error=str(exc)),ensure_ascii=False),file=sys.stderr);sys.exit(1)
