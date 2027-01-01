"""Ordered, bounded DiffCut processing for independent RGBA image sources."""
import io
from collections import Counter, OrderedDict, deque
from dataclasses import dataclass
from threading import Lock

import numpy as np
from PIL import Image

import codec
import pixels


@dataclass(slots=True)
class Frame:
    size: tuple[int, int]
    raw: bytes | bytearray
    metadata: object = None
    features: tuple[int, np.ndarray] | None = None

    def __post_init__(self):
        if len(self.raw) != codec._size(*self.size):
            raise ValueError('Incorrect RGBA frame length')

    def image(self):
        return Image.frombuffer('RGBA', self.size, self.raw, 'raw', 'RGBA', 0, 1)


def describe(frame, keep_pixels):
    width, height = frame.size
    features = frame.features
    if features is None and keep_pixels:
        features = pixels.features(frame.raw, width, height)
    if features is None:
        small = frame.image().resize((9, 8), Image.Resampling.LANCZOS)
        background = Image.new('RGBA', (9, 8), (127, 127, 127, 255))
        gray = np.asarray(Image.alpha_composite(background, small).convert('L'))
        dhash = int.from_bytes(np.packbits(gray[:, 1:] > gray[:, :-1]).tobytes(), 'big')
        rgba = np.frombuffer(frame.raw, '<u4').reshape(height, width)
        sample = rgba[::max(1, height // 48), ::max(1, width // 48)].copy()
    else:
        dhash, sample = features
    record = dict(width=width, height=height, dhash=dhash, sample=sample)
    if keep_pixels:
        record.update(raw=frame.raw, metadata=frame.metadata)
    return record


def ordered_map(pool, fn, items, window, duplicates=None):
    """Share futures only while their inputs occupy the active window."""
    if window < 1:
        raise ValueError('Invalid processing window')
    duplicates = duplicates or {}
    pending = deque()
    active = {}
    uses = Counter()
    source = iter(items)
    while True:
        while len(pending) < window:
            try:
                item = next(source)
            except StopIteration:
                break
            key = duplicates.get(item, item)
            if key not in active:
                active[key] = pool.submit(fn, item)
            pending.append(key)
            uses[key] += 1
        if not pending:
            return
        key = pending.popleft()
        uses[key] -= 1
        if uses[key]:
            yield active[key].result()
        else:
            del uses[key]
            yield active.pop(key).result()


def match(paths, records, on_pair, on_base):
    index = pixels.CandidateIndex(6)
    refs = {}
    pairs = []
    skipped = 0
    for i, record in enumerate(records):
        if i and i % 500 == 0:
            print('图片分析与差分校验', i, '/', len(paths), flush=True)
        if record is None:
            skipped += 1
            continue
        near = index.query(record, 16)
        if near:
            sample = record['sample']
            distance, best = min((np.count_nonzero(sample != refs[j]), j) for j in near)
            if distance <= 0.6 * sample.size:
                pairs.append((paths[i], paths[best]))
                if on_pair:
                    on_pair(paths[i], paths[best], record)
                continue
        if on_base:
            on_base(paths[i], (record['width'], record['height']), record['raw'])
        refs[i] = record['sample']
        index.add(i, record)
    print('候选配对', len(pairs), '保留特殊格式或超大图片', skipped, flush=True)
    return pairs


@dataclass(slots=True)
class Reference:
    size: tuple[int, int]
    raw: bytes
    digest: bytes | None = None


class ReferenceCache:
    """Evict the digest with its pixels. Serialize only competing cache misses."""
    def __init__(self, decode, capacity=128 << 20):
        self.decode = decode
        self.capacity = capacity
        self.entries = OrderedDict()
        self.used = 0
        self.lock = Lock()
        self.loads = [Lock() for _ in range(64)]

    def remember(self, path, size, raw):
        ref = Reference(size, bytes(raw))
        with self.lock:
            if path in self.entries:
                return self.entries[path]
            if len(raw) > self.capacity:
                return ref
            while self.used + len(raw) > self.capacity:
                self.used -= len(self.entries.popitem(last=False)[1].raw)
            self.entries[path] = ref
            self.used += len(raw)
        return ref

    def get(self, path):
        with self.loads[hash(path) % len(self.loads)]:
            with self.lock:
                ref = self.entries.get(path)
                if ref is not None:
                    self.entries.move_to_end(path)
            if ref is None:
                frame = self.decode(path)
                ref = self.remember(path, frame.size, frame.raw)
            if ref.digest is None:
                ref.digest = codec._digest(ref.raw)
            return ref


def encode_webp(frame, lossy, method, quality, profile, limit):
    image = frame.image()
    stream = io.BytesIO()
    image.save(stream, format='WEBP', lossless=not lossy, quality=quality, method=method,
               exact=True, alpha_quality=100, icc_profile=profile or b'')
    data = stream.getvalue()
    if len(data) >= limit:
        return None
    with Image.open(io.BytesIO(data)) as check:
        if check.format != 'WEBP' or check.size != frame.size or check.info.get('icc_profile') != profile:
            return None
        decoded = check.convert('RGBA')
        if lossy:
            if decoded.getchannel('A').tobytes() != image.getchannel('A').tobytes():
                return None
        elif decoded.tobytes() != frame.raw:
            return None
    return data


class ImageAdapter:
    """Implement decode, prepare and write for a new source and storage format."""

    def decode(self, path) -> Frame:
        raise NotImplementedError

    def prepare(self, path, base, record):
        """Return the maximum payload length and the output manifest entry."""
        raise NotImplementedError

    def write(self, path, payload) -> bytes:
        """Write the payload and return its readback for verification."""
        raise NotImplementedError

    def plan(self, paths, pool, on_pair, window, on_base, duplicates):
        def analyze(path):
            return describe(self.decode(path), True)

        records = ordered_map(pool, analyze, paths, window, duplicates)
        return match(paths, records, on_pair, on_base)


def run(paths, pool, workers, level, duplicates, adapter, copy, defer_copy, strategy=0):
    """The adapter supplies decoded bases, output budget and verified storage I/O."""
    cache = ReferenceCache(adapter.decode)
    sizes = {}
    members = []
    replaced = set()
    jobs = deque()

    def encode(path, base, record):
        ref = cache.get(base)
        size = record['width'], record['height']
        if ref.size != size:
            raise ValueError('图片尺寸已变化')
        limit, member = adapter.prepare(path, base, record)
        raw = record['raw']
        if strategy == 3 and raw != ref.raw:
            return adapter.write_atlas(path,base,record,ref,member,limit)
        payload = pixels.encode(ref.raw, raw, *size, level, max_size=limit, base_digest=ref.digest, strategy=0 if strategy==3 else strategy)
        if payload is None:
            return None
        if payload[9] == codec._SAME and hasattr(adapter, 'exact_copy'):
            adapter.exact_copy(path,base,member,payload,limit)
            if strategy == 3 and 'exactFile' not in member:
                return None
        stored = adapter.write(path, payload)
        if codec.decode(ref.raw, stored, *size, restore=pixels.restore) != raw:
            raise ValueError('像素校验失败')
        return member

    def collect():
        path, job = jobs.popleft()
        member = job.result()
        if member is not None:
            members.append(member)
            replaced.add(path)
        elif not defer_copy:
            copy(path)

    def queue_pair(path, base, record):
        if defer_copy:
            sizes[path] = len(record['raw'])
        if len(jobs) >= workers:
            collect()
        jobs.append((path, pool.submit(encode, path, base, record)))

    def keep_base(path, size, raw):
        cache.remember(path, size, raw)
        if defer_copy:
            sizes[path] = len(raw)
        else:
            copy(path)

    adapter.plan(paths, pool, queue_pair, workers * 2, keep_base, duplicates)
    while jobs:
        collect()
    return members, replaced, sizes
