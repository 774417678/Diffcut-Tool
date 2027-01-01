"""Portable Windows patch installer. Run only after the launcher verifies the release digest."""
import base64
import ctypes
from contextlib import contextmanager
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import stat
import subprocess
import sys
import tempfile
import zipfile

EXE = 'Diffcut Tool.exe'
ALLOWED = {EXE, 'README.md', 'LICENSE', 'THIRD_PARTY_NOTICES.md', 'unity.py', 'update.py',
           'engine/unityfs-container-portable/pack.py', 'engine/unityfs-container-portable/unity_diff.py',
           'engine/unityfs-container-portable/unity_stream.py', 'engine/unityfs-container-portable/unity_mount.py',
           'engine/unityfs-container-portable/UnityMount.cs'} | {
    'engine/unityfs-container-portable/' + name for name in (
        'UnityMount.exe', 'unity-reader.dll', 'liblz4.dll', 'liblzma.dll')} | {
    'rpg/' + name for name in ('delta.py', 'rgss.py', 'nw_runtime.py', 'codec.py', 'pixels.py', 'image_pipeline.py', 'diff-native.dll', 'deflate.dll', 'libdeflate-LICENSE.txt', 'nwjs.json',
                               'translation.py', 'translation-bridge.js', 'delta-bridge.js', 'cgt-png-native.node',
                               'canvas_codec.py', 'image_storage.py', 'kirikiri.py', 'xp3.py', 'video_compression.py', 'mtool-bridge.js', 'libwebpdecoder.dll', 'libwebp-COPYING.txt', 'godot_pck.py', 'godot_av1.py', 'godot_video.py', 'godot_voice.py', 'godot_webp.py')} | {
    'rpg/dct-godot/' + name for name in ('dct.gdextension', 'dctgodot.dll', 'dav1d.dll', 'deflate.dll', 'THIRD-PARTY.txt')}
PORTABLE = {
    'Unity-DiffCut.py',
    'Unity-DiffCut.cmd',
    'bluebox/BlueBox.Imaging.exe',
    'bluebox/LICENSE.txt',
    'bluebox/BACKEND.md',
    'bluebox/dotnet-LICENSE.TXT',
    'bluebox/dotnet-THIRD-PARTY-NOTICES.TXT',
    'bluebox/dctool-bluebox.exe',
    'bluebox/README.txt',
    'bluebox/deploy.json',
    'bluebox/licenses/AGES-Mk2_FCD-format-source.txt',
    'bluebox/licenses/Abogado-byte-map-license.txt',
    'bluebox/licenses/CMVS-tables-license.txt',
    'bluebox/licenses/Cx-format-source.txt',
    'bluebox/licenses/Cx-upstream-license.txt',
    'bluebox/licenses/Mebius-audio-table-license.txt',
    'bluebox/licenses/Microsoft-dotnet-LICENSE.txt',
    'bluebox/licenses/Microsoft-dotnet-ThirdPartyNotices.txt',
    'bluebox/licenses/bcdec.txt',
    'bluebox/licenses/bzip2-tables-license.txt',
    'bluebox/licenses/fsb5-vorbis-NOTICES.txt',
    'bluebox/licenses/fsb5-vorbis-source.json',
    'bluebox/licenses/garbro2.txt',
    'bluebox/licenses/iced-LICENSE.txt',
    'bluebox/licenses/nvorbis-0.10.5-LICENSE',
    'bluebox/licenses/vc-runtime-source.json',
    'bluebox/licenses/zstandard-1.6.0-LICENSE.txt',
    'bluebox/licenses/zstdsharp-0.9.1-LICENSE.txt',
    'bluebox/licenses/zstdsharp-0.9.1-source.json',
    'tools/theora/ffmpeg.exe',
    'tools/theora/GPL-3.0.txt'
}
EXTRA = PORTABLE | {
    'rpg/bluebox_backend.py',
    'rpg/bluebox_xp3.py',
    'rpg/godot_gpu.py',
    'rpg/godot_lab.py',
    'rpg/godot_mp3_native.py',
    'rpg/godot_plus.py',
    'rpg/godot_shared.py',
    'rpg/kiri_media.py',
    'rpg/lan_cut.py',
    'rpg/lan_send.py',
    'rpg/mtool-nodeweb/delta-bridge.js',
    'rpg/mtool-nodeweb/parser-sync.js'
}
ALLOWED |= EXTRA | {'rpg/cgt-png/cgt-png-ia32.node'}
LIMIT = 32 * 1024 * 1024
FULL_LIMIT = 256 * 1024 * 1024
FULL_WORKER = 'Diffcut Tool/update.py'
FULL_WORKER_LIMIT = 256 * 1024
ENGINE = 'engine/unityfs-container-portable/'
FULL_REQUIRED = EXTRA | {'rpg/cgt-png/cgt-png-ia32.node', EXE, 'update.py', 'unity.py', ENGINE+'pack.py', ENGINE+'python/python.exe',
                 'rpg/delta.py', 'rpg/cgt-png/png.js'}


