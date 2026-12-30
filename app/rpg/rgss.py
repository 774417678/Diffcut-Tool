"""RGSS session expansion. Keep the original project immutable."""
import hashlib
import json
import io
import os
from contextlib import contextmanager
import shutil
import subprocess
import tempfile
import time
import zlib
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

import nw_runtime as nw

MARKER = '.diffcut-rgss'
ARCHIVES = {'XP': 'Game.rgssad', 'VX': 'Game.rgss2a', 'VX Ace': 'Game.rgss3a'}
def digest(data):
    return hashlib.sha256(data).hexdigest()


def optimize_png(original):
    """Change only the DEFLATE stream. Preserve filters, metadata and palette."""
    if not original.startswith(b'\x89PNG\r\n\x1a\n'):
        return original
    pos = 8
    chunks = []
    start = None
    while pos + 12 <= len(original):
        length = int.from_bytes(original[pos:pos+4], 'big')
        tag = original[pos+4:pos+8]
        end = pos + length + 12
        if end > len(original) or tag == b'acTL':
            return original
        if zlib.crc32(original[pos+4:end-4]) != int.from_bytes(original[end-4:end], 'big'):
            return original
        if tag == b'IDAT':
            if start is None:
                start = pos
            chunks.append(original[pos+8:end-4])
        elif start is not None:
            break
        pos = end
    if not chunks:
        return original
    try:
        decoder = zlib.decompressobj()
        scanlines = decoder.decompress(b''.join(chunks), 64 << 20)
        if not decoder.eof or decoder.unused_data:
            return original
        packed = zlib.compress(scanlines, 9)
    except zlib.error:
        return original
    if len(packed)+12 >= pos-start:
        return original
    body = b'IDAT'+packed
    return original[:start]+len(packed).to_bytes(4,'big')+body+zlib.crc32(body).to_bytes(4,'big')+original[pos:]


def build(root, engine, dest, exe, workers, level, diffcut=True):
    import delta
    import pixels
    import codec

    root = Path(root).resolve(strict=True)
    dest = Path(dest).resolve()
    if os.path.lexists(dest) or root in dest.parents or (root / MARKER).exists():
        raise ValueError('请选择原版游戏和独立的新目录')
    if not nw.valid_exe(exe) or not (root / exe).is_file() or not (root / 'Game.ini').is_file():
        raise ValueError('缺少游戏入口或 Game.ini')
    if type(workers) is not int or not 1 <= workers <= 16 or level not in (1,3,6,9):
        raise ValueError('无效的 RGSS 参数')
    # Loose projects can run without a bundle. Keep large bundles in place.
    folders = []
    files = list(delta.walk(root, root/'Graphics', folders))
    before = sum(p.stat().st_size for p in files)
    groups = {}
    for path in files:
        relative = path.relative_to(root)
        if (relative.parts[0].lower() in ('graphics', 'cg') and path.suffix.lower()=='.png'
                and path.stat().st_size <= 512 << 20):
            groups.setdefault(path.parent, []).append(path)

    with tempfile.TemporaryDirectory(dir=dest.parent) as work:
        stage = Path(work) / 'out'
        stage.mkdir()
        for folder in folders:
            (stage / folder.relative_to(root)).mkdir()
        store = stage / MARKER
        store.mkdir()
        images = {path for group in groups.values() for path in group}
        pairs = {}
        with ThreadPoolExecutor(workers) as pool:
            for group in groups.values():
                if diffcut and len(group)>1:
                    pairs.update(delta.plan(sorted(group), pool))

        def pack(path):
            name = path.relative_to(root).as_posix()
            target = stage / name
            small_bundle = path == root / ARCHIVES[engine] and path.stat().st_size <= 16 << 20
            if path not in images and not small_bundle:
                shutil.copy2(path, target)
                return None
            original = path.read_bytes()
            data = zlib.compress(original, level) if small_bundle else optimize_png(original)
            row = dict(path=name, sha=digest(original), size=len(original))
            if path in pairs:
                image = delta.rgba(path)
                base = delta.rgba(pairs[path]).tobytes()
                raw = image.tobytes()
                payload = pixels.encode(base, raw, *image.size, level)
                if len(payload) + 512 < len(data):
                    if codec.decode(base, payload, *image.size) != raw:
                        raise ValueError('Pixel verification failed '+name)
                    row.update(base=pairs[path].relative_to(root).as_posix(),
                               colors=image.info['cgt_color'].hex(), sha=digest(raw))
                    if len(payload) + len(json.dumps(row)) + 100 < len(data):
                        data = payload
                    else:
                        row.pop('base')
            if not small_bundle and 'base' not in row:
                if len(data)<len(original):
                    target.write_bytes(data)
                else:
                    shutil.copy2(path,target)
                return None
            if len(data)+len(json.dumps(row))+100 >= len(original):
                shutil.copy2(path,target)
                return None
            row['blob'] = digest(data)
            try:
                with (store / row['blob']).open('xb') as stream:
                    stream.write(data)
            except FileExistsError:
                pass
            return row

        with ThreadPoolExecutor(workers) as pool:
            rows = list(filter(None, pool.map(pack, files)))
        for key in {row['blob'] for row in rows}:
            if digest((store / key).read_bytes()) != key:
                raise ValueError('Invalid delta blob')
        manifest = dict(version=2, engine=engine, processed_files=len(files),
                        processed_images=len(images), files=rows)
        (store / 'index.json').write_text(json.dumps(manifest, ensure_ascii=False),encoding='utf8')
        (store / 'engine.txt').write_text(engine,encoding='ascii')
        after = sum(p.stat().st_size for p in stage.rglob('*') if p.is_file())
        if after + 128 >= before:
            raise ValueError('计入索引后无净收益，请保留原版')
        stage.rename(dest)
    count = sum('base' in row for row in rows)
    print('RGSS · 外置 PNG %d 张，像素差分 %d 张，节省 %d 字节' %
          (len(images), count, before-after), flush=True)
    return dict(ok=True, before=before, after=after, engine=engine, dest=str(dest))


