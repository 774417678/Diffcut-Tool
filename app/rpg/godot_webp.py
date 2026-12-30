"""Recompress selected single-level VP8L textures in a standalone Godot PCK."""
from concurrent.futures import ThreadPoolExecutor, as_completed
import hashlib
import io
import os
from pathlib import Path
import shutil
import struct
import tempfile
from time import perf_counter

from PIL import Image, features, __version__ as pillow_version

import nw_runtime as nw
from godot_pck import exact
from godot_video import _rebuild

HEADER_SIZE = 56
MAX_ENTRY = 64 << 20
MAX_PIXELS = 20_000_000
PRESETS = ((5, 90), (6, 100), (4, 75), (5, 60), (4, 100))


def sha(data):
    return hashlib.sha256(data).hexdigest()


def texture(raw):
    if len(raw) < HEADER_SIZE + 25 or raw[:4] != b'GST2':
        raise ValueError('不是 GST2 纹理')
    version, width, height = struct.unpack_from('<3I', raw, 4)
    encoding, dimensions, mipmaps, pixel_format, length = struct.unpack_from('<5I', raw, 36)
    if version != 1 or encoding != 2 or mipmaps != 0 or pixel_format not in (0, 4, 5):
        raise ValueError('仅支持单层 GST2 v1 WebP（L8 / RGB8 / RGBA8）')
    if not (1 <= width <= 16384 and 1 <= height <= 16384 and width*height <= MAX_PIXELS
            and dimensions == ((height << 16) | width) and length == len(raw)-HEADER_SIZE):
        raise ValueError('CTEX 尺寸、载荷长度或像素数不受支持')
    return (width, height), raw[HEADER_SIZE:]


def decode(blob, size):
    if len(blob) < 25 or blob[:4] != b'RIFF' or blob[8:16] != b'WEBPVP8L':
        raise ValueError('仅支持单块 VP8L WebP')
    payload = struct.unpack_from('<I', blob, 16)[0]
    if (payload < 5 or struct.unpack_from('<I', blob, 4)[0]+8 != len(blob)
            or 20+payload+(payload & 1) != len(blob)):
        raise ValueError('WebP 块长度不一致')
    bits = struct.unpack_from('<I', blob, 21)[0]
    if blob[20] != 0x2f or bits >> 29 or ((bits & 0x3fff)+1, ((bits >> 14) & 0x3fff)+1) != size:
        raise ValueError('VP8L 头部或尺寸不一致')
    with Image.open(io.BytesIO(blob)) as image:
        if image.format != 'WEBP' or image.size != size or image.n_frames != 1 or image.mode not in ('RGB', 'RGBA'):
            raise ValueError('WebP 格式、层数、模式或尺寸不一致')
        image.load()
        return image


def choose(image, rgba, limit, primary):
    best = None
    for i, (method, quality) in enumerate(dict.fromkeys((primary,)+PRESETS[1:])):
        output = io.BytesIO()
        image.save(output, format='WEBP', lossless=True, exact=True, method=method, quality=quality)
        blob = output.getvalue()
        if len(blob) <= limit and (best is None or len(blob) < len(best)):
            with decode(blob, image.size) as result:
                if result.mode != image.mode or sha(result.convert('RGBA').tobytes()) != rgba:
                    raise ValueError('无损 WebP 像素或通道校验失败')
            best = blob
        if i == 0 and best is not None:
            break
    return best


def atomic_cache(path, data):
    with tempfile.NamedTemporaryFile(dir=path.parent, prefix='.ctex-', suffix='.part', delete=False) as f:
        temp = Path(f.name)
    try:
        temp.write_bytes(data)
        temp.replace(path)
    finally:
        temp.unlink(missing_ok=True)


