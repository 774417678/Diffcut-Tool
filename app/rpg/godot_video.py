"""Opt-in, offline Theora adapter. Never enabled by the RPG Maker AV1/HEVC preference."""
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
import hashlib
import os
import shutil
import struct
import tempfile
import subprocess

from godot_pck import Pack, exact, transfer, CHUNK, RECORD
import nw_runtime as nw
import video_compression as media


def theora(ff, probe, src, dest, quality, *, encoder=None, gop=1):
    # Only feed verified Ogg Theora files to the common media helpers.
    with src.open('rb') as f:
        head = f.read(35)
    if head[:6] != b'OggS\x00\x02' or head[28:] != b'\x80theora':
        raise ValueError('不是标准 Theora 视频')
    codec, shape, duration, audio = media.inspect(probe, src)
    if codec != 'theora' or any(a[0] != 'vorbis' for a in audio):
        raise ValueError('未验证的 OGV 编码')
    # Encode inter frames only with an explicitly configured alternate build.
    media.run(encoder or ff, '-nostdin', '-xerror', '-f', 'ogg', '-i', src, '-map', '0:v:0',
              '-map', '0:a?', '-c:a', 'copy', '-c:v', 'libtheora', '-g', str(gop), '-q:v', str(quality),
              '-fps_mode', 'passthrough', dest)
    size = src.stat().st_size
    if (size-dest.stat().st_size)*20 < size:
        raise ValueError('节省不足 5%')
    target, frames, seconds, tracks = media.inspect(probe, dest)
    if target != codec or frames[:2] != shape[:2]:
        raise ValueError('重编码后格式或尺寸不符')
    if frames[2] != shape[2]:
        raise ValueError(f'解码帧数不符（原片 {shape[2]}，转码后 {frames[2]}）')
    if abs(seconds-duration) > .08:
        raise ValueError(f'时长差异超过 80 毫秒（原片 {duration:.3f} 秒，转码后 {seconds:.3f} 秒）')
    if audio != tracks or (audio and media.audio_hash(ff, src) != media.audio_hash(ff, dest)):
        raise ValueError('原音轨校验未通过')
    media.run(ff, '-nostdin', '-xerror', '-i', dest, '-map', '0', '-f', 'null', '-')
    return len(audio)


def _directory_table(pack, src, base, directory):
    """Return the exact TOC record bytes and a map of absolute record positions.

    The record parser already established the exact logical end. Keep any
    legal alignment bytes or GDPC marker after the final record; only record
    offsets and the header's directory offset change during a rebuild.
    """
    archive_end = min(pack._header['archive_end'], pack.info['bytes'])
    length = archive_end - directory
    if length < 4:
        raise ValueError('PCK 目录截断')
    src.seek(directory)
    raw = exact(src, length)
    pos = 4
    fields = {}
    for entry in pack.entries:
        pos += 4 + struct.unpack_from('<I', raw, pos)[0]
        fields[entry.name] = pos
        pos += RECORD.size
    if pos > len(raw):
        raise ValueError('PCK 目录截断')
    return bytearray(raw), fields


def copy_range(src, out, stop):
    while src.tell() < stop:
        out.write(exact(src, min(CHUNK, stop-src.tell())))


def _rebuild(pack, target, replacements, verify_progress):
    if pack.protected:
        from godot_pck import _repack_encrypted
        receipt = _repack_encrypted(pack, target, replacements, progress=verify_progress)
        return pack.info['bytes'] - receipt['bytes']
    # Preserve the original directory order, UTF-8 padding, all unselected bytes and
    # each following entry's offset modulo 16. Only move data toward the header.
    with pack.path.open('rb') as src, target.open('xb') as out:
        pack.check(src)
        src.seek(24)
        base, directory = struct.unpack('<QQ', exact(src, 16))
        table, fields = _directory_table(pack, src, base, directory)
        src.seek(0)
        saved = 0
        for entry in sorted(pack.entries, key=lambda e: (e.offset, e.size)):
            field = fields[entry.name]
            offset = entry.offset-base-saved
            if entry.name not in replacements:
                if entry.size == 0 and entry.offset < src.tell():
                    offset = out.tell()-base
                struct.pack_into('<Q', table, field, offset)
                continue
            copy_range(src, out, entry.offset)
            video = replacements[entry.name]
            size = video.stat().st_size
            diff = entry.size-size
            if diff < 16:
                raise ValueError('视频替换未缩小')
            digest = hashlib.md5()
            with video.open('rb') as f:
                while block := f.read(CHUNK):
                    out.write(block)
                    digest.update(block)
            out.write(bytes(diff % 16))
            saved += diff - diff % 16
            src.seek(entry.offset+entry.size)
            RECORD.pack_into(table, field, offset, size, digest.digest(), 0)
        copy_range(src, out, directory)
        if out.tell() != directory-saved:
            raise ValueError('重封偏移异常')
        out.write(table)
        out.seek(32)
        out.write(struct.pack('<Q', directory-saved))
        pack.check(src)
    check = Pack(target)
    if list(check.by_name) != list(pack.by_name):
        raise ValueError('重封目录不一致')
    check.process(check.entries, progress=verify_progress)
    return saved


