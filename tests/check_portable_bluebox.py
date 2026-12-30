import json,os,sys,subprocess,tempfile,zlib,struct,time,hashlib
from pathlib import Path
from PIL import Image
if __name__ != '__main__' or not __debug__ or len(sys.argv)!=2:
    raise SystemExit('python tests/check_portable_bluebox.py <extracted-release-directory>')
if not os.environ.get('DCTOOL_BLUEBOX_CLI'):
    raise SystemExit('set DCTOOL_BLUEBOX_CLI to the absolute path of the full BlueBox bluebox-cli.exe')
HERE=Path.cwd()
base=Path(sys.argv[1]).resolve(strict=True)
EXE="Diffcut Tool.exe"; log=[]
def sha(p):return hashlib.sha256(p.read_bytes()).hexdigest()
def make(root):
    game=root/'测试 引擎'; game.mkdir()
    img=root/'蓝 色.png'; Image.new('RGB',(12,7),(23,56,78)).save(img)
    body=img.read_bytes(); name=b'cg/test.png\0'; offset=6+len(name)+8
    (game/'arc.sar').write_bytes(struct.pack('>HI',1,offset)+name+struct.pack('>II',0,len(body))+body)
    (game/'0.txt').write_text('*define\ngame\n*start\nbg "cg/test.png",1\nend\n',encoding='ascii')
    return game,img
def call(action,ok=True,env=None,**fields):
    p=subprocess.run([base/EXE,'--bluebox-backend'],cwd=HERE,input=json.dumps(dict(action=action,**fields),default=str,ensure_ascii=False).encode('utf8'),capture_output=True,timeout=75,env=env)
    try: r=json.loads(p.stdout)
    except ValueError: print(p.returncode,p.stdout[:300],p.stderr[:300]); raise
    print(action,p.returncode,r.get('ok'),str(r.get('error',''))[:250],r.get('rawFiles',''),r.get('verifiedFiles',''))
    assert r['ok']==ok and (p.returncode==0)==ok and r['protocol']==1, str(r)[:600]
    log.append(dict(action=action,expected=ok,code=p.returncode,version=r.get('version'),raw=r.get('rawFiles'),verified=r.get('verifiedFiles')))
    return r.get('data')

with tempfile.TemporaryDirectory(dir=HERE) as t:
    root=Path(t); game,img=make(root); blob=root/'测试.z'; blob.write_bytes(zlib.compress(img.read_bytes()))
    before={f:sha(f) for f in [*game.iterdir(),img,blob]}; start=time.time()-2
    assert call('capabilities')['version']=='1.2.5'
    scan=call('scan',path=game); assert any(x['engineId']=='nscripter' and x['confidence']=='confirmed' for x in scan['candidates'])
    for src,fmt in [(img,'auto'),(blob,'zlib')]:
        target=root/('解码 目录.'+fmt); r=call('decode',path=src,format=fmt,dest=target)
        file=target/r['outputs'][0]['relativePath']; assert file.stat().st_mtime>=start and sha(file)==sha(img)
        with Image.open(file) as im: assert im.size==(12,7) and im.getpixel((1,1))==(23,56,78)
    import struct
    tlg=root/'样本.tlg'; dest=root/'TLG输出'
    planes=b''.join(struct.pack('<BIB',1,4,c)+bytes(3) for c in (22,56,223,161))
    tlg.write_bytes(b'TLG5.0\0raw\x1a'+struct.pack('<BIIII',4,2,2,2,len(planes))+planes)
    r=call('decode',path=tlg,dest=dest)
    with Image.open(dest/r['outputs'][0]['relativePath']) as im:
        assert im.size==(2,2) and im.convert('RGBA').tobytes()==bytes([23,56,78,161])*4
    print('TLG5 -> PNG RGBA PASS')
    target=root/'蓝匣项目'; r=call('extract',path=game,dest=target)
    asset=target/'资源/arc.sar/cg/test.png'; assert asset.stat().st_mtime>=start and sha(asset)==sha(img)
    assert r['coverageSummary']['primaryGaps']==0 and r['coverageSummary']['recognizedArchives']==1
    call('extract',False,path=game,dest=target); assert sha(asset)==sha(img)
    call('extract',False,path=game,dest=game/'sub'); assert not (game/'sub').exists()
    call('decode',False,path=game/'0.txt',dest=root/'invalid')
    call('scan',False,path=img); call('register',False); call('decode',False,path=img,dest=root/'unused',extra='--register')

    assert before=={f:sha(f) for f in before}
    body=img.read_bytes()
    name=b'test.png\0'
    (game/'test.nsa').write_bytes(struct.pack('>HI',1,6+len(name)+13)+name+struct.pack('>BIII',0,0,len(body),len(body))+body)
    table=b'"test.png"'+struct.pack('<I',len(body))
    (game/'00.ns2').write_bytes(struct.pack('<I',4+len(table))+table+body)
    r=call('scan',path=game)
    assert sum(f['files'] for f in r['candidates'][0]['formats'] if f['name'] in ('NS2','SAR','NSA'))==3
    r=call('extract',path=game,dest=root/'many')
    many_files=list((root/'many').rglob('test.png'))
    assert len(many_files)>=3 and all(sha(f)==sha(img) for f in many_files)
    name=b'../outside.png\0'
    (game/'bad.sar').write_bytes(struct.pack('>HI',1,6+len(name)+8)+name+struct.pack('>II',0,len(body))+body)
    call('extract',False,path=game,dest=root/'reject')
    assert not list(root.rglob('outside.png'))
    exe=root/'fixture.exe';exe.touch();(root/'fixture_Data').mkdir()
    p=subprocess.run([base/'engine/unityfs-container-portable/python/python.exe','-I','-B','-X','utf8','Unity-DiffCut.py',exe],input=b'x\n',capture_output=True,cwd=base)
    assert p.returncode==0 and b'LZMA' in p.stdout and b'LZ4HC' in p.stdout
    print('PASS Unity menu, BlueBox cases:',len(log))