def sha(data):
    return hashlib.sha256(data).hexdigest()


def validate_versions(old, new):
    def version(value):
        if not re.fullmatch(r'(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)', value):
            raise ValueError('Invalid version')
        return tuple(map(int, value.split('.')))
    if version(old) >= version(new):
        raise ValueError('Not an upgrade')


def destination(root, name):
    if name not in ALLOWED:
        raise ValueError('Not a program file: ' + name)
    path = root / name
    for item in [path, *path.parents]:
        if item == root:
            break
        if item.is_symlink() or item.is_junction() or (item.exists() and item.stat().st_file_attributes & 1024):
            raise ValueError('Linked program path')
    if not path.parent.is_dir() or not path.resolve().is_relative_to(root):
        raise ValueError('Bad installation directory')
    return path


def patch(root, archive, digest, old, new, restart=None):
    validate_versions(old, new)
    root = Path(root).resolve(strict=True)
    with open(archive, 'rb') as stream:
        if os.fstat(stream.fileno()).st_size > LIMIT or hashlib.file_digest(stream, 'sha256').hexdigest() != digest:
            raise ValueError('Update SHA-256 mismatch')
        with zipfile.ZipFile(stream) as bundle:
            entries = bundle.infolist()
            if len(entries) > len(ALLOWED)+1 or sum(e.file_size for e in entries) > LIMIT:
                raise ValueError('Update too large')
            manifest = json.loads(bundle.read('update.json'))
            files = manifest['files']
            if (manifest['from'], manifest['to']) != (old, new) or not isinstance(files, dict) or EXE not in files:
                raise ValueError('Wrong patch version')
            if sorted(bundle.namelist()) != sorted(['update.json', *files]):
                raise ValueError('Unexpected or duplicate entries')
            work = Path(tempfile.mkdtemp(prefix='.dt-update-', dir=root))
            changed = []
            try:
                # Check all preimages before changing any program files. EXE commits last.
                plan = []
                for i, name in enumerate(sorted(files, key=lambda s: s == EXE)):
                    target = destination(root, name)
                    before, after = files[name]
                    current = sha(target.read_bytes()) if target.exists() else None
                    if current != before or (name == EXE and not before):
                        raise ValueError('本地文件与基础版本不同，已停止：' + name)
                    data = bundle.read(name)
                    if sha(data) != after:
                        raise ValueError('Bad file digest')
                    staged = work / ('new%d' % i)
                    staged.write_bytes(data)
                    backup = work / ('old%d' % i) if current else None
                    if backup:
                        shutil.copy2(target, backup)
                    plan.append((target, staged, backup))
                (work / 'update.json').write_bytes(bundle.read('update.json'))
                for target, staged, backup in plan:
                    os.replace(staged, target)
                    changed.append((target, backup))
                if restart:
                    restart(root / EXE)
            except Exception:
                while changed:
                    target, backup = changed[-1]
                    if backup:
                        os.replace(backup, target)
                    else:
                        target.unlink()
                    changed.pop()
                raise
            finally:
                if not changed or len(changed) == len(files) and not sys.exc_info()[0]:
                    shutil.rmtree(work, ignore_errors=True)


