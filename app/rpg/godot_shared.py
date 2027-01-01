"""Version-pinned Godot playback components for new launcher library copies."""
from pathlib import Path
from contextlib import contextmanager,ExitStack
import hashlib,json,os,sys,subprocess,tempfile,msvcrt,ctypes
from ctypes import wintypes as wt
from godot_av1 import expected,lib,digest
import nw_runtime as nw

MARKER='.diffcut-godot-runtime'
FILES=tuple(k for k in expected if k!='dct.gdextension')
STAMP=('dct-runtime-v1:'+hashlib.sha256(json.dumps(expected,sort_keys=True).encode()).hexdigest()).encode()

def check(path):
    if not nw.regular(path) or digest(path)!=expected[path.name]:
        raise ValueError('Godot 组件缺失、损坏或同名冲突：'+str(path))

def verify(root):
    for d in (root,*root.parents):nw.directory(d)
    flag=root/MARKER
    if not nw.regular(flag) or flag.stat().st_size!=len(STAMP) or flag.read_bytes()!=STAMP:
        raise ValueError('Godot 公共组件版本不匹配，需用原版本启动或导出')
    for k in FILES:check(lib/k)

def pool(root):
    # The only detachable targets are new files inside the unpublished queue stage.
    stage=Path(os.environ['DIFFCUT_STAGE']).resolve(strict=True)
    if root.resolve(strict=True)!=stage/'out' or not stage.name.startswith('.dt-'):raise ValueError('非队列暂存区')
    nw.directory(root)
    for k in FILES:check(lib/k);check(root/k)
    with (root/MARKER).open('xb') as stream:stream.write(STAMP)
    for k in FILES:(root/k).unlink()
    print('Godot · 复用启动器公共播放组件，独立导出时自动补齐',flush=True)

def materialize(root,dest):
    verify(root)
    for k in FILES:
        f=dest/k
        if not os.path.lexists(f):
            with tempfile.NamedTemporaryFile(dir=dest,prefix='.dct-runtime-',delete=False) as tmp:
                name=Path(tmp.name)
            try:
                name.write_bytes((lib/k).read_bytes())
                if digest(name)!=expected[k]:raise ValueError('公共组件写入校验失败')
                name.rename(f)  # Windows fails if the destination already exists.
            finally:name.unlink(missing_ok=True)
        check(f)

@contextmanager
def serialized(root):
    with (root/MARKER).open('r+b') as lock:
        lock.seek(len(STAMP)+1);msvcrt.locking(lock.fileno(),msvcrt.LK_LOCK,1)
        try:yield
        finally:
            lock.seek(len(STAMP)+1);msvcrt.locking(lock.fileno(),msvcrt.LK_UNLCK,1)

def pin(path):
    # Deny write/delete while any player uses this copy, including concurrent starts.
    create=ctypes.WinDLL('kernel32',use_last_error=True).CreateFileW
    create.argtypes=[wt.LPCWSTR,wt.DWORD,wt.DWORD,wt.LPVOID,wt.DWORD,wt.DWORD,wt.HANDLE]
    create.restype=wt.HANDLE
    h=create(str(path),0x80000000,1,None,3,0,None)
    if h==wt.HANDLE(-1).value:raise ctypes.WinError(ctypes.get_last_error())
    return os.fdopen(msvcrt.open_osfhandle(h,os.O_RDONLY|os.O_BINARY),'rb')

def play(exe):
    root=exe.parent
    if not exe.is_absolute() or not nw.valid_exe(exe.name) or not nw.regular(exe):raise ValueError('游戏入口无效')
    verify(root)
    with ExitStack() as held:
        try:
            with serialized(root):
                for k in FILES:
                    if os.path.lexists(root/k):check(root/k)
                materialize(root,root)
                for k in FILES:
                    held.enter_context(pin(root/k));check(root/k)
            return subprocess.call([str(exe)],cwd=root,stdin=subprocess.DEVNULL)
        finally:
            with serialized(root):
                held.close()
                for k in FILES:
                    try:check(root/k);(root/k).unlink()
                    except (ValueError,OSError):pass # Other player or changed file. Never force removal.

if __name__=='__main__':
    if sys.argv[1:]==['--play']:sys.exit(play(Path(os.environ.pop('DCT_GODOT_ENTRY'))))
    args=json.loads(sys.stdin.readline());pool(Path(args['root']))
