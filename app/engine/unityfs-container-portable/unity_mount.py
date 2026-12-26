"""Windows read-only DCU mount. The launcher owns the lifetime via stdin."""
from contextlib import contextmanager
import json
import os
from pathlib import Path
import shutil
import struct
import subprocess
import sys
import tempfile
import threading
import traceback

import pack
from unity_stream import Archive, BlockCache


ENGINE = Path(__file__).resolve().parent
NATIVE = ('unity-reader.dll', 'liblz4.dll', 'liblzma.dll')


def compile_host(folder, native=False):
    compiler = Path(os.environ['SystemRoot']) / 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
    bin_dir = Path(os.environ['ProgramFiles(x86)']) / 'WinFsp/bin'
    dll = bin_dir / 'winfsp-msil.dll'
    pack.require(dll.is_file() and (bin_dir/'winfsp-x64.dll').is_file(),
                 'Unity 流式运行需要 WinFsp x64 和 .NET Framework 4.x')
    shutil.copyfile(dll, folder/dll.name)
    if native:
        for name in NATIVE:
            shutil.copyfile(ENGINE/name, folder/name)
    binary = ENGINE/'UnityMount.exe'
    if binary.is_file() and binary.stat().st_mtime_ns >= (ENGINE/'UnityMount.cs').stat().st_mtime_ns:
        shutil.copyfile(binary, folder/'UnityMount.exe')
        return folder/'UnityMount.exe'
    shutil.copyfile(ENGINE/'UnityMount.cs', folder/'UnityMount.cs')
    subprocess.run([compiler, '/nologo', '/platform:x64', '/optimize+', '/reference:'+dll.name,
                    'UnityMount.cs'], cwd=folder, check=True, stdout=sys.stderr,
                   creationflags=subprocess.CREATE_NO_WINDOW)
    return folder/'UnityMount.exe'


def send_path(pipe, path):
    encoded = str(path).encode('utf8')
    pipe.write(struct.pack('<I', len(encoded)) + encoded)


def native_index(archive):
    # The original raw Unity LZMA codec is different from DCU XZ. Such archives
    # are served by the Python reader, which also handles exact restoration.
    header = archive.virtual_header
    if archive.wide:
        index = bytearray(struct.pack('<IIQI', 0xffffffff, len(archive.records),
                                      archive.stored[0], len(header)))
    else:
        index = bytearray(struct.pack('<III', len(archive.records), archive.stored[0], len(header)))
    index.extend(header)
    for size, packed, mode, rebuild, changes in archive.records:
        codec = (1 if archive.level == 1 else 3) if rebuild else mode
        index.extend(struct.pack('<5I', size, packed, codec, bool(rebuild), len(changes)))
        for change in changes:
            if archive.wide:
                local, ref, length = change
                index.extend(struct.pack('<IQI', local, ref, length))
            else:
                index.extend(struct.pack('<3I', *change))
    return index