def compress(pack, dest, names, workers=4, *, cache=None, method=5, quality=90, progress=None, verify_progress=None):
    started = perf_counter()
    if type(method) is not int or not 0<=method<=6 or type(quality) is not int or not 0<=quality<=100:
        raise ValueError('WebP Method 或 Quality 超出范围')
    if pack.info['version'] != 4 or not pack.info['godot'].startswith('4.7.'):
        raise ValueError('目前仅验证 Godot 4.7 独立 PCK v4 的 CTEX 回封')
    if (not isinstance(names, list) or not names or any(not isinstance(n, str) for n in names)
            or len(set(names)) != len(names)):
        raise ValueError('需要非空且不重复的 CTEX 包内路径列表')
    if any(n not in pack.by_name or Path(n).suffix.lower() != '.ctex' for n in names):
        raise ValueError('清单含不存在的条目或非 CTEX 条目')
    if type(workers) is not int or not 1 <= workers <= 16:
        raise ValueError('workers 须为 1–16 的整数')
    if not isinstance(dest, str) or not dest or Path(dest).suffix.lower() != '.pck':
        raise ValueError('请指定新的 .pck 输出路径')
    target = Path(dest).absolute()
    if os.path.lexists(target):
        raise FileExistsError(target)
    for parent in target.parents:
        nw.directory(parent)
    if not features.check('webp'):
        raise RuntimeError('当前 Pillow 无 WebP 支持')
    codec = features.version('webp')
    stamp = f'dct-ctex-v2-pil{pillow_version}-webp{codec}-m{method}q{quality}'.encode('ascii')
    # Never persist a plaintext texture from an encrypted archive in a shared cache.
    if pack.protected:
        cache = None
    if cache is not None:
        if not isinstance(cache, str) or not cache:
            raise ValueError('cache 须为已有的专用缓存目录')
        cache = Path(cache).absolute()
        for parent in (cache, *cache.parents):
            nw.directory(parent)
    entries = sorted((pack.by_name[n] for n in names), key=lambda row: -row.size)
    total = sum(row.size for row in entries)
    required = sum(row.size for row in entries if row.size <= MAX_ENTRY)
    if shutil.disk_usage(target.parent).free < pack.info['bytes'] + required + 16*1024**2:
        raise OSError('输出卷空间不足')
    if cache is not None:
        shared_volume = cache.stat().st_dev == target.parent.stat().st_dev
        minimum = pack.info['bytes'] + 2*required + 16*1024**2 if shared_volume else required
        if shutil.disk_usage(cache).free < minimum:
            raise OSError('缓存卷空间不足')

    with tempfile.TemporaryDirectory(dir=target.parent, prefix='.dt-webp-') as temp:
        work = Path(temp)
        selected = {}
        records = {}

        def encode(i, entry):
            info = dict(name=entry.name, before=entry.size, after=entry.size, saved=0, cached=False)
            if entry.size > MAX_ENTRY:
                return info | {'reason': '条目超过 64 MiB'}, None
            with pack.path.open('rb') as source:
                pack.check(source)
                raw = pack.read_bytes(source, entry)
                pack.check(source)
            try:
                size, blob = texture(raw)
                with decode(blob, size) as image:
                    rgba = sha(image.convert('RGBA').tobytes())
                    best = None
                    checkpoint = cache/(sha(stamp+hashlib.sha256(raw).digest())+'.ctex') if cache else None
                    if (checkpoint is not None and os.path.lexists(checkpoint) and nw.regular(checkpoint)
                            and HEADER_SIZE < checkpoint.stat().st_size <= len(raw)-16):
                        try:
                            cached = checkpoint.read_bytes()
                            _, payload = texture(cached)
                            with decode(payload, size) as result:
                                if (cached[:52] == raw[:52] and result.mode == image.mode
                                        and sha(result.convert('RGBA').tobytes()) == rgba):
                                    best = payload
                                    info['cached'] = True
                        except (ValueError, OSError):
                            pass
                    if best is None:
                        best = choose(image, rgba, len(blob)-16, (method,quality))
            except (ValueError, OSError) as exc:
                return info | {'reason': str(exc)}, None
            if best is None:
                return info | {'reason': '未达到一个 PCK 对齐单位的节省'}, None
            encoded = raw[:52]+struct.pack('<I', len(best))+best
            out = work/f'{i}.ctex'
            out.write_bytes(encoded)
            if checkpoint is not None and not info['cached']:
                atomic_cache(checkpoint, encoded)
            if entry.encrypted:
                aligned = ((len(raw)+15)//16 - (len(encoded)+15)//16)*16
            else:
                aligned = (len(raw)-len(encoded))//16*16
            return info | dict(after=len(encoded), saved=aligned, rgba_sha256=rgba,
                               ctex_sha256=sha(encoded), width=size[0], height=size[1]), out

        done = 0
        with ThreadPoolExecutor(max_workers=workers) as pool:
            jobs = [pool.submit(encode, i, entry) for i, entry in enumerate(entries)]
            for count, job in enumerate(as_completed(jobs), 1):
                info, candidate = job.result()
                name = info['name']
                records[name] = info
                if candidate is not None:
                    selected[name] = candidate
                done += info['before']
                if progress:
                    progress(count, len(entries), done, total)
        encoded_at = perf_counter()
        out_bytes = pack.info['bytes']
        saved = 0
        if selected:
            output = work/'new.pck'
            saved = _rebuild(pack, output, selected, verify_progress)
            out_bytes = output.stat().st_size
            if saved != sum(r['saved'] for r in records.values()) or out_bytes != pack.info['bytes']-saved:
                raise RuntimeError('PCK 回封体积与统计不一致')
            if os.path.lexists(target):
                raise FileExistsError(target)
            output.rename(target)
        ended = perf_counter()
    return dict(codec='webp-lossless', libwebp=codec, workers=workers, method=method, quality=quality, count=len(selected),
                skipped={n: records[n]['reason'] for n in names if n not in selected}, saved=saved,
                verified=len(pack.entries) if selected else 0, before=pack.info['bytes'], after=out_bytes,
                encode_seconds=encoded_at-started, repack_verify_seconds=ended-encoded_at,
                seconds=perf_counter()-started, entries=[records[n] for n in names])
