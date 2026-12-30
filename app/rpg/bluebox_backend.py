"""Protocol 1: portable BlueBox standard image and archive components."""
from pathlib import Path
import hashlib, json, os, shutil, stat, subprocess, sys, tempfile, time, zlib

HOME = Path(__file__).resolve().parent.parent
TOOL = HOME/'bluebox'/'BlueBox.Imaging.exe'
FORMATS = ('auto','png','zlib','tlg','tlg5','tlg6')
CAP = 64 << 20

def require(test, text='请求参数无效'):
    if not test:
        raise ValueError(text)

def path_of(s, new=False):
    require(isinstance(s,str) and s and not s.startswith(('\\\\','//')) and not any(ord(c)<32 for c in s))
    p = Path(s)
    require(p.is_absolute() and len(p.drive)==2 and ':' not in s[2:] and '..' not in p.parts)
    if new:
        require(not os.path.lexists(p) and p.parent.is_dir() and not p.is_reserved(), '输出目录必须不存在，且父目录必须存在')
    for d in (p.parent if new else p, *p.parents):
        info = d.lstat()
        require(not (getattr(info,'st_file_attributes',0) & stat.FILE_ATTRIBUTE_REPARSE_POINT), '不接受链接')
    return p.resolve(strict=not new)

def run(req):
    require(isinstance(req,dict))
    op = req.get('action')
    allowed = {'capabilities':set(), 'scan':{'path'}, 'extract':{'path','dest'},
               'decode':{'path','dest','format','expected_size'}}
    require(op in allowed and not set(req)-allowed[op]-{'action','timeout'},'不支持的操作或字段')
    timeout = req.get('timeout',3600 if op=='extract' else 300)
    require(type(timeout) is int and 1<=timeout<=86400)
    until = time.monotonic()+timeout
    require(TOOL.is_file() and not TOOL.is_symlink(), '缺少便携蓝匣组件')
    def call(action, src, wd=HOME):
        proc = subprocess.run([TOOL,action],cwd=wd,input=(str(src)+'\n').encode(),
                              capture_output=True,timeout=max(0.01,until-time.monotonic()),
                              creationflags=getattr(subprocess,'CREATE_NO_WINDOW',0))
        require(proc.returncode==0,proc.stderr.decode('utf8','replace')[:320] or '读取失败')
        return proc.stdout
    result = dict(ok=True, protocol=1, action=op, version='1.2.5', backend='BlueBox.Standard',warnings=[],partial=False)
    if op=='capabilities':
        return dict(result,data=dict(version='1.2.5',component='BlueBox.Standard',
                    upstream='https://github.com/rsh-cyber/BlueBox',formats=list(FORMATS),
                    engines=['nscripter'],archives=['sar','nsa','ns2'],actions=list(allowed)))
    src = path_of(req.get('path'))
    archives=[]
    if op!='decode':
        require(src.is_dir(), '需要游戏目录')
        for f in src.iterdir():
            if f.suffix.lower() in ('.sar','.nsa','.ns2') and f.is_file():
                archives.append(path_of(str(f)))
                require(len(archives)<=256,'归档过多')
        archives.sort()
        files=sum(int(call('scan',f)) for f in archives)
        require(files<=100000,'条目过多')
        if op=='scan':
            return dict(result,data=dict(candidates=[dict(engineId='nscripter',confidence='confirmed',
                         archives=len(archives),files=files)] if archives else []))
        require(archives,'没有标准 NScripter 归档')
    dest = path_of(req.get('dest'),True)
    require(src not in dest.parents and dest!=src,'输出不能位于输入目录内')
    with tempfile.TemporaryDirectory(dir=dest.parent,prefix='.dct-bb-') as folder:
        tmp = Path(folder)/'stage'
        tmp.mkdir()
        if op=='decode':
            fmt=req.get('format','auto')
            require(src.is_file() and src.stat().st_size<=CAP and fmt in FORMATS)
            with src.open('rb') as s:
                raw=s.read(CAP+1)
            require(0<len(raw)<=CAP)
            name='image.png'
            if fmt=='auto':
                fmt='tlg' if raw.startswith(b'TLG') else 'png' if raw.startswith(b'\x89PNG\r\n\x1a\n') else 'zlib'
            if fmt=='zlib':
                dec=zlib.decompressobj()
                data=dec.decompress(raw,CAP+1)
                require(dec.eof and not dec.unused_data and len(data)<=CAP,'无效或过大的压缩流')
                name='output.bin'
            elif fmt=='png':
                from PIL import Image
                import io
                with Image.open(io.BytesIO(raw),formats=('PNG',)) as img:
                    require(img.width*img.height<=16777216)
                    img.verify()
                data=raw
            else:
                require(fmt=='tlg' or raw.startswith(fmt.upper().encode()))
                data=call('tlg',src)
            if 'expected_size' in req:
                require(type(req['expected_size']) is int and len(data)==req['expected_size'],'长度不一致')
            out=tmp/name
            out.write_bytes(data)
            digest=hashlib.sha256(data).hexdigest()
            with out.open('rb') as f:
                require(hashlib.file_digest(f,'sha256').hexdigest()==digest)
            result.update(verifiedFiles=1,data={'outputs':[dict(relativePath=name,byteLength=len(data),sha256=digest)]})
        else:
            total=count=0
            with (tmp/'assets.jsonl').open('x',encoding='utf8') as catalog:
                for arc in archives:
                    target=tmp/'资源'/arc.name
                    target.mkdir(parents=True)
                    expected=int(call('extract',arc,target))
                    got=0
                    for item in target.rglob('*'):
                        if not item.is_file():continue
                        length=item.stat().st_size
                        total+=length
                        require(total<=2<<30 and time.monotonic()<until,'项目超出限制')
                        with item.open('rb') as f:
                            sha=hashlib.file_digest(f,'sha256').hexdigest()
                        catalog.write(json.dumps(dict(relativePath=item.relative_to(tmp).as_posix(),byteLength=length,
                                                      rawPath=str(dest/item.relative_to(tmp)),sha256=sha),ensure_ascii=False)+'\n')
                        got+=1
                    require(got==expected)
                    count+=got
            require(count==files)
            result.update(records=count,rawFiles=count,manifest=str(dest/'assets.jsonl'),
                          data=dict(coverageSummary=dict(recognizedArchives=len(archives),primaryGaps=0,
                                    scope='standard NScripter archives only')))
        tmp.rename(dest)
    return result

if __name__=='__main__':
    try:
        raw=sys.stdin.readline(65537)
        require(len(raw)<=65536)
        answer=run(json.loads(raw.lstrip('\ufeff')))
    except Exception as e:
        answer=dict(ok=False,error=str(e)[:512],protocol=1,partial=False)
    print(json.dumps(answer,ensure_ascii=False))
    sys.exit(0 if answer['ok'] else 1)