def resource(root, name, allowed=None):
    parts = name.split('/')
    if any(not part or part in ('.','..') or any(c in part for c in '\\:<>|?*"') or
           part.endswith((' ', '.')) for part in parts):
        raise ValueError('资源路径无效')
    index = root / MARKER / 'index.json'
    if allowed is None and index.is_file():
        try:
            manifest = json.loads(index.read_text('utf8'))
            allowed = {row['path'].lower() for row in manifest['files']}
            allowed.update(row['base'].lower() for row in manifest['files'] if row.get('base'))
        except (OSError, KeyError, TypeError, ValueError):
            raise ValueError('资源索引无效')
    if allowed is None or name.lower() not in allowed:
        raise ValueError('Invalid resource')
    path = root
    for part in parts[:-1]:
        path = path / part
        nw.directory(path)
    return path / parts[-1]


def _temporary_png(image, colors):
    """Use a fixed Up filter for short-lived RGBA images."""
    import struct
    import numpy as np
    import delta

    def chunk(tag, data):
        body = tag + data
        return struct.pack('>I', len(data)) + body + struct.pack('>I', zlib.crc32(body))

    # Use the existing encoder to validate the optional colour chunks.
    if colors:
        delta._png_bytes(image.crop((0, 0, 1, 1)), colors=colors)
    width, height = image.size
    pixels = np.asarray(image).reshape(height, width * 4)
    lines = np.empty((height, width * 4 + 1), dtype=np.uint8)
    lines[:, 0] = 2
    lines[0, 1:] = pixels[0]
    np.subtract(pixels[1:], pixels[:-1], out=lines[1:, 1:])
    header = struct.pack('>IIBBBBB', width, height, 8, 6, 0, 0, 0)
    return (b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', header) + colors
            + chunk(b'IDAT', zlib.compress(lines, 1)) + chunk(b'IEND', b''))


