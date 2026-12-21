"""Portable Windows patch installer. Run only after the launcher verifies the release digest."""
import ctypes
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
import zipfile

EXE = 'Diffcut Tool.exe'
ALLOWED = {EXE, 'README.md', 'LICENSE', 'THIRD_PARTY_NOTICES.md', 'unity.py', 'update.py',
           'engine/unityfs-container-portable/pack.py'} | {
    'rpg/' + name for name in ('delta.py', 'nw_runtime.py', 'codec.py', 'pixels.py', 'nwjs.json',
                               'translation.py', 'translation-bridge.js', 'delta-bridge.js')}
LIMIT = 32 * 1024 * 1024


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


def main(pid, archive, digest, old, new):
    root = Path(__file__).resolve().parent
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
    def launch(exe):
        subprocess.Popen([str(exe)], cwd=root)
    try:
        patch(root, archive, digest, old, new, launch)
    finally:
        file = Path(archive)
        if file.parent.resolve() == root and re.fullmatch(r'\.dt-[0-9a-f]{32}\.zip', file.name):
            file.unlink(missing_ok=True)


if __name__ == '__main__':
    try:
        main(*sys.argv[1:])
    except Exception as error:
        ctypes.windll.user32.MessageBoxW(None, '更新未完成，请检查程序目录后重新启动。\n' + str(error), 'Diffcut Tool', 16)
        sys.exit(1)