def full_inventory(bundle):
    entries = bundle.infolist()
    if len(entries)>16000 or sum(e.file_size for e in entries)>1024*1024*1024:
        raise ValueError('完整更新包过大。')
    files, seen = {}, set()
    for item in entries:
        prefix = 'Diffcut Tool/'
        if not item.orig_filename.startswith(prefix) or '\x00' in item.orig_filename:
            raise ValueError('无效的完整包路径。')
        name = item.orig_filename[len(prefix):].removesuffix('/')
        if item.is_dir() and name in ('', 'game'):
            continue
        parts = name.split('/')
        if (any(not re.fullmatch(r'[\w.+() -]+', p, re.ASCII) or p.endswith(('.', ' ')) or
                re.fullmatch(r'(?i:con|prn|aux|nul|com[0-9]|lpt[0-9])',p.split('.')[0].rstrip()) for p in parts)
            or name.casefold() in seen or stat.S_IFMT(item.external_attr >> 16) not in (0, stat.S_IFREG, stat.S_IFDIR)):
            raise ValueError('无效或重复的程序文件：'+name)
        seen.add(name.casefold())
        if item.is_dir():
            continue
        if not (name in ALLOWED or name.startswith((ENGINE+'python/', ENGINE+'crunch/', ENGINE+'licenses/', 'rpg/cgt-png/'))
                or name in (ENGINE+'LICENSE', ENGINE+'THIRD_PARTY_NOTICES.md')):
            raise ValueError('完整包包含非程序文件：'+name)
        files[name] = item
    if not FULL_REQUIRED <= files.keys():
        raise ValueError('完整包缺少必要程序文件。')
    return files


@contextmanager
def verified_full_archive(archive, digest):
    with open(archive, 'rb') as stream:
        if os.fstat(stream.fileno()).st_size > FULL_LIMIT or hashlib.file_digest(stream, 'sha256').hexdigest() != digest:
            raise ValueError('完整包 SHA-256 校验失败。')
        with zipfile.ZipFile(stream) as bundle:
            yield bundle


def install_full_release(root, archive, digest, old, new, restart=None):
    """Run the destination release's inventory and installer after verifying its archive."""
    validate_versions(old, new)
    root = Path(root).resolve(strict=True)
    if not (root/EXE).is_file():
        raise ValueError('未找到原启动器。')
    with verified_full_archive(archive, digest) as bundle:
        matches = [item for item in bundle.infolist() if item.orig_filename.casefold() == FULL_WORKER.casefold()]
        if len(matches) != 1:
            raise ValueError('完整包必须包含一份安装脚本。')
        worker = matches[0]
        if (worker.orig_filename != FULL_WORKER or not 0 < worker.file_size <= FULL_WORKER_LIMIT or
            stat.S_IFMT(worker.external_attr >> 16) not in (0, stat.S_IFREG)):
            raise ValueError('完整包安装脚本无效。')
        code = compile(bundle.read(worker), FULL_WORKER, 'exec')
    # The verified release uses the stable full_update contract. Its CLI is not run here.
    namespace = {'__name__': '_diffcut_release_update', '__file__': FULL_WORKER}
    exec(code, namespace)
    install = namespace.get('full_update')
    if not callable(install):
        raise ValueError('完整包安装脚本缺少升级入口。')
    install(root, archive, digest, old, new, restart)