class Mount:
    def __init__(self, root, data, *, direct=False):
        pack.validate_tree(root)
        self.cache = BlockCache()
        self.files = []
        for path in sorted(root.rglob('*.dcu')):
            target = path.with_suffix('')
            pack.require(data in path.parents and (target.name == 'data.unity3d' or target.suffix.lower() == '.bundle')
                         and not target.exists(), '未知归档或文件冲突：' + str(path))
            self.files.append(Archive(path, self.cache, direct=direct))
        pack.require(self.files, '找不到 Unity 差分归档')
        self.source = Path(os.path.commonpath([a.path.parent for a in self.files]))
        self.errors = 0
        self.native = (direct and all((ENGINE/name).is_file() for name in NATIVE)
                       and all(r[2] in (0, 2, 3) for a in self.files for r in a.records))
        self.native_stats = None

    def stats(self):
        if self.native_stats is not None:
            return dict(archives=len(self.files), native=True, **self.native_stats)
        active = [a for a in self.files if a.requests]
        return dict(archives=len(self.files), active=len(active), requests=sum(a.requests for a in active),
                    bytes=sum(a.bytes_read for a in active), rebuilt=sum(a.rebuilds for a in active),
                    delta_blocks=sum(len(a.delta_blocks) for a in active), cache_peak=self.cache.peak,
                    cache_hits=self.cache.hits, errors=self.errors)

    def serve(self, host):
        try:
            while True:
                request = host.stdout.read(16)
                if not request:
                    return
                index, offset, length = struct.unpack('<IQI', request)
                try:
                    data = self.files[index].read(offset, length)
                    pack.require(len(data) == length, 'Short archive read')
                except Exception:
                    self.errors += 1
                    traceback.print_exc(file=sys.stderr)
                    data = b''
                host.stdin.write(struct.pack('<I', len(data)))
                host.stdin.write(data)
                host.stdin.flush()
        except (OSError, ValueError, struct.error):
            if not host.stdin.closed:
                self.errors += 1
                traceback.print_exc(file=sys.stderr)
                host.stdin.close()

    @contextmanager
    def attach(self, mount):
        pack.require(not os.path.lexists(mount) and mount.parent.is_dir(), '挂载点需要是未占用的新路径')
        with tempfile.TemporaryDirectory(prefix='dct-unity-') as tmp:
            exe = compile_host(Path(tmp), self.native)
            with subprocess.Popen([exe], cwd=tmp, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                                  creationflags=subprocess.CREATE_NO_WINDOW) as host:
                worker = threading.Thread(target=self.serve, args=(host,), daemon=True)
                try:
                    send_path(host.stdin, mount)
                    send_path(host.stdin, self.source)
                    host.stdin.write(struct.pack('<i', -len(self.files) if self.native else len(self.files)))
                    for archive in self.files:
                        send_path(host.stdin, '\\' + str(archive.path.relative_to(self.source)))
                        host.stdin.write(struct.pack('<Q', archive.size))
                        if self.native:
                            index = native_index(archive)
                            host.stdin.write(struct.pack('<I', len(index)))
                            host.stdin.write(index)
                    host.stdin.flush()
                    pack.require(host.stdout.read(4) == b'\xff'*4, 'WinFsp 挂载失败')
                    if not self.native:
                        worker.start()
                    yield
                    pack.require(host.poll() is None and (self.native or worker.is_alive()), 'WinFsp 服务提前退出')
                finally:
                    host.stdin.close()
                    try:
                        host.wait(timeout=10)
                    except subprocess.TimeoutExpired:
                        host.kill()
                        host.wait()
                    if worker.ident is not None:
                        worker.join(timeout=5)
                if self.native:
                    keys = ('active', 'requests', 'bytes', 'rebuilt', 'delta_blocks', 'cache_peak', 'cache_hits', 'errors')
                    self.native_stats = dict(zip(keys, struct.unpack('<8Q', host.stdout.read(64))))
                    self.errors = self.native_stats['errors']
                pack.require(host.returncode == 0 and not self.errors, 'Unity 流式读取或卸载失败')


def run(root, data, dest, *, direct=False):
    """Prepare a private player tree, leaving writable files available after unmount."""
    dest = Path(dest).resolve()
    pack.require(root not in dest.parents and not os.path.lexists(dest), '请选择独立的新目录')
    session = Mount(root, data, direct=direct)
    relative = session.source.relative_to(root)
    dest.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=dest.parent, prefix='.unity-session-') as tmp:
        stage = Path(tmp)/'player'
        shutil.copytree(root, stage, ignore=lambda folder, names: [session.source.name]
                        if Path(folder) == session.source.parent else [])
        stage.rename(dest)
    with session.attach(dest/relative):
        print(json.dumps(dict(ready=True, root=str(dest), mounted=str(relative), native=session.native)), flush=True)
        sys.stdin.buffer.readline()
    print(json.dumps(session.stats()), flush=True)