def expand(root, created):
    import delta
    import codec
    from PIL import Image

    store = root / MARKER
    nw.directory(store)
    manifest = json.loads(delta.translation.read(store / 'index.json', 16 << 20))
    if manifest['version'] not in (1, 2) or manifest['engine'] not in ARCHIVES:
        raise ValueError('RGSS 索引版本无效')
    allowed = {row['path'].lower() for row in manifest['files']}
    allowed.update(row['base'].lower() for row in manifest['files'] if row.get('base'))

    def restore(row):
        target = resource(root, row['path'], allowed)
        key = row['blob']
        if len(key) != 64 or any(c not in '0123456789abcdef' for c in key):
            raise ValueError('资源编号无效')
        data = delta.translation.read(store / key, 512 << 20)
        if digest(data) != key:
            raise ValueError('资源损坏 '+row['path'])
        if 'base' in row:
            if not row['path'].lower().endswith('.png') or not row['base'].lower().endswith('.png'):
                raise ValueError('差分路径无效')
            base = resource(root, row['base'], allowed)
            nw.regular(base)
            image = delta.rgba(base)
            raw = codec.decode(image.tobytes(), data, *image.size)
            if digest(raw) != row['sha']:
                raise ValueError('像素校验失败')
            image = Image.frombytes('RGBA', image.size, raw)
            data = _temporary_png(image, bytes.fromhex(row['colors']))
        else:
            size = row['size']
            if not 0 < size <= 512 << 20:
                raise ValueError('文件过大')
            if row.get('raw'):
                if len(data) != size or digest(data) != row['sha']:
                    raise ValueError('还原校验失败 '+row['path'])
            else:
                stream = zlib.decompressobj()
                data = stream.decompress(data, size+1)
                if not stream.eof or len(data)!=size or digest(data)!=row['sha']:
                    raise ValueError('还原校验失败 '+row['path'])
        if 'base' in row:
            with Image.open(io.BytesIO(data)) as restored:
                if restored.convert('RGBA').tobytes() != raw:
                    raise ValueError('PNG 回读校验失败')
        sha = digest(data) if 'base' in row else row['sha']
        if os.path.lexists(target):
            raise FileExistsError('资源已存在，请先关闭游戏或检查同名文件：'+str(target))
        with target.open('xb') as output:
            try:
                output.write(data)
            except OSError:
                output.close()
                target.unlink()
                raise
        created.append((target, sha))

    # Older manifests may materialize bases first. Exhaust all workers before cleanup.
    for row in manifest['files']:
        if 'base' not in row:
            restore(row)
    images = [row for row in manifest['files'] if 'base' in row]
    with ThreadPoolExecutor(4) as pool:
        list(pool.map(restore, images))



@contextmanager
def session(root):
    # One worker owns the expanded paths until its game process exits.
    import msvcrt
    store = root / MARKER
    nw.directory(store)
    index = store / 'engine.txt'
    nw.regular(index)
    with index.open('rb') as guard:
        try:
            msvcrt.locking(guard.fileno(), msvcrt.LK_NBLCK, 1)
        except OSError as exc:
            raise RuntimeError('此游戏已经在运行') from exc
        created = []
        try:
            expand(root, created)
            yield
        finally:
            for path, sha in reversed(created):
                if path.exists() and nw.regular(path) and digest(path.read_bytes()) == sha:
                    path.unlink()


def launch(root, exe):
    root = Path(root).resolve(strict=True)
    if not nw.valid_exe(exe) or not nw.regular(root / exe):
        raise ValueError('游戏入口无效')
    start = time.perf_counter()
    with session(root):
        with subprocess.Popen([str(root / exe)], cwd=root, stdin=subprocess.DEVNULL,
                              stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL) as game:
            print('RGSS PID %d · 展开 %.3f 秒' % (game.pid, time.perf_counter()-start), flush=True)
            code = game.wait()
    if code:
        print('游戏退出码 %d' % code, flush=True)
    return dict(ok=True, exit_code=code)
