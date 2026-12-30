#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""Unity 松散资源 -> UnityFS 容器打包；可选 Crunch 纹理重编码。

默认只做容器压缩（无损、画质不变）；--crunch 才会重新编码纹理（有损、功耗上升）。
只读源目录，输出到同级新目录，绝不原地修改。
"""
import argparse
import io
import zlib
import binascii
import hashlib
import json
import lzma
import math
import os
import re
import shutil
import struct
import subprocess
import sys
import tempfile
import threading
import time
from collections import deque
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

BLOCK = 128 * 1024
VOID = {'解包内容', '重绘用', '回封补丁', 'unpacked', '备份', 'backup', 'Backup',
        'unityfs-container', '__pycache__'}

ARCHIVES = {'.rar', '.zip', '.7z', '.tar', '.gz'}
TOOL_HOME = Path(__file__).resolve().parent


def is_void(root, rel):
    """工作产物目录、以及工具自身所在目录都不进入成品。"""
    if rel.parts and rel.parts[0] in VOID:
        return True
    try:
        cand = (Path(root) / rel).resolve()
    except OSError:
        return False
    return cand == TOOL_HOME or TOOL_HOME in cand.parents


CRUNCH_HASH = '8ae949bfc3e3e4a1717dca8845ce8ed480638de68cbf1d7cbe912e99e35ce06f'
DECODERS = {10: 'decode_bc1', 12: 'decode_bc3'}

BANNER = """
================================================================
  数据无价，压缩有风险，请自行做好备份
  --------------------------------------------------------------
  本工具只读取源目录，把结果写到旁边的“新目录”，
  不会修改任何原始文件。仍建议你先自行备份整份游戏。
================================================================
"""

LZMA_WARNING = """
================================================================
  【提示】你选择了 LZMA 容器（--lzma）
  --------------------------------------------------------------
  块编码从 LZ4HC 换成 LZMA，文件更小（实测再省 20% 上下），
  但代价是：

    1. 读取资源时要现场解压，解码比 LZ4 更吃 CPU
    2. 首次加载、切场景更慢，功耗与发热高于 LZ4HC
    3. 画质完全不变（这一步是无损的）

  容器格式本身对所有 Unity 版本一致，但部分老版本/魔改
  运行库可能不认 LZMA 块，务必先在目标机器启动验证。
================================================================
"""

CRUNCH_WARNING = """
================================================================
  【严肃声明】你选择了 --crunch（纹理重新编码）
  --------------------------------------------------------------
  Crunch 把纹理存成 CRN，游戏运行时必须由 CPU 把它实时
  转码回 DXT 才能上传显卡。后果是：

    1. 游戏功耗与发热明显上升（CPU 持续参与纹理转码）
    2. 首次加载、切场景、打开图鉴时更容易卡顿
    3. 笔记本/手机模拟器上掉帧与降频概率增加
    4. 画质有损，且不同设备解码结果不完全一致

  容器压缩（默认模式）不会有以上问题。
  除非你明确需要更小的体积，否则请用默认模式。
  另外：--crunch 需要 Unity 2017.3+ 的运行时；
  换到别的游戏/版本前必须先跑通再批量。
