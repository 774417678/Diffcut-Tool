"""Standalone Godot PCK v3/v4. No runtime, extension or script execution."""
from concurrent.futures import ThreadPoolExecutor
from dataclasses import asdict, dataclass
from pathlib import Path
import hashlib
import json
import os
import shutil
import struct
import sys
import tempfile

import nw_runtime as nw
from xp3 import safe_name

CHUNK = 2 << 20
VIDEO = {'.ogv', '.webm', '.mp4', '.m4v', '.mkv', '.avi', '.mov'}
HEADER = struct.Struct('<4s5I2Q')
RECORD = struct.Struct('<QQ16sI')


@dataclass(frozen=True)
class Entry:
    name: str
    offset: int
    size: int
    md5: str

    @property
    def video(self):
        return Path(self.name).suffix.lower() in VIDEO


def exact(stream, size):
    data = stream.read(size)
    if len(data) != size:
        raise ValueError('PCK 数据截断')
    return data


def index(stream):
    length = os.fstat(stream.fileno()).st_size
    magic, version, major, minor, patch, flags, base, directory = HEADER.unpack(exact(stream, HEADER.size))
    if magic != b'GDPC':
        raise ValueError('不是标准独立 GDPC 包，未读取条目')
    if version not in (3, 4) or major != 4 or flags not in (0, 2):
        raise ValueError('仅支持普通、未加密的 Godot 4 独立 PCK v3 / v4')
    if not 104 <= base <= directory <= length - 4 or length-directory > 128 << 20:
        raise ValueError('PCK 目录范围无效或超过 128 MiB')
    stream.seek(directory)
    count, = struct.unpack('<I', exact(stream, 4))
    if count > min(250000, (length-directory-4)//44):
        raise ValueError('PCK 条目数越界')
    rows, names, dirs = [], set(), set()
    for _ in range(count):
        n, = struct.unpack('<I', exact(stream, 4))
        if not 0 < n <= 8192 or n % 4:
            raise ValueError('PCK 路径长度无效')
        raw = exact(stream, n).rstrip(b'\0')
        if n-len(raw) > 4:
            raise ValueError('PCK 路径填充异常')
        name = safe_name(raw.decode('utf8').removeprefix('res://'))
        key = name.casefold()
        parts = key.split('/')
        if len(parts) > 128:
            raise ValueError('目录层级过深')
        prefixes = {'/'.join(parts[:i]) for i in range(1, len(parts))}
        if key in names or key in dirs or names & prefixes:
            raise ValueError('PCK 文件或目录冲突：' + name)
        names.add(key)
        dirs.update(prefixes)
        offset, size, md5, special = RECORD.unpack(exact(stream, RECORD.size))
        if special:
            raise ValueError('不支持加密、删除或扩展条目')
        if offset + base + size > directory:
            raise ValueError('PCK 条目越界：' + name)
        rows.append(Entry(name, base+offset, size, md5.hex()))
    end = base
    for row in sorted(rows, key=lambda r: r.offset):
        if row.size:
            if row.offset < end:
                raise ValueError('PCK 数据区重叠')
            end = row.offset + row.size
    videos = [r for r in rows if r.video]
    info = dict(status='standard', version=version, godot=f'{major}.{minor}.{patch}',
                files=count, bytes=length, unpacked_bytes=sum(r.size for r in rows),
                videos=len(videos), video_bytes=sum(r.size for r in videos))
    return info, rows


def transfer(stream, row, output=None):
    stream.seek(row.offset)
    remaining = row.size
    digest = hashlib.md5()
    while remaining:
        block = exact(stream, min(CHUNK, remaining))
        digest.update(block)
        if output is not None:
            output.write(block)
        remaining -= len(block)
    if digest.hexdigest() != row.md5:
        raise ValueError('PCK MD5 校验失败：' + row.name)


class Pack:
    def __init__(self, path):
        self.path = Path(path).absolute()
        if not nw.regular(self.path):
            raise ValueError('需要普通 PCK 文件')
        with self.path.open('rb') as stream:
            self.identity = self.signature(stream)
            self.info, self.entries = index(stream)
        self.by_name = {e.name: e for e in self.entries}

    @staticmethod
    def signature(stream):
        s = os.fstat(stream.fileno())
        return s.st_dev, s.st_ino, s.st_size, s.st_mtime_ns

    def check(self, stream):
        if self.signature(stream) != self.identity:
            raise ValueError('PCK 在处理期间发生变化')

    def videos(self, names=None):
        if names is None:
            return [e for e in self.entries if e.video]
        if not isinstance(names, list) or not names or len(set(names)) != len(names):
            raise ValueError('请选择不重复的视频路径')
        if any(name not in self.by_name or not self.by_name[name].video for name in names):
            raise ValueError('视频路径不在清单中')
        return [self.by_name[name] for name in names]

    def visit_videos(self, consumer, workdir, names=None, progress=None):
        """Pass one verified temporary file at a time to a trusted encoder/probe.
        The callback owns any results. Inputs expire on return. Exceptions cancel the batch.
        """
        rows = self.videos(names)
        total = sum(e.size for e in rows)
        done = 0
        with self.path.open('rb') as src:
            self.check(src)
            for i, entry in enumerate(rows, 1):
                with tempfile.TemporaryDirectory(dir=workdir, prefix='.dt-video-') as tmp:
                    p = Path(tmp)/('input'+Path(entry.name).suffix.lower())
                    with p.open('xb') as out:
                        transfer(src, entry, out)
                    consumer(entry, p)
                done += entry.size
                if progress:
                    progress(i, len(rows), done, total)
            self.check(src)

    def process(self, rows, stage=None, workers=4, progress=None):
        # One open source per thread per batch. Keep parallel write queues bounded.
        ordered = sorted(rows, key=lambda e: e.offset)
        total = sum(e.size for e in rows)
        count = done = 0

        def batch(group):
            with self.path.open('rb') as src:
                self.check(src)
                for entry in group:
                    if stage is None:
                        transfer(src, entry)
                    else:
                        target = stage/entry.name
                        target.parent.mkdir(exist_ok=True, parents=True)
                        with target.open('xb') as out:
                            transfer(src, entry, out)
                self.check(src)
            return len(group), sum(e.size for e in group)

        with ThreadPoolExecutor(max_workers=max(1, min(8, workers))) as pool:
            for start in range(0, len(rows), 1024):
                group = ordered[start:start+1024]
                for n, size in pool.map(batch, [group[i:i+32] for i in range(0, len(group), 32)]):
                    count += n
                    done += size
                    if progress:
                        progress(count, len(rows), done, total)
        return dict(self.info, verified=count, verified_bytes=done)

    def extract(self, dest, videos_only=False, names=None, **kwargs):
        rows = self.videos(names) if videos_only else self.entries
        if not rows:
            raise ValueError('没有符合条件的条目')
        dest = Path(dest).absolute()
        if os.path.lexists(dest):
            raise FileExistsError('输出已存在：' + str(dest))
        for parent in dest.parents:
            nw.directory(parent)
        if sum(e.size for e in rows) > shutil.disk_usage(dest.parent).free:
            raise ValueError('解包空间不足')
        with tempfile.TemporaryDirectory(dir=dest.parent, prefix='.dt-pck-') as tmp:
            stage = Path(tmp)/'out'
            stage.mkdir()
            result = self.process(rows, stage, **kwargs)
            stage.rename(dest)
        return result


def dispatch(action, path, dest=None, names=None, workers=4, progress=False, quality=6, theora_mode='intra', cache=None, av1_preset=8, av1_crf=35, webp_method=5, webp_quality=90, all_ogv=False, opus_rate=32, voice_names=None, video_mode=None):
    pack = Pack(path)
    if all_ogv:
        if all_ogv is not True or action not in ('compress-av1','compress-videos','compress-media') or names is not None:
            raise ValueError('all_ogv 仅用于回封视频，不能与清单同时使用')
        names = [e.name for e in pack.videos() if Path(e.name).suffix.lower()=='.ogv']
        if not names and action!='compress-media':return dict(count=0,skipped={})
    if action == 'compress-media':
        if video_mode not in ('av1','inter','intra') or names is None:raise ValueError('需要视频配置和清单')
        from godot_av1 import convert
        return convert(pack,dest,names,workers,progress,av1_preset,av1_crf,opus_rate,voice_names,video_mode,quality)
    if action == 'compress-voice':
        from godot_av1 import convert
        return convert(pack,dest,[],workers,progress,voice_rate=opus_rate,voice_names=names)
    if action == 'compress-av1':
        from godot_av1 import convert
        return convert(pack,dest,names,workers,progress,av1_preset,av1_crf)
    if action == 'probe':
        return pack.info
    if action in ('list', 'videos'):
        rows = pack.entries if action == 'list' else pack.videos(names)
        return dict(pack.info, entries=[asdict(e) for e in rows])

    def report(n, count, done, total):
        print(json.dumps(dict(event='progress', completed=n, total=count,
                              completed_bytes=done, total_bytes=total)), flush=True)

    options = dict(workers=workers, progress=report if progress else None)
    if cache is not None and action != 'compress-webp':
        raise ValueError('cache 仅用于 compress-webp')
    if action == 'compress-webp':
        from godot_webp import compress
        def phase(label):
            def tick(n, count, done, total):
                print(json.dumps(dict(event='progress', phase=label, completed=n, total=count,
                                      completed_bytes=done, total_bytes=total)), flush=True)
            return tick if progress else None
        return compress(pack, dest, names, workers, cache=cache, method=webp_method, quality=webp_quality, progress=phase('encode'), verify_progress=phase('verify'))
    if action == 'compress-videos':
        from delta import audio_encoder
        from godot_video import compress
        ff = audio_encoder()
        if not ff:
            raise FileNotFoundError('未找到 FFmpeg，请检查 tools/ffmpeg 或 PATH')
        def phase(label):
            def tick(n, count, done, total):
                print(json.dumps(dict(event='progress', phase=label, completed=n, total=count,
                                      completed_bytes=done, total_bytes=total)), flush=True)
            return tick if progress else None
        return compress(path, dest, names=names, ff=ff, quality=quality, workers=workers, theora_mode=theora_mode,
                        progress=phase('encode'), verify_progress=phase('verify'), pack=pack)
    if action == 'verify':
        return pack.process(pack.entries, **options)
    if action in ('extract', 'stage-videos'):
        if action == 'extract' and names is not None:
            raise ValueError('指定视频请使用 stage-videos')
        return pack.extract(dest, action == 'stage-videos', names, **options)
    raise ValueError('未知 Godot 操作')


if __name__ == '__main__':
    try:
        result = dispatch(**json.loads(sys.stdin.readline().lstrip('\ufeff')))
        print(json.dumps(result, ensure_ascii=False))
    except Exception as exc:
        print(str(exc), file=sys.stderr)
        sys.exit(1)