def compress(path, dest, *, names, ff, quality=6, workers=2, progress=None, verify_progress=None, pack=None, theora_mode='intra', collect=None):
    """Explicit list in, new PCK out. Caller supplies a trusted FFmpeg installation.
    No file is published if every candidate is skipped. Callback exceptions abort.
    """
    pack = pack or Pack(path)
    if pack.path != Path(path).absolute():
        raise ValueError('源文件和索引不匹配')
    if not names or not isinstance(quality, int) or not 0 <= quality <= 10:
        raise ValueError('请指定视频清单和 0–10 的 Theora 质量')
    rows = pack.videos(names)
    if any(Path(e.name).suffix.lower() != '.ogv' for e in rows):
        raise ValueError('仅允许 OGV → OGV')
    ff = Path(ff).resolve(strict=True)
    probe = ff.with_name('ffprobe'+ff.suffix)
    if not probe.is_file():
        raise FileNotFoundError(probe)
    encoder, gop = ff, 1
    if theora_mode == 'inter':
        # Never take executable paths from untrusted input JSON or the source game.
        binary = os.environ.get('DIFFCUT_THEORA_FFMPEG')
        if not binary:
            local=Path(__file__).resolve().parent.parent/'tools'/'theora'/'ffmpeg.exe'
            if local.is_file():
                with local.open('rb') as f:
                    if hashlib.file_digest(f,'sha256').hexdigest()=='3256173f3f8bffd7df12227c68adf68025edb1832273a9530688a7bb1ed8edec':
                        binary=str(local)
        if not binary or not Path(binary).is_absolute():
            raise ValueError('帧间模式需要显式指定 DIFFCUT_THEORA_FFMPEG 绝对路径')
        encoder = Path(binary).resolve(strict=True)
        if not encoder.is_file() or encoder.samefile(ff):
            raise ValueError('请指定独立验证过的 Theora 编码器')
        gop = 120
    elif theora_mode != 'intra':
        raise ValueError('未知 Theora 模式')
    dest = Path(dest).absolute()
    if dest.suffix.lower() != '.pck':
        raise ValueError('请指定一个新的 .pck 文件')
    if os.path.lexists(dest):
        raise FileExistsError(dest)
    for parent in dest.parents:
        nw.directory(parent)
    total = sum(e.size for e in rows)
    if shutil.disk_usage(dest.parent).free < pack.info['bytes']+total+2*max(e.size for e in rows):
        raise ValueError('重封空间不足')
    with tempfile.TemporaryDirectory(dir=dest.parent, prefix='.dt-ogv-') as tmp:
        work = Path(tmp)
        def encode(pair):
            i, entry = pair
            candidate = work/f'{i}.ogv'
            error = None
            tracks = 0
            def consume(row, src):
                nonlocal error, tracks
                try:
                    tracks = theora(ff, probe, src, candidate, quality, encoder=encoder, gop=gop)
                except (ValueError, KeyError, IndexError, TypeError, subprocess.SubprocessError) as exc:
                    candidate.unlink(missing_ok=True)
                    error = str(exc)
            pack.visit_videos(consume, work, [entry.name])
            return entry, candidate, error, tracks

        done = 0
        replacements, reasons = {}, {}
        soundtracks = 0
        with ThreadPoolExecutor(max_workers=max(1, min(workers, 2))) as pool:
            for count, (entry, candidate, error, tracks) in enumerate(pool.map(encode, enumerate(rows)), 1):
                if error is not None:
                    reasons[entry.name] = error
                else:
                    replacements[entry.name] = candidate
                    soundtracks += tracks
                done += entry.size
                if progress:
                    progress(count, len(rows), done, total)
        if collect is not None:
            collect(replacements)
            return reasons
        saved = 0
        if replacements:
            output = work/'new.pck'
            saved = _rebuild(pack, output, replacements, verify_progress)
            output.rename(dest)
        return dict(codec='theora', soundtracks=soundtracks, gop=gop, quality=quality, count=len(replacements), skipped=reasons,
                    saved=saved, verified=len(pack.entries) if replacements else 0)