================================================================
"""


def hr(*parts, **kw):
    kw.setdefault('flush', True)
    print(*parts, **kw)


def digest_bytes(data):
    return hashlib.sha256(data).hexdigest()


def digest_file(path):
    with Path(path).open('rb') as f:
        return hashlib.file_digest(f, 'sha256').hexdigest()


def human(n):
    return '%.2f GiB' % (n / 2**30) if n >= 2**30 else '%.1f MiB' % (n / 2**20)

def _eta(seconds):
    seconds = int(max(0, seconds))
    if seconds >= 3600:
        return '%d:%02d:%02d' % (seconds // 3600, seconds % 3600 // 60, seconds % 60)
    return '%02d:%02d' % (seconds // 60, seconds % 60)


class Progress:
    """终端进度条：按字节或按个数统计，带速度与 ETA；非终端环境降级为每 10% 一行。"""

    def __init__(self, total, label='', unit='bytes'):
        self.total = max(1, total)
        self.done = 0
        self.label = label
        self.unit = unit
        self.start = time.perf_counter()
        try:
            self.tty = sys.stdout.isatty()
        except Exception:
            self.tty = False
        self._last = 0.0
        self._last_pct = -1.0
        self._closed = False

    def _fmt(self, v):
        return human(v) if self.unit == 'bytes' else '%d' % v

    def _speed(self, v):
        return (v / 2**20) if self.unit == 'bytes' else v

    def add(self, n, label=None):
        self.done += n
        if label:
            self.label = label
        self.render()

    def render(self, force=False):
        if self._closed:
            return
        pct = min(1.0, self.done / self.total)
        now = time.perf_counter()
        elapsed = max(1e-6, now - self.start)
        speed = self.done / elapsed
        eta = (self.total - self.done) / speed if speed > 0 else 0
        if self.tty:
            if not force and now - self._last < 0.1 and pct < 1:
                return
            self._last = now
            width = 26
            filled = int(round(pct * width))
            bar = '#' * filled + '-' * (width - filled)
            line = '[%s] %5.1f%%  %s/%s  %7.1f MiB/s  ETA %s  %s' % (
                bar, pct * 100, self._fmt(self.done), self._fmt(self.total),
                self._speed(speed), _eta(eta), self.label)
            sys.stdout.write('\r' + line[:160].ljust(150))
            if pct >= 1.0:
                sys.stdout.write('\n')
                self._closed = True
            sys.stdout.flush()
        else:
            if pct >= 1.0 or pct - self._last_pct >= 0.1:
                self._last_pct = pct
                print('  %5.1f%%  %s/%s  %7.1f MiB/s  ETA %s  %s' % (
                    pct * 100, self._fmt(self.done), self._fmt(self.total),
                    self._speed(speed), _eta(eta), self.label), flush=True)
                if pct >= 1.0:
                    self._closed = True

    def finish(self):
        self.done = self.total
        self.render(force=True)




# --------------------------------------------------------------- 定位游戏
def detect(d):
    d = Path(d)
    if not d.is_dir():
        return None
    for dd in sorted(p for p in d.iterdir() if p.is_dir() and p.name.endswith('_Data')):
        if (dd / 'globalgamemanagers').is_file() or (dd / 'data.unity3d').is_file():
            if [p for p in d.glob('*.exe') if p.name.lower() != 'unitycrashhandler64.exe']:
                return d, dd
    if (d / 'data.unity3d').is_file():
        return d, d
    return None


def locate(start, up=6):
    cur = Path(start).resolve()
    if cur.is_file():
        cur = cur.parent
    if cur.name.endswith('_Data'):
        cur = cur.parent
    for _ in range(up + 1):
        hit = detect(cur)
        if hit:
            return hit
        if cur.parent == cur:
            break
        cur = cur.parent
    return None


# ------------------------------------------------------------ 资源分类
def _need(module, why):
    try:
        return __import__(module)
    except ImportError:
        raise SystemExit(
            '缺少依赖：%s（%s）\n'
            '当前 Python 是：%s\n'
            '请改用装好这些依赖的解释器，例如：\n'
            '  E:\\application\\anaconda\\python.exe pack.py ...\n'
            '或安装：pip install UnityPy lz4 numpy Pillow texture2ddecoder'
            % (module, why, sys.executable))


def is_serialized(path):
    UnityPy = _need('UnityPy', '解析 Unity 资源')
    try:
        env = UnityPy.load(path.read_bytes())
    except Exception:
        return False
    return type(env.file).__name__ == 'SerializedFile'


def classify(data):
    """返回 (pack_nodes, streams, kept_files)。pack_nodes: [(name, path, flag)]"""
    nodes, streams, kept = [], {}, []
    keep_suffix = {'.resource', '.dll', '.json', '.txt', '.config', '.info', '.dat', '.xml', '.ini'}
    skip_name = {'boot.config', 'app.info'}
    for p in sorted(data.iterdir()):
        if not p.is_file():
            continue
        if p.suffix == '.resS':
            nodes.append((p.name, p, 0))
            streams[p.name] = p.stat().st_size
            continue
        if p.suffix in keep_suffix or p.name in skip_name:
            kept.append(p)
            continue
        # The manager is required to mount a player archive. Its validated
        # SerializedFile header is enough for lossless packing, even if the
        # installed UnityPy cannot materialize that editor's object tables.
        if (p.name == 'globalgamemanagers' and _serialized_revision(p)) or is_serialized(p):
            nodes.append((p.name, p, 4))
        else:
            kept.append(p)
    for extra in sorted((data / 'Resources').glob('*')) if (data / 'Resources').is_dir() else []:
        if extra.is_file() and is_serialized(extra):
            nodes.append(('Resources/' + extra.name, extra, 4))
    nodes.sort(key=lambda x: ('globalgamemanagers' not in x[0], x[1].name))
    return nodes, streams, kept


# ------------------------------------------------------------ UnityFS 写出
def _lz4():
    return _need('lz4.block', '读写 UnityFS 分块').block


def _lzma_block(data, preset=6):
    """Unity 风格的 LZMA 块：5 字节属性头 + raw LZMA1 流。"""
    return lzma.compress(data, format=lzma.FORMAT_RAW, filters=[{
        'id': lzma.FILTER_LZMA1, 'dict_size': 1 << 23,
        'lc': 3, 'lp': 0, 'pb': 2,
        'mode': lzma.MODE_NORMAL, 'mf': lzma.MF_BT4,
        'nice_len': 273 if preset >= 9 else 123,
    }])


def _lzma_block_unpack(data):
    import UnityPy.helpers.CompressionHelper as ch
    return ch.decompress_lzma(data)


def bundle_format(version):
    """Select a new player archive, not the layout of an existing bundle."""
    match = re.fullmatch(r'([0-9]{1,4})\.([0-9]{1,3})\.([0-9]{1,4})(?:[abfpxc][0-9]+(?:c[0-9]+)?)?',
                         version if isinstance(version, str) else '')
    if not match:
        raise ValueError('无法确定 UnityFS 格式，Unity 版本异常: %r' % version)
    v = tuple(map(int, match.groups()))
    if not (v[0] == 5 and 3 <= v[1] <= 6 or 2017 <= v[0] <= 2023 or v[0] == 6000):
        raise ValueError('未支持的 Unity 播放器版本: %s' % version)
    if v < (2019, 4, 15):
        return 6
    return 7 if v < (2022, 2, 0) else 8


def _info_offset(end, fmt):
    return end if fmt == 6 else (end + 15) & ~15


def _serialized_revision(path):
    # Read the original SerializedFile metadata, not a parser's fallback version.
    with path.open('rb') as f:
        head = f.read(112)
    if len(head) < 20:
        return None
    metadata, size, fmt, offset = struct.unpack_from('>4I', head)
    if not 9 <= fmt <= 23 or head[16] not in (0, 1):
        return None
    start = 20
    if fmt >= 22:
        if len(head) < 48:
            return None
        metadata, size, offset = struct.unpack_from('>IQQ', head, 20)
        start = 48
    if size != path.stat().st_size or not start + metadata <= offset <= size:
        return None
    raw, sep, _ = head[start:start + metadata].partition(b'\0')
    if not sep or not raw.isascii():
        return None
    return raw.decode('ascii')


def player_revision(nodes, previous=None):
    files = {name: path for name, path, flag in nodes if flag == 4}
    primary = files.get('globalgamemanagers')
    revision = _serialized_revision(primary) if primary else None
    if revision in (None, '', '0.0.0'):
        # Only use other player-owned root nodes; bundled third-party assets may differ.
        choices = {_serialized_revision(path) for name, path in files.items()
                   if re.fullmatch(r'globalgamemanagers\.assets|level[0-9]+|resources\.assets|sharedassets[0-9]+\.assets', name)}
        choices -= {None, '', '0.0.0'}
        if len(choices) > 1:
            raise ValueError('序列化文件中的 Unity 版本不一致，已停止打包。')
        revision = next(iter(choices), previous)
    if not revision:
        raise ValueError('无法读取 Unity 播放器版本，请检查 globalgamemanagers 和游戏资源。')
    fmt = bundle_format(revision)
    hr('Unity %s → 主容器 v%d（%s）' % (revision, fmt, '紧接头部' if fmt == 6 else '头后 16 字节对齐'))
    return revision


def build_bundle(nodes, out_path, version, level=9, codec='lz4hc', progress=None, *,
                 delta_source=False, workers=8, store_raw=(), block_size=None):
    """nodes: [(name, Path, flag)] -> UnityFS v6/v7/v8。
    codec: 'lz4hc'（默认，128 KiB 块）或 'lzma'（4 MiB 块，更小但解码更慢）。
    """
    lz4 = _lz4()
    block = block_size or (BLOCK if codec == 'lz4hc' else 4 * 1024 * 1024)
    if not 0 < block <= 4 * 1024 * 1024:
        raise ValueError('UnityFS block size must be between 1 byte and 4 MiB')

    def pack(b):
        if codec == 'lzma':
            import struct as _s
            z = b'\x5d' + _s.pack('<I', 1 << 23) + _lzma_block(b)
            return z, 1
        z = lz4.compress(b, mode='high_compression', compression=level, store_size=False)
        return z, 3

    fmt = bundle_format(version)
    header = b'UnityFS\0' + struct.pack('>I', fmt) + b'5.x.x\x00' + version.encode() + b'\x00'
    table, entries = [], []
    raw_offset = 0
    bar = progress or Progress(sum(n[1].stat().st_size for n in nodes), '打包中')
    with tempfile.TemporaryFile(dir=Path(out_path).parent) as data, ThreadPoolExecutor(max_workers=workers) as pool:
        # Fill idle workers across node boundaries while preserving both the
        # original block order and the per-node block cuts used by verify_bundle.
        pending = deque()

        def flush_one():
            name, raw, job = pending.popleft()
            packed, code = job.result() if job else (raw, 0)
            if not delta_source and len(packed) >= len(raw):
                packed, code = raw, 0
            table.append((len(raw), len(packed), code))
            data.write(packed)
            bar.add(len(raw), name)

        for name, src, flag in nodes:
            size = src.stat().st_size
            entries.append((raw_offset, size, flag, name))
            raw_offset += size
            with src.open('rb') as f:
                while raw := f.read(block):
                    job = None if name in store_raw else pool.submit(pack, raw)
                    pending.append((name, raw, job))
                    if len(pending) >= 32:
                        flush_one()
        while pending:
            flush_one()
        bar.finish()
        info = b'\0' * 16 + struct.pack('>I', len(table))
        info += b''.join(struct.pack('>IIH', *t) for t in table)
        info += struct.pack('>I', len(entries))
        info += b''.join(struct.pack('>QQI', o, n, k) + s.encode() + b'\0' for o, n, k, s in entries)
        zinfo = lz4.compress(info, store_size=False)
        align = _info_offset(len(header) + 20, fmt)
        total = align + len(zinfo) + data.tell()
        with Path(out_path).open('xb') as out:
            out.write((header + struct.pack('>QIII', total, len(zinfo), len(info), 0x42)).ljust(align, b'\0'))
            out.write(zinfo)
            data.seek(0)
            shutil.copyfileobj(data, out, 1 << 20)


def _cstr(f):
    out = bytearray()
    while True:
        b = f.read(1)
        if b in (b'\x00', b''):
            return out.decode('utf-8', 'replace')
        out += b


def verify_bundle(path, nodes, progress=None):
    """逐节点解压并比对源文件 SHA-256；同时校验块表与目录一致性。"""
    lz4 = _lz4()
    with Path(path).open('rb') as f:
        assert _cstr(f) == 'UnityFS', '签名错误'
        fmt, = struct.unpack('>I', f.read(4))
        _cstr(f)
        version = _cstr(f)
        if fmt != bundle_format(version):
            raise ValueError('UnityFS 格式与播放器版本不匹配')
        total, zlen, dlen, flags = struct.unpack('>QIII', f.read(20))
        assert total == Path(path).stat().st_size and flags == 0x42, '头部不一致'
        f.seek(_info_offset(f.tell(), fmt))
        info = lz4.decompress(f.read(zlen), uncompressed_size=dlen)
        cnt, = struct.unpack_from('>I', info, 16)
        table = iter(struct.iter_unpack('>IIH', info[20:20 + 10 * cnt]))
        pos = 20 + 10 * cnt
        assert struct.unpack_from('>I', info, pos)[0] == len(nodes), '节点数不一致'
        pos += 4
        offset = 0
        bar = progress or Progress(sum(n[1].stat().st_size for n in nodes), '校验中')
        for name, src, flag in nodes:
            o, n, k = struct.unpack_from('>QQI', info, pos)
            end = info.index(b'\0', pos + 20)
            assert info[pos + 20:end].decode() == name, '节点名不一致'
            assert (o, n, k) == (offset, src.stat().st_size, flag), '节点布局不一致 %s' % name
            pos = end + 1
            offset += n
            sha, left = hashlib.sha256(), n
            while left:
                a, b, c = next(table)
                assert 0 < a <= left and c in (0, 1, 3), '块表异常'
                raw = f.read(b)
                if c == 3:
                    raw = lz4.decompress(raw, uncompressed_size=a)
                elif c == 1:
                    raw = _lzma_block_unpack(raw)
                assert len(raw) == a, '块长度异常'
                sha.update(raw)
                left -= a
                bar.add(a, '校验 ' + name)
            assert sha.hexdigest() == digest_file(src), '内容不一致: %s' % name
        assert pos == len(info) and next(table, None) is None and f.tell() == total
        bar.finish()


# ---------------------------------------------------------------- Crunch
def find_crunch(explicit):
    if explicit:
        p = Path(explicit)
        assert p.is_file(), '找不到 crunch_x64.exe: %s' % explicit
        return p
    here = Path(__file__).resolve().parent
    # 只做有界查找：不做整盘 rglob，避免在超大目录里卡住
    direct = [here / 'crunch_x64.exe', here / 'crunch' / 'crunch_x64.exe',
              here.parent / 'crunch_x64.exe', here.parent / 'crunch' / 'crunch_x64.exe']
    for c in direct:
        if c.is_file():
            return c
    for base in (here, here.parent):
        try:
            for p in base.glob('*/crunch_x64.exe'):
                return p
        except OSError:
            pass
    return None


def unity_marker(blob):
    """Unity 2021+ 播放器要求 CRN 头 userdata0 == 1，否则报 older version of Crunch。"""
    assert blob[:2] == b'Hx'
    head = int.from_bytes(blob[2:4], 'big')
    assert 74 <= head < len(blob) == int.from_bytes(blob[6:10], 'big')
    crc = lambda d: (binascii.crc_hqx(d, 0xffff) ^ 0xffff).to_bytes(2, 'big')
    assert crc(blob[6:head]) == blob[4:6] and crc(blob[head:]) == blob[10:12]
    out = bytearray(blob)
    out[25:29] = b'\0\0\0\x01'
    out[4:6] = crc(bytes(out[6:head]))
    return bytes(out)


def _pixels(raw, fmt, w, h):
    import numpy as np
    import texture2ddecoder as dec
    if fmt in DECODERS:
        buf = getattr(dec, DECODERS[fmt])(raw, w, h)
        return np.frombuffer(buf, dtype=np.uint8).reshape(h, w, 4)[:, :, [2, 1, 0, 3]]
    if fmt == 4:
        return np.frombuffer(raw, dtype=np.uint8).reshape(h, w, 4)
    out = np.empty((h, w, 4), dtype=np.uint8)
    out[:, :, :3] = np.frombuffer(raw, dtype=np.uint8).reshape(h, w, 3)
    out[:, :, 3] = 255
    return out


def _score(src, dec):
    import numpy as np
    mask = (src[:, :, 3] > 0) | (dec[:, :, 3] > 0)
    if not mask.any():
        return 99.0, 99.0, 99.0, 0.0
    x, y = src[mask].astype(np.float32), dec[mask].astype(np.float32)
    xa, ya = x[:, 3:4] / 255, y[:, 3:4] / 255
    black = x[:, :3] * xa - y[:, :3] * ya
    white = black - (xa - ya) * 255
    worst = np.maximum(np.mean(black ** 2, axis=0), np.mean(white ** 2, axis=0))
    edge = np.maximum(np.max(np.abs(black), axis=1), np.max(np.abs(white), axis=1))
    db = float(np.mean((x[:, 3] - y[:, 3]) ** 2))
    psnr = lambda e: 99.0 if e == 0 else 10 * math.log10(255 ** 2 / e)
    return psnr(float(np.mean(worst))), psnr(float(np.max(worst))), psnr(db), float(np.quantile(edge, 0.99))


def _probe_with_copy(dirpath, exe):
    """把编码器复制到目录里再试写。

    有些机器的安全策略只允许「非原位置的副本」写文件：
    实测原目录里的 crunch_x64.exe 在任何位置都 Failed opening file，
    而同一份文件的副本放在普通目录里就能正常写。
    """
    d = Path(dirpath)
    if not d.is_dir():
        return False
    tmp = Path(tempfile.mkdtemp(prefix='crunchprobe_', dir=d))
    try:
        local = tmp / 'crunch_x64.exe'
        shutil.copy2(exe, local)
        import numpy as np
        from PIL import Image
        Image.fromarray(np.zeros((16, 16, 4), np.uint8)).save(tmp / 'p.tga')
        run = subprocess.run([str(local), '-file', 'p.tga', '-out', 'p.crn',
                              '-fileformat', 'crn', '-dxt5', '-quality', '1',
                              '-mipMode', 'None', '-helperThreads', '1', '-noprogress'],
                             cwd=tmp, stdout=subprocess.DEVNULL,
                             stderr=subprocess.DEVNULL, timeout=120)
        return run.returncode == 0 and (tmp / 'p.crn').is_file()
    except Exception:
        return False
    finally:
        shutil.rmtree(tmp, ignore_errors=True)




def make_stage(dest):
    """在目标旁边建临时目录；某些安全策略会禁止特定二进制写入游戏目录，逐级降级。"""
    if os.environ.get('DIFFCUT_STAGE') == str(dest.parent):
        # Launcher jobs own this tree. A cancelled build must not leave a fallback elsewhere.
        return Path(tempfile.mkdtemp(prefix='build-', dir=dest.parent))
    trials = [dest.parent,
              Path(__file__).resolve().parent,
              Path(os.environ.get('TEMP', str(Path.home()))),
              Path.home()]
    errors = []
    for base in trials:
        try:
            if not base.is_dir():
                continue
            path = Path(tempfile.mkdtemp(prefix=dest.name + '.building-', dir=base))
            if base != dest.parent:
                hr('!! 注意：无法在 %s 下创建目录（被安全策略拒绝）' % dest.parent)
                hr('   改在 %s 下工作，完成后会搬回目标位置。' % base)
            return path
        except OSError as exc:
            errors.append('%s: %s' % (base, exc))
    raise SystemExit(
        '无法创建任何临时工作目录：\n  ' + '\n  '.join(errors) +
        '\n\n若这里出现「拒绝访问」，说明当前 python.exe 被安全策略限制写入该位置；\n'
        '请改用系统安装的 Python，或把游戏/工具移到允许写入的目录。')


def publish_stage(stage, dest):
    """把成品搬到最终位置：同盘用原子改名，跨盘退化为复制。"""
    try:
        Path(stage).rename(dest)
        return
    except OSError:
        pass
    hr('   跨盘或权限受限，改为复制到目标位置…')
    try:
        shutil.copytree(stage, dest)
    except OSError as exc:
        raise SystemExit(
            '无法把成品写入 %s（%s）。\n'
            '常见原因：该目录被安全软件/受控文件夹访问限制，或当前 python.exe 未被信任。\n'
            '办法：把游戏移到普通目录，或改用系统安装的 Python 运行本脚本。\n'
            '当前成品仍保留在：%s' % (dest, exc, stage))
    shutil.rmtree(stage, ignore_errors=True)


def choose_scratch(root, exe, explicit=None):
    """挑一个能把编码器副本写进去的目录。"""
    if explicit:
        p = Path(explicit)
        if not _probe_with_copy(p, exe):
            raise SystemExit('--scratch 指定的目录仍无法写入：%s\n'
                             '请换一个普通目录（例如工作盘上的空文件夹）。' % p)
        return p
    cands = [os.environ.get('UNITYFS_CRUNCH_SCRATCH'),
             root.parent,
             Path(__file__).resolve().parent,
             Path(os.environ.get('USERPROFILE', 'C:/')),
             Path(os.environ.get('LOCALAPPDATA', 'C:/')),
             Path(tempfile.gettempdir()),
             Path('C:/Windows/Temp')]
    seen = set()
    for c in cands:
        if not c:
            continue
        try:
            key = str(Path(c).resolve()).lower()
        except OSError:
            continue
        if key in seen:
            continue
        seen.add(key)
        if _probe_with_copy(c, exe):
            return Path(c)
    return None


def crunch_plan(data, nodes):
    """找出可重编码的纹理区域，并判定哪些流可以安全重排。"""
    import UnityPy
    regions = {}      # (stream, off, size) -> task
    file_of = {}      # stream -> set(serialized files)
    bad_files = set()
    for name, path, flag in nodes:
        if flag != 4:
            continue
        env = UnityPy.load(path.read_bytes())
        for obj in env.objects:
            if obj.type.name != 'Texture2D':
                continue
            try:
                d = obj.read()
            except Exception:
                bad_files.add(name)
                continue
            sd = getattr(d, 'm_StreamData', None)
            size = int(getattr(sd, 'size', 0) or 0) if sd is not None else 0
            if not size:
                continue
            stream = Path(str(sd.path)).name
            if stream not in [n for n, _, f in nodes if f == 0]:
                continue
            file_of.setdefault(stream, set()).add(name)
            key = (stream, int(sd.offset), size)
            t = regions.get(key)
            if t is None:
                t = regions[key] = {'stream': stream, 'offset': int(sd.offset), 'size': size,
                                    'w': int(d.m_Width), 'h': int(d.m_Height),
                                    'fmt': int(d.m_TextureFormat), 'mip': max(1, int(getattr(d, 'm_MipCount', 1) or 1)),
                                    'refs': []}
            t['refs'].append((name, obj.path_id))
    unsafe = {s for s, fs in file_of.items() if fs & bad_files}
    return regions, unsafe, bad_files


def crunch_encode(tasks, data, stream_sizes, work, exe, quality, threads, limit):
    import texture2ddecoder as dec
    from PIL import Image
    out = work / 'crn'
    out.mkdir(exist_ok=True)
    todo = [t for t in tasks if eligible(t)]
    if limit:
        todo = todo[:limit]
    hr('    候选纹理 %d 张（跳过多 mip/超大/已 Crunch）' % len(todo))

    def one(item):
        idx, t = item
        with (data / t['stream']).open('rb') as f:
            f.seek(t['offset'])
            raw = f.read(t['size'])
        src = _pixels(raw, t['fmt'], t['w'], t['h'])
        fmt = 28 if bool((src[:, :, 3] == 255).all()) else 29
        tga = out / ('%05d.tga' % idx)
        crn = out / ('%05d.raw.crn' % idx)
        keep = out / ('%05d.crn' % idx)
        try:
            Image.fromarray(src).save(tga)
            cmd = [str(exe), '-file', tga.name, '-out', crn.name, '-fileformat', 'crn',
                   '-dxt1' if fmt == 28 else '-dxt5', '-quality', str(quality),
                   '-mipMode', 'None', '-helperThreads', '1', '-noprogress']
            run = subprocess.run(cmd, cwd=out, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=300)
            if run.returncode:
                raise RuntimeError(run.stdout[-400:].decode('ascii', 'replace'))
            blob = unity_marker(crn.read_bytes())
            blocks = dec.unpack_unity_crunch(blob)
            assert len(blocks) == t['w'] * t['h'] // (2 if fmt == 28 else 1), '解码长度异常'
            decoded = _pixels(blocks, 10 if fmt == 28 else 12, t['w'], t['h'])
            rgb, channel, alpha, edge = _score(src, decoded)
            n = len(blob)
            floor = 40.0 if t['fmt'] in DECODERS else 37.0
            accept = (rgb >= floor and channel >= floor - 3 and alpha >= 40.0
                      and edge <= 19.0 and n + 4096 < t['size'] * 0.90)
            if accept:
                keep.write_bytes(blob)
        finally:
            tga.unlink(missing_ok=True)
            crn.unlink(missing_ok=True)
        return dict(t, crn=keep if accept else None, nbytes=n, fmt_out=fmt,
                    rgb=rgb, alpha=alpha, edge=edge, accept=accept)

    results = []
    bar = Progress(len(todo), '编码纹理', unit='count')
    with ThreadPoolExecutor(max_workers=threads) as pool:
        for i, r in enumerate(pool.map(one, enumerate(todo)), 1):
            results.append(r)
            bar.add(1, '第 %d/%d 张' % (i, len(todo)))
    bar.finish()
    good = [r for r in results if r['accept']]
    hr('    通过画质门槛 %d 张，节省 %s'
       % (len(good), human(sum(r['size'] - r['nbytes'] for r in good))))
    return good


def eligible(t):
    w, h = t['w'], t['h']
    return (t['fmt'] in (3, 4, 10, 12) and t['mip'] == 1
            and w % 4 == 0 and h % 4 == 0 and 4 <= min(w, h) and max(w, h) <= 4096
            and t['size'] >= 32768)


def rewrite_streams(data, regions, unsafe, out_dir):
    """按新布局写出流文件，返回 {stream: [row, ...]}，row 含新旧偏移与输出格式。"""
    layout = {}
    for stream in sorted({t['stream'] for t in regions.values()}):
        if stream in unsafe:
            hr('    跳过（有无法解析的对象）: %s' % stream)
            continue
        total = (data / stream).stat().st_size
        items = sorted((t for t in regions.values() if t['stream'] == stream), key=lambda x: x['offset'])
        cursor, ok = 0, True
        with (data / stream).open('rb') as f:
            for t in items:
                if t['offset'] < cursor:
                    raise RuntimeError('流区间重叠: %s @%d' % (stream, t['offset']))
                if t['offset'] > cursor:
                    f.seek(cursor)
                    if f.read(t['offset'] - cursor).strip(b'\0'):
                        hr('    跳过（存在未知数据）: %s' % stream)
                        ok = False
                        break
                cursor = t['offset'] + t['size']
            if ok and cursor < total:
                f.seek(cursor)
                if f.read().strip(b'\0'):
                    hr('    跳过（尾部有未知数据）: %s' % stream)
                    ok = False
        if not ok:
            continue
        rows, offset = [], 0
        for t in items:
            offset = (offset + 3) // 4 * 4
            src_crn = t.get('crn')
            size = src_crn.stat().st_size if src_crn is not None else t['size']
            rows.append({'old_off': t['offset'], 'old_size': t['size'],
                         'new_off': offset, 'new_size': size,
                         'fmt_out': t.get('fmt_out'), 'is_crn': src_crn is not None})
            offset += size
        out = out_dir / stream
        with out.open('xb') as w, (data / stream).open('rb') as src:
            for row, t in zip(rows, items):
                w.write(b'\0' * (row['new_off'] - w.tell()))
                if row['is_crn']:
                    with t['crn'].open('rb') as cf:
                        shutil.copyfileobj(cf, w, 1 << 20)
                else:
                    src.seek(row['old_off'])
                    w.write(src.read(row['old_size']))
        layout[stream] = rows
    return layout


def patch_assets(data, nodes, layout, out_dir):
    """改写 Texture2D 的格式/长度/流偏移，等长覆写对象字节。"""
    import UnityPy
    targets = {}
    for stream, rows in layout.items():
        for row in rows:
            targets[(stream, row['old_off'], row['old_size'])] = row
    changed = 0
    for name, path, flag in nodes:
        if flag != 4:
            continue
        raw = path.read_bytes()
        env = UnityPy.load(raw)
        patched = bytearray(raw)
        touched = False
        for obj in env.objects:
            if obj.type.name != 'Texture2D':
                continue
            try:
                d = obj.read()
            except Exception:
                continue
            sd = getattr(d, 'm_StreamData', None)
            size = int(getattr(sd, 'size', 0) or 0) if sd is not None else 0
            if not size:
                continue
            row = targets.get((Path(str(sd.path)).name, int(sd.offset), size))
            if row is None:
                continue
            d.m_StreamData.offset = row['new_off']
            d.m_StreamData.size = row['new_size']
            if row['is_crn']:
                assert row['fmt_out'] in (28, 29), '缺少输出格式'
                d.m_TextureFormat = row['fmt_out']
                d.m_CompleteImageSize = row['new_size']
            blob = obj.save_typetree(d)
            assert len(blob) == obj.byte_size, '对象长度变化: %s' % name
            patched[obj.byte_start:obj.byte_start + len(blob)] = blob
            touched = True
            changed += 1
        target = out_dir / name
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_bytes(bytes(patched) if touched else raw)
        if not touched:
            assert digest_file(target) == digest_file(path)
    return changed


# ---------------------------------------------------------------- 主流程
def estimate(nodes, workers=6):
    lz4 = _lz4()

    def encoded_size(part):
        return len(lz4.compress(part, mode='high_compression', compression=9, store_size=False))

    packed = 0
    with ThreadPoolExecutor(max_workers=workers) as pool:
        for name, src, flag in nodes:
            size = src.stat().st_size
            take = min(size, 48 * 1024 * 1024)
            with src.open('rb') as f:
                f.seek((size - take) // 2 // BLOCK * BLOCK)
                sample = memoryview(f.read(take))
            # Limit queued views to one sample (at most 384 blocks).
            parts = (sample[i:i + BLOCK] for i in range(0, len(sample), BLOCK))
            n = sum(pool.map(encoded_size, parts))
            packed += size * n / max(1, len(sample))
    return int(packed)



MENU = """
================================================================
  请选择压缩方式