def full_update(root, archive, digest, old, new, restart=None):
    validate_versions(old, new)
    root = Path(root).resolve(strict=True)
    if not (root/EXE).is_file():
        raise ValueError('未找到原启动器。')
    with verified_full_archive(archive, digest) as bundle:
        files = full_inventory(bundle)
        work = Path(tempfile.mkdtemp(prefix='.dt-update-', dir=root))
        plan, changed, dirs = [], [], []
        try:
            for i, name in enumerate(sorted(files,key=lambda n: n==EXE)):
                target = root/name
                for path in (target, *target.parents):
                    if path==root:
                        break
                    if os.path.lexists(path):
                        attrs=path.lstat()
                        if (getattr(attrs,'st_file_attributes',0)&1024 or
                            not (stat.S_ISREG if path==target else stat.S_ISDIR)(attrs.st_mode)):
                            raise ValueError('不能替换链接或特殊程序路径：'+name)
                info = files[name]
                staged = work/f'new{i}'
                with bundle.open(info) as src, staged.open('xb') as dst:
                    shutil.copyfileobj(src,dst)
                backup = None
                if target.exists():
                    with target.open('rb') as src, staged.open('rb') as dst:
                        same = target.stat().st_size==info.file_size and hashlib.file_digest(src,'sha256').digest()==hashlib.file_digest(dst,'sha256').digest()
                    if same:
                        staged.unlink()
                        continue
                    backup = work/f'old{i}'
                    shutil.copy2(target,backup)
                plan.append((target,staged,backup))
            for target, staged, backup in plan:
                parents=[]
                for p in target.parents:
                    if p.exists():
                        break
                    parents.append(p)
                for p in reversed(parents):
                    p.mkdir()
                    dirs.append(p)
                os.replace(staged,target)
                changed.append((target,backup))
            if restart:
                restart(root/EXE)
        except Exception:
            while changed:
                target, backup = changed[-1]
                if backup:
                    os.replace(backup,target)
                else:
                    target.unlink()
                changed.pop()
            for p in reversed(dirs):
                p.rmdir()
            raise
        finally:
            if not changed or sys.exc_info()[0] is None:
                shutil.rmtree(work,ignore_errors=True)


def main(pid, archive, digest, old, new, mode=None, install=None):
    if mode not in (None, 'full') or (mode == 'full') != bool(install):
        raise ValueError('Invalid update mode')
    root = Path(install).resolve(strict=True) if install else Path(__file__).resolve().parent
    def launch(exe):
        subprocess.Popen([str(exe)], cwd=root)
    try:
        _wait_launcher(pid)
        (install_full_release if mode == 'full' else patch)(root, archive, digest, old, new, launch)
    except Exception as error:
        try:
            import traceback
            with (root/'diffcut-update.log').open('a',encoding='utf8') as log:
                print(f'{old} -> {new} pid={pid} mode={mode} error={error}',file=log)
                traceback.print_exc(file=log)
        except OSError:
            pass
        raise
    finally:
        file = Path(archive)
        if file.parent.resolve() == root and re.fullmatch(r'\.dt-[0-9a-f]{32}\.zip', file.name):
            try: file.unlink(missing_ok=True)
            except OSError: pass


def _wait_launcher(pid):
    kernel = ctypes.WinDLL('kernel32', use_last_error=True)
    kernel.OpenProcess.restype = ctypes.c_void_p
    handle = kernel.OpenProcess(0x100000, False, int(pid))
    if handle:
        try:
            if kernel.WaitForSingleObject(ctypes.c_void_p(handle), 60000) != 0:
                raise TimeoutError('启动器尚未退出')
        finally:
            kernel.CloseHandle(ctypes.c_void_p(handle))
    elif ctypes.get_last_error() != 87:
        raise OSError('无法确认启动器已退出')


def clean_worker():
    folder = Path(__file__).resolve().parent
    if folder != Path(sys.executable).resolve().parent or not re.fullmatch(r'Diffcut-update-[a-f0-9]{32}',folder.name):
        return
    quoted = str(folder).replace("'", "''")
    script = f"Wait-Process -Id {os.getpid()} -ErrorAction SilentlyContinue; Remove-Item -LiteralPath '{quoted}' -Recurse -Force -ErrorAction SilentlyContinue"
    encoded = base64.b64encode(script.encode('utf-16le')).decode('ascii')
    host = Path(os.environ['SystemRoot'])/'System32/WindowsPowerShell/v1.0/powershell.exe'
    subprocess.Popen([str(host),'-NoProfile','-NonInteractive','-EncodedCommand',encoded],cwd=folder.parent,creationflags=subprocess.CREATE_NO_WINDOW)


if __name__ == '__main__':
    try:
        main(*sys.argv[1:])
    except Exception as error:
        ctypes.windll.user32.MessageBoxW(None, '更新未完成，请检查程序目录后重新启动。\n' + str(error), 'Diffcut Tool', 16)
        sys.exit(1)
    finally:
        if len(sys.argv)==8 and sys.argv[6]=='full':
            try:
                clean_worker()
            except (OSError, KeyError):
                pass