----------------------------------------------------------------
  1) LZ4HC 容器 ......... 无损，体积中等，加载最快（默认，推荐）
  2) LZMA  容器 ......... 无损，体积更小，加载更慢、功耗更高
  3) LZ4HC + Crunch ..... 有损，体积小，游戏功耗上升
  4) LZMA  + Crunch ..... 有损，体积最小，功耗最高、加载最慢
  5) 只检测，不打包 ..... 显示目录与体积预估
  0) 退出
================================================================
"""

MODE_FLAGS = {'1': [], '2': ['--lzma'], '3': ['--crunch'],
              '4': ['--lzma', '--crunch'], '5': ['--dry-run']}


def choose_mode_interactive():
    print(MENU)
    while True:
        try:
            answer = input('请输入 [0-5] 然后回车: ').strip()
        except EOFError:
            return None
        if answer == '0':
            return None
        if answer in MODE_FLAGS:
            return answer
        print('无效选择，请重新输入。')


def expand_argv(argv):
    """支持 `pack.py 2 --yes` 这种数字模式，也支持不带参数时出菜单。"""
    if len(argv) > 1 and argv[1] in MODE_FLAGS:
        return [argv[0]] + MODE_FLAGS[argv[1]] + argv[2:]
    if len(argv) == 1:
        try:
            if not sys.stdin.isatty():
                return argv
        except Exception:
            return argv
        chosen = choose_mode_interactive()
        if chosen is None:
            raise SystemExit(0)
        return [argv[0]] + MODE_FLAGS[chosen]
    return argv


def require(ok, why):
    if not ok:
        raise ValueError(why)


def catalog_index(data):
    """Read only local binary v2 request options, following typed references."""
    magic, version, keys = struct.unpack_from('<III', data)
    require(magic == 0x0de38942 and version == 2 and len(data) <= 128 << 20, '不支持的目录头')
    null = 0xffffffff
    view = memoryview(data)
    budget = 2 * len(data)

    def field(off, stride):
        nonlocal budget
        require(36 <= off <= len(data), '无效的目录偏移')
        size, = struct.unpack_from('<I', data, off - 4)
        require(not size % stride and off + size <= len(data), '目录字段越界')
        budget -= size + 4
        require(budget >= 0, '目录引用过多')
        return view[off:off + size]

    def text(encoded, sep=None):
        off = encoded & 0x3fffffff
        if sep and encoded & 0x40000000:
            parts = []
            while off != null:
                require(len(parts) < 128, '目录字符串链过长')
                item, off = struct.unpack_from('<II', data, off)
                parts.append(text(item))
            return sep.join(reversed(parts))
        raw = field(off, 1)
        require(len(raw) <= 32768, '目录字符串过长')
        return bytes(raw).decode('utf-16le' if encoded & 0x80000000 else 'ascii')

    arrays, seen, records, options = set(), set(), {}, set()
    # Repeated asset keys can reference the same location or dependency list.
    pending = [a for _, a in struct.iter_unpack('<II', field(keys, 8))]
    while pending:
        array = pending.pop()
        if array == null or array in arrays:
            continue
        arrays.add(array)
        for loc, in struct.iter_unpack('<I', field(array, 4)):
            if loc in seen:
                continue
            seen.add(loc)
            _, path, provider, deps, _, obj, _ = struct.unpack_from('<7I', data, loc)
            pending.append(deps)
            if obj == null:
                continue
            typ, opt = struct.unpack_from('<II', data, obj)
            asm, cls = struct.unpack_from('<II', data, typ)
            if text(cls, '.') != 'UnityEngine.ResourceManagement.ResourceProviders.AssetBundleRequestOptions':
                continue
            require(text(asm, '.').split(',')[0] == 'Unity.ResourceManager', '未知的请求类型')
            require(opt >= 32 and opt not in options, '共用的请求记录')
            options.add(opt)
            _, _, crc, size, common = struct.unpack_from('<5I', data, opt)
            flags, = struct.unpack_from('<I', data, common + 4)
            key = text(path, '/').replace('\\', '/')
            require(key not in records, '重复的 Bundle ID')
            records[key] = (opt + 12, crc, size, text(provider, '.'), bool(flags & 8))
    require(records, '没有 Bundle 记录')
    return records


# Block-preserving UnityFS reader adapted from unityfs-container/bundle_crc.py (MIT).
def decode_block(buf, size, mode):
    require(0 < size <= 256 << 20 and 0 < len(buf) <= 256 << 20, '分块大小越界')
    if mode == 0:
        raw = buf
    elif mode in (2, 3):
        raw = _lz4().decompress(buf, uncompressed_size=size)
    elif mode == 1:
        props, dictionary = struct.unpack_from('<BI', buf)
        require(props < 225 and 4096 <= dictionary <= 128 << 20, '无效 LZMA 参数')
        dec = lzma.LZMADecompressor(format=lzma.FORMAT_RAW, filters=[dict(
            id=lzma.FILTER_LZMA1, dict_size=dictionary, lc=props%9, lp=props//9%5, pb=props//45)])
        raw = dec.decompress(buf[5:], max_length=size+1)
        require(not dec.unused_data, 'LZMA 块尾异常')
    else:
        raise ValueError('不支持的压缩格式')
    require(len(raw) == size, '解压长度不符')
    return raw


def bundle_header(f, *, archived_tail=None, parsed_nodes=None):
    def string(stream):
        raw = bytearray()
        for _ in range(4096):
            b = stream.read(1)
            if b == b'\0':
                return bytes(raw)
            if not b:
                break
            raw.extend(b)
        raise ValueError('无效字符串')

    total = f.seek(0, 2)
    f.seek(0)
    require(f.read(8) == b'UnityFS\0', '非 UnityFS')
    fmt, = struct.unpack('>I', f.read(4))
    require(fmt in (6, 7, 8), '不支持的 UnityFS 版本')
    string(f)
    revision = string(f)
    match = re.match(rb'^(\d+)\.(\d+)\.(\d+)', revision)
    v = tuple(map(int, match.groups())) if match else (0, 0, 0)
    pos = f.tell()
    f.seek(0)
    prefix = f.read(pos)
    length, packed, size, flags = struct.unpack('>QIII', f.read(20))
    # A DCU retains the original UnityFS header and optional trailing index.
    # The caller checks every compressed length against the original block map.
    if archived_tail is not None:
        total = length
        require(len(archived_tail) == (packed if flags & 0x80 else 0), '归档尾部异常')
    require(total == length and 0 < packed <= min(total, 64 << 20), '文件长度异常')
    require(flags & 0x40 and not flags & ~0x2ff, '不支持的布局或加密包')
    if flags & 0x200:
        minimum = {2020: (2020, 3, 34), 2021: (2021, 3, 2), 2022: (2022, 1, 1)}
        require(v >= minimum.get(v[0], (2023, 0, 0)) or (fmt == 8 and revision == b'0.0.0'), '不支持的旧版标记')
    base = f.tell()
    if fmt >= 7 or (v[0] == 2019 and v >= (2019, 4, 15)):
        base = (base + 15) & ~15
    tail = bool(flags & 0x80)
    if tail and archived_tail is not None:
        index = archived_tail
    else:
        f.seek(total-packed if tail else base)
        index = f.read(packed)
    info = io.BytesIO(decode_block(index, size, flags & 63))
    start = base if tail else base + packed
    if flags & 0x200:
        start = (start+15) & ~15
    info.seek(16)
    count, = struct.unpack('>I', info.read(4))
    require(0 < count <= min(1000000, (size-24)//10), '分块数量异常')
    blocks = list(struct.iter_unpack('>IIH', info.read(count*10)))
    require(all(0 < c <= 256 << 20 and not k & ~0x7f for _,c,k in blocks), '无效块')
    require(start+sum(c for _,c,_ in blocks) == total-(packed if tail else 0), '块边界异常')
    directory = info.getvalue()[info.tell():]
    n, = struct.unpack('>I', info.read(4))
    require(0 < n <= 100000, '节点数量异常')
    nodes = []
    for _ in range(n):
        offset, length, kind = struct.unpack('>QQI', info.read(20))
        nodes.append((offset, length, kind, string(info)))
    end = 0
    for offset, length, _, _ in sorted(nodes):
        require(offset >= end, '节点重叠')
        end = offset + length
    require(not info.read(1) and end <= sum(u for u,_,_ in blocks), '目录越界')
    require(len({x[3] for x in nodes}) == n, '重复节点')
    if parsed_nodes is not None:
        parsed_nodes.extend(nodes)
    f.seek(start)
    return prefix, blocks, directory, flags & 0x200, base


class PreserveHIDC(ValueError):
    """A native delta stream must stay in its original UnityFS container."""


def check_hidc(raw, previous=b''):
    # The 24-byte TextAsset header can straddle two consecutive UnityFS blocks.
    boundary = previous + raw[:23]
    for data in (boundary, raw):
        pos = data.find(b'HIDC')
        while 0 <= pos <= len(data) - 24:
            version, width, height, first, count = struct.unpack_from('<5i', data, pos + 4)
            if 0 < version <= 255 and 0 < width <= 65536 and 0 < height <= 65536 and first >= 0 and count > 0:
                raise PreserveHIDC('检测到 HIDC 原生差分，整包保留')
            pos = data.find(b'HIDC', pos + 1)
    return raw[-23:] if len(raw) >= 23 else boundary[-23:]


def encode_bundle_part(part, codec, flags):
    if codec == 'lz4hc':
        blob = _lz4().compress(part, mode='high_compression', compression=10, store_size=False)
        mode = 3
    elif codec == 'lzma':
        # No match can reach beyond this independent UnityFS block.
        filters = [dict(id=lzma.FILTER_LZMA1, preset=6, dict_size=BLOCK)]
        alone = lzma.compress(part, format=lzma.FORMAT_ALONE, filters=filters)
        blob, mode = alone[:5] + alone[13:], 1
    else:
        raise ValueError('未知压缩模式')
    if len(blob) >= len(part):
        blob, mode = part, 0
    return struct.pack('>IIH', len(part), len(blob), mode | (flags & 64)), blob


def scan_bundle(path, output=None, codec='lz4hc', *, block_pool=None, on_encoded=None):
    # CRC includes padding and all streams; verify both the content and node table.
    crc, digest, entries = 0, hashlib.sha256(), []
    lz4 = _lz4()
    with path.open('rb') as f, tempfile.SpooledTemporaryFile(max_size=8<<20, dir=output.parent if output else None) as tmp:
        prefix, blocks, directory, padding, base = bundle_header(f)
        pending = deque()

        def write_part(result):
            entry, blob = result
            entries.append(entry)
            tmp.write(blob)
            if on_encoded is not None:
                on_encoded(struct.unpack_from('>I', entry)[0])

        previous = b''
        for u,c,k in blocks:
            buf = f.read(c)
            require(len(buf)==c, '读取不完整')
            raw = decode_block(buf, u, k & 63)
            crc = zlib.crc32(raw, crc)
            digest.update(raw)
            if not output:
                continue
            previous = check_hidc(raw, previous)
            for i in range(0, u, BLOCK):
                part = raw[i:i+BLOCK]
                if block_pool is None:
                    write_part(encode_bundle_part(part, codec, k))
                else:
                    pending.append(block_pool.submit(encode_bundle_part, part, codec, k))
                    if len(pending) >= 32:
                        write_part(pending.popleft().result())
        while pending:
            write_part(pending.popleft().result())
        if output:
            table = bytes(16)+struct.pack('>I',len(entries))+b''.join(entries)+directory
            packed = lz4.compress(table,store_size=False)
            start = base + len(packed)
            if padding:
                start = (start + 15) & ~15
            with output.open('xb') as out:
                out.write(prefix+struct.pack('>QIII',start+tmp.tell(),len(packed),len(table),0x42 | padding))
                out.write(bytes(base-out.tell()))
                out.write(packed)
                out.write(bytes(start-out.tell()))
                tmp.seek(0)
                shutil.copyfileobj(tmp,out)
    return crc, digest.digest(), prefix, directory


def validate_tree(root):
    import stat
    for folder, dirs, files in os.walk(root, onerror=lambda err: (_ for _ in ()).throw(err)):
        for name in dirs + files:
            path = Path(folder) / name
            attrs = path.lstat()
            require(not stat.S_ISLNK(attrs.st_mode) and not getattr(attrs, 'st_file_attributes', 0) & 0x400,
                    '游戏目录含链接，停止打包：' + str(path))


def bundle_files(data):
    return sorted(p for p in data.rglob('*') if p.suffix.lower() == '.bundle' and p.is_file())


def report_bundles(data):
    files = bundle_files(data)
    hr('外部 Bundle：%d 个，原大小 %s；预估按原大小计，正式处理时核验。' %
       (len(files), human(sum(p.stat().st_size for p in files))))


def needs_fast_codec(path):
    with path.open('rb') as stream:
        return any((flags & 63) == 1 for _, _, flags in bundle_header(stream)[1])


def process_bundles(data, codec, *, delta_sizes=None, block_pool=None, prefer_delta=None, fast_load=False):
    """Only called on a private staged copy. Never replace input paths."""
    catalogues, tasks, skipped = {}, [], {}
    plain_sizes = {}
    selected = 0
    prefix = '{UnityEngine.AddressableAssets.Addressables.RuntimePath}/'
    provider = 'UnityEngine.ResourceManagement.ResourceProviders.AssetBundleProvider'
    errors = (ValueError, struct.error, lzma.LZMAError, _lz4().LZ4BlockError)

    def skip(path, reason):
        name = path.relative_to(data).as_posix()
        skipped[name] = reason
        hr('  保留原包 %s：%s' % (name, reason))

    for path in bundle_files(data):
        if fast_load:
            try:
                if not needs_fast_codec(path):
                    continue
            except errors as exc:
                skip(path, str(exc))
                continue
        record = owner = None
        for folder in path.parents:
            cat = folder / 'catalog.bin'
            if cat.is_file() or (folder / 'catalog.json').is_file() or folder == data / 'StreamingAssets' / 'aa':
                owner = folder
                break
            if folder == data:
                break
        if owner:
            if owner not in catalogues:
                raw, records = bytearray(), {}
                if cat.is_file() and cat.stat().st_size <= 128 << 20 and not (owner / 'catalog.json').exists():
                    raw = bytearray(cat.read_bytes())
                    try:
                        records = catalog_index(raw)
                    except (ValueError, struct.error) as exc:
                        hr('无法识别 %s：%s' % (cat, exc))
                catalogues[owner] = raw, records
            key = prefix + path.relative_to(owner).as_posix()
            record = catalogues[owner][1].get(key)
            if not record or not record[1] or record[3] != provider or record[4]:
                if prefer_delta and prefer_delta(path, False):
                    selected += 1
                else:
                    skip(path, '无可验证的本地 CRC 记录')
                continue
        tasks.append((path, owner, record))

    # pool.map commits results in catalogue order. Report completed blocks
    # separately so a single large first file cannot hide other workers.
    progress_lock = threading.Lock()
    last_report = time.monotonic()
    encoded = 0

    def on_encoded(size):
        nonlocal encoded, last_report
        with progress_lock:
            encoded += size
            now = time.monotonic()
            if now - last_report >= 2:
                last_report = now
                hr('  外部 Bundle 试压中：已编码 %s 原始数据' % human(encoded))

    def build(task):
        path, owner, record = task
        with tempfile.TemporaryDirectory(dir=path.parent, prefix='.bundle-') as tmp:
            dest = Path(tmp) / 'new'
            try:
                decoded = scan_bundle(path, dest, codec, block_pool=block_pool, on_encoded=on_encoded)
                if record and decoded[0] != record[1]:
                    return '原包 CRC 与目录不符'
                if not fast_load and dest.stat().st_size >= path.stat().st_size:
                    return '重压缩后未缩小'
                require(scan_bundle(dest) == decoded, '回读数据不一致')
                if delta_sizes and path in delta_sizes:
                    plain_sizes[path] = dest.stat().st_size
                    if delta_sizes[path] < plain_sizes[path]:
                        return '差分成品更小'
            except errors as exc:
                return str(exc) or '无法验证'
            dest.replace(path)
        return None

    processed = 0
    changed = set()
    with ThreadPoolExecutor(max_workers=3) as pool:
        for (path, owner, record), reason in zip(tasks, pool.map(build, tasks)):
            # Delta restores the source byte for byte. Only a winning plain
            # recompression should change the size in the Addressables catalog.
            if prefer_delta and prefer_delta(path, reason is None):
                selected += 1
                continue
            if reason is not None:
                skip(path, reason)
                continue
            processed += 1
            if owner and not (owner / 'catalog.hash').exists():
                raw, records = catalogues[owner]
                key = prefix + path.relative_to(owner).as_posix()
                size = path.stat().st_size
                struct.pack_into('<I', raw, record[0], size)
                records[key] = (*record[:2], size, *record[3:])
                changed.add(owner)
            hr('  Bundle 已压缩 %s：%s' % (codec.upper(), path.name))
    for owner in changed:
        raw, records = catalogues[owner]
        cat = owner / 'catalog.bin'
        cat.write_bytes(raw)
        require(catalog_index(cat.read_bytes()) == records, '目录回读失败：' + str(cat))
    hr('外部 Bundle 已压缩 %d 个，保留 %d 个。' % (processed, len(skipped)))
    stats = dict(codec=codec, processed=processed, skipped=skipped)
    if prefer_delta:
        hr('外部 Bundle 已选用差分 %d 个。' % selected)
    if delta_sizes:
        stats['plain_sizes'] = plain_sizes
    return stats


def update_pack_info(stage, root, dest, codec, stats, *, crunch=False):
    marker = stage / '_pack_info.json'
    if marker.is_file() and marker.stat().st_size <= 4 << 20:
        try:
            info = json.loads(marker.read_text(encoding='utf-8-sig'))
        except ValueError:
            info = None
        if isinstance(info, dict) and info.get('format') == 'unityfs-container':
            info.update(container_codec=codec, bundles=stats, root=str(root), dest=str(dest))
            if crunch:
                info['crunch'] = True
            info.pop('seconds', None)
            info['source_bytes'] = sum(p.stat().st_size for p in root.rglob('*') if p.is_file())
            info['output_bytes'] = sum(p.stat().st_size for p in stage.rglob('*') if p.is_file() and p != marker)
            marker.write_text(json.dumps(info, ensure_ascii=False, indent=2), encoding='utf-8')


def apply_crunch(data, nodes, regions, unsafe, streams, scratch, exe, quality, threads, limit, stage):
    chosen = crunch_encode(list(regions.values()), data, streams, scratch, exe,
                           quality, threads, limit)
    by_key = {(c['stream'], c['offset'], c['size']): c for c in chosen}
    for t in regions.values():
        c = by_key.get((t['stream'], t['offset'], t['size']))
        if c:
            t['crn'] = c['crn']
            t['fmt_out'] = c['fmt_out']
    hr('重排资源流…')
    layout = rewrite_streams(data, regions, unsafe, stage)
    hr('改写资产字段…')
    n = patch_assets(data, [x for x in nodes if x[2] == 4], layout, stage)
    hr('  更新纹理对象 %d 个' % n)
    return [(name, stage/name if (stage/name).is_file() else path, flag) for name, path, flag in nodes]


def crunch_player(nodes, folder, quality, workers):
    exe = find_crunch(None)
    require(exe is not None, '找不到 crunch_x64.exe')
    work, output = folder/'crunch-work', folder/'crunch-nodes'
    work.mkdir()
    output.mkdir()
    local = work/exe.name
    shutil.copy2(exe, local)
    streams = {name: path.stat().st_size for name, path, kind in nodes if kind == 0}
    data = folder/'nodes'
    regions, unsafe, bad = crunch_plan(data, nodes)
    require(not bad, '存在无法解析的纹理引用，无法安全应用 Crunch')
    return apply_crunch(data, nodes, regions, unsafe, streams, work, local,
                        quality, workers, None, output)


def extract_player(main, folder):
    """Unpack validated player nodes into an isolated scratch directory."""
    entries, nodes = [], []
    folder.mkdir()
    with main.open('rb') as stream:
        _, blocks, _, _, _ = bundle_header(stream, parsed_nodes=entries)

        def chunks():
            previous = b''
            for size, packed, flags in blocks:
                block = decode_block(stream.read(packed), size, flags & 63)
                previous = check_hidc(block, previous)
                yield memoryview(block)

        # Read across block boundaries without a second full-size scratch file.
        source = chunks()
        remaining = memoryview(b'')
        def consume(count, dest=None):
            nonlocal remaining
            while count:
                if not remaining:
                    remaining = next(source, None)
                    require(remaining is not None, '节点读取不完整')
                take = min(count, len(remaining))
                if dest is not None:
                    dest.write(remaining[:take])
                remaining = remaining[take:]
                count -= take

        position = 0
        for offset, length, kind, encoded in sorted(entries):
            name = encoded.decode('utf-8')
            parts = name.split('/')
            require(all(part and not part.endswith((' ', '.')) and
                        not re.search(r'[\\:<>|?*"\x00-\x1f]', part) and
                        not Path(part).is_reserved() for part in parts), '非法容器节点名称')
            target = folder.joinpath(*parts)
            target.parent.mkdir(parents=True, exist_ok=True)
            consume(offset-position)
            with target.open('xb') as out:
                consume(length, out)
            position = offset + length
            nodes.append((name, target, kind))
        consume(sum(size for size, _, _ in blocks)-position)
    require(any(name == 'globalgamemanagers' and flag == 4 for name, _, flag in nodes),
            '无法确认 Unity 播放器主节点')
    return nodes


def convert_main(main, codec, pool):
    if codec == 'lz4hc' and not needs_fast_codec(main):
        return False
    with tempfile.TemporaryDirectory(dir=main.parent) as folder:
        candidate = Path(folder)/'new'
        original = scan_bundle(main, candidate, codec, block_pool=pool)
        require(scan_bundle(candidate) == original, '主容器回读失败')
        candidate.replace(main)
    hr('主容器已转为 ' + codec.upper())
    return True


def repack_existing(root, data, args):
    require(not args.crunch, '已有容器只支持无损重压缩，请取消 Crunch')
    src = data / 'data.unity3d'
    codec = 'lzma' if args.lzma else 'lz4hc'
    dest = Path(args.dest).resolve() if args.dest else root.with_name(root.name + '-' + codec.upper())
    require(root != dest and root not in dest.parents and not dest.exists(), '需要独立的新目录')
    with src.open('rb') as f:
        prefix, blocks, _, _, _ = bundle_header(f)
        hr('已有主容器 v%d，%s · %d 块，原大小 %s → %s（保留纹理编码）' % (
            struct.unpack_from('>I', prefix, 8)[0], prefix[12:].split(b'\0')[1].decode('ascii', 'replace'),
            len(blocks), human(src.stat().st_size), codec.upper()))
    if args.dry_run:
        hr('已有容器不预判压缩收益，正式处理时逐块校验。')
        return 0
    require(args.yes, '请确认重新打包')
    stage = make_stage(dest)
    target = stage / src.relative_to(root)
    shutil.copytree(root, stage, dirs_exist_ok=True,
                    ignore=lambda folder, names: [src.name] if Path(folder) == data else [])
    with ThreadPoolExecutor(max_workers=args.threads) as pool:
        try:
            decoded = scan_bundle(src, target, codec, block_pool=pool)
        except PreserveHIDC as exc:
            hr(str(exc), src.name)
            shutil.copy2(src, target)
            require(digest_file(src) == digest_file(target), '主容器复制失败')
        else:
            require(scan_bundle(target) == decoded, '主容器回读失败')
        stats = process_bundles(target.parent, codec, block_pool=pool)
    update_pack_info(stage, root, dest, codec, stats)
    publish_stage(stage, dest)
    hr('主容器重新打包完成：%s → %s' % (human(src.stat().st_size), human((dest / src.relative_to(root)).stat().st_size)))
    return 0


def main():
    ap = argparse.ArgumentParser(description='Unity 容器打包（可选 LZMA / Crunch）')
    ap.add_argument('--root', help='游戏根目录；默认从当前目录向上自动搜索')
    ap.add_argument('--with-bundles', action='store_true', help='一并无损重压缩已有主容器与 Bundle')
    ap.add_argument('--dest', help='独立的成品目录')
    ap.add_argument('--crunch', action='store_true', help='额外做 Crunch 纹理重编码（有损、功耗上升）')
    ap.add_argument('--quality', type=int, default=255, help='Crunch 质量，默认 255')
    ap.add_argument('--threads', type=int, choices=range(1, 17), default=6, help='容器、Bundle 和 Crunch 编码线程数，默认 6')
    ap.add_argument('--limit', type=int, default=0, help='只处理前 N 张纹理（试跑用）')
    ap.add_argument('--lzma', action='store_true',
                   help='容器块改用 LZMA（体积更小，但解码更吃 CPU、加载更慢、功耗更高）')
    ap.add_argument('--loose', action='store_true', help='只写出松散文件，不打包成 data.unity3d')
    ap.add_argument('--crunch-exe', help='crunch_x64.exe 路径')
    ap.add_argument('--yes', action='store_true', help='跳过确认')
    ap.add_argument('--dry-run', action='store_true', help='只显示检测结果与预估，不写入任何文件')
    ap.add_argument('--scratch', help='Crunch 编码的临时目录；默认自动探测可写位置')
    args = ap.parse_args(expand_argv(sys.argv)[1:])

    try:
        sys.stdout.reconfigure(encoding='utf-8', errors='replace')
    except Exception:
        pass

    print(BANNER)
    if args.lzma:
        print(LZMA_WARNING)
    if args.crunch:
        print(CRUNCH_WARNING)

    hit = locate(args.root or os.getcwd())
    if not hit:
        hr('!! 没有在当前目录及上级 %d 层找到 Unity 游戏（需要 *起_Data 目录 + 同名 exe）。' % 6)
        hr('   请把本脚本放到游戏根目录运行，或用 --root 指定路径。')
        return 2
    root, data = hit
    hr('游戏目录 : %s' % root)
    hr('数据目录 : %s' % data.name)

    if args.with_bundles:
        if args.loose:
            ap.error('一并打包 Bundle 需要容器模式')
        validate_tree(root)
        report_bundles(data)
    if (data / 'data.unity3d').is_file():
        if args.with_bundles:
            return repack_existing(root, data, args)
        hr('!! 这个游戏已经是打包状态（存在 data.unity3d），无需再打包。')
        return 3

    nodes, streams, _ = classify(data)
    if not nodes:
        hr('!! 没有可打包的 SerializedFile / .resS，可能不是 Windows 独立构建。')
        return 4

    if not args.loose:
        try:
            if not any(name == 'globalgamemanagers' and flag == 4 for name, _, flag in nodes):
                raise ValueError('globalgamemanagers 无效，无法生成可启动的 UnityFS 容器。')
            version = player_revision(nodes)
        except ValueError as exc:
            hr('!! %s' % exc)
            return 4

    other = [p for p in root.rglob('*') if p.is_file()
             and not is_void(root, p.relative_to(root))
             and p not in {n[1] for n in nodes}
             and p.suffix.lower() not in ARCHIVES]
    src_total = sum(p.stat().st_size for p in other) + sum(n[1].stat().st_size for n in nodes)
    est = estimate(nodes, workers=args.threads) + sum(p.stat().st_size for p in other)

    hr('可打包节点 : %d 个（序列化 %d，资源流 %d）'
       % (len(nodes), sum(1 for n in nodes if n[2] == 4), len(streams)))
    hr('源目录大小 : %s' % human(src_total))
    hr('预估输出   : 约 %s（容器压缩，无损）' % human(est))
    if args.crunch:
        hr('Crunch 模式: 会再小一些，但画质有损、功耗上升')

    tag = ('_容器LZMA' if args.lzma else '_容器') + ('Crunch版' if args.crunch else '版')
    dest = Path(args.dest).resolve() if args.dest else root.with_name(root.name + tag)
    if dest == root or root in dest.parents:
        ap.error('成品目录须独立于源游戏目录')
    if args.dry_run:
        hr('目标目录   : %s' % dest.name)
        hr('（--dry-run：未写入任何文件）')
        return 0
    if dest.exists():
        hr('!! 目标目录已存在，先改名或删除：%s' % dest)
        return 5

    if not args.yes:
        if not sys.stdin.isatty():
            hr('!! 非交互环境，请加 --yes 确认。')
            return 6
        ans = input('确认开始？输出到 %s  [y/N] ' % dest.name).strip().lower()
        if ans not in ('y', 'yes'):
            hr('已取消。')
            return 0

    start = time.perf_counter()
    stage = make_stage(dest)
    scratch = None
    hr('工作目录 : %s' % stage)
    try:
        bundle_nodes = list(nodes)
        if args.crunch:
            exe = find_crunch(args.crunch_exe)
            if exe is None:
                raise SystemExit('找不到 crunch_x64.exe，请放到脚本目录或用 --crunch-exe 指定')
            if digest_file(exe) != CRUNCH_HASH:
                hr('   注意：crunch_x64.exe 不是已验证版本，继续但请自行验证')
            hr('扫描纹理引用…', flush=True)
            regions, unsafe, bad = crunch_plan(data, nodes)
            hr('  已解析纹理区域 %d 个；无法解析的文件 %d 个' % (len(regions), len(bad)))
            if unsafe:
                hr('  为安全起见跳过这些流：%s' % ', '.join(sorted(unsafe)))
            hr('编码纹理…')
            scratch_root = dest.parent if os.environ.get('DIFFCUT_STAGE') == str(dest.parent) else args.scratch
            where = choose_scratch(root, exe, scratch_root)
            if where is None:
                raise SystemExit(
                    'crunch_x64.exe 在所有候选目录都无法写文件（通常是被杀毒软件或\n'
                    '“受控文件夹访问”拦截）。解决办法：把本工具目录加入白名单，\n'
                    '或用 --scratch <可写目录> 指定一个允许写入的位置。')
            hr('  临时目录 : %s' % where)
            scratch = Path(tempfile.mkdtemp(prefix='crunch_', dir=where))
            local_exe = scratch / exe.name
            shutil.copy2(exe, local_exe)
            exe = local_exe
            hr('  编码器副本 : %s' % exe)
            bundle_nodes = apply_crunch(data, nodes, regions, unsafe, streams, scratch, exe,
                                        args.quality, args.threads, args.limit, stage)

        for name, path, flag in nodes:
            target = stage / name
            if target.is_file():
                continue
            target.parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(path, target)

        hr('复制其余文件…')
        todo = []
        for item in sorted(root.rglob('*')):
            rel = item.relative_to(root)
            if is_void(root, rel) or item in {n[1] for n in nodes}:
                continue
            if item.is_file() and item.suffix.lower() in ARCHIVES:
                continue
            todo.append((item, rel))
        bar = Progress(sum(i.stat().st_size for i, _ in todo if i.is_file()),
                       '复制中', unit='bytes')
        copied = 0
        for item, rel in todo:
            out = stage / rel
            if item.is_dir():
                out.mkdir(parents=True, exist_ok=True)
                continue
            out.parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(item, out)
            assert digest_file(item) == digest_file(out), '复制校验失败: %s' % rel
            bar.add(item.stat().st_size, rel.name)
            copied += 1
        bar.finish()
        hr('  已复制 %d 个文件' % copied)

        if not args.loose:
            hr('生成 %s 主容器 data.unity3d…' % ('LZMA' if args.lzma else 'LZ4HC'))
            build_bundle(bundle_nodes, stage / data.name / 'data.unity3d', version,
                         codec='lzma' if args.lzma else 'lz4hc', workers=args.threads)
            hr('校验归档…')
            verify_bundle(stage / data.name / 'data.unity3d', bundle_nodes)
            hr('  全部节点解压后与源文件逐字节一致')
            for name, _, _ in nodes:
                (stage / name).unlink(missing_ok=True)

        stats = {'format': 'unityfs-container', 'version': 1,
                 'root': str(root), 'dest': str(dest), 'crunch': args.crunch,
                 'container_codec': 'lzma' if args.lzma else 'lz4hc',
                 'nodes': len(nodes), 'copied': copied,
                 'unity_version': None if args.loose else version,
                 'unityfs_version': None if args.loose else bundle_format(version),
                 'source_bytes': src_total}
        if args.with_bundles:
            # All file readers share one bounded encoder pool, never one per file.
            with ThreadPoolExecutor(max_workers=args.threads) as pool:
                stats['bundles'] = process_bundles(stage / data.name, stats['container_codec'], block_pool=pool)
        stats['seconds'] = round(time.perf_counter() - start, 1)
        out_files = [p for p in stage.rglob('*') if p.is_file()]
        stats['output_bytes'] = sum(p.stat().st_size for p in out_files)
        stats['files'] = len(out_files)
        publish_stage(stage, dest)
        (dest / '_pack_info.json').write_text(json.dumps(stats, ensure_ascii=False, indent=2), encoding='utf-8')
        hr('')
        hr('完成：%s' % dest)
        hr('  文件 %d 个，%s -> %s（省 %.1f%%）'
           % (stats['files'], human(stats['source_bytes']), human(stats['output_bytes']),
              100 * (1 - stats['output_bytes'] / max(1, stats['source_bytes']))))
        hr('  请先启动游戏，确认开场、立绘、切场景正常，再删除旧目录。')
        return 0
    except BaseException as e:
        hr('!! 失败，中间目录保留在：%s' % stage)
        raise
    finally:
        if scratch is not None:
            shutil.rmtree(scratch, ignore_errors=True)


if __name__ == '__main__':
    sys.exit(main())
