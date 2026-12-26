"""Opt-in UnityFS texture delta archive, with exact offline and range restoration."""
import hashlib
import io
import json
import lzma
import os
from pathlib import Path
import shutil
import struct
import tempfile
import zlib
from collections import defaultdict, deque
from concurrent.futures import ThreadPoolExecutor, wait

import pack

MAGIC = b'DCTUFS01'
MAGIC64 = b'DCTUFS02'
SUFFIX = '.dcu'
MAX_RAW32 = (1 << 32) - 1
MAX_RAW = (1 << 63) - 1
MEMORY_LIMIT = 256 << 20
LZMA2_FILTERS = [{
    'id': lzma.FILTER_LZMA2, 'dict_size': 1 << 23,
    'lc': 3, 'lp': 0, 'pb': 2,
    'mode': lzma.MODE_NORMAL, 'mf': lzma.MF_BT4, 'nice_len': 123,
}]


def raw_buffer(size, scratch):
    import numpy as np
    if size <= MEMORY_LIMIT:
        return np.empty(size, dtype=np.uint8)
    # Large player archives should not require a full contiguous RAM allocation.
    return np.memmap(scratch, dtype=np.uint8, mode='w+', shape=(size,))


def collect_textures(objects, nodes, groups, asset_offset=None):
    for obj in objects:
        if obj.type.name != 'Texture2D':
            continue
        try:
            texture = obj.read()
        except (ValueError, EOFError, TypeError, AttributeError, struct.error, NotImplementedError) as error:
            print('跳过无法解析的纹理', obj.path_id, error, flush=True)
            continue
        stream = getattr(texture, 'm_StreamData', None)
        if stream and stream.size:
            name = str(stream.path).replace('\\', '/').rsplit('/', 1)[-1]
            node = nodes.get(name)
            size = stream.size
            if size < 32768 or not node or not 0 <= stream.offset <= node[1] - size:
                continue
            offset = node[0] + stream.offset
        elif asset_offset is not None:
            # Inline Texture2D data: locate the exact serialized bytes, without
            # guessing field offsets that vary across Unity versions.
            image = getattr(texture, 'image_data', None)
            if not image or len(image) < 32768:
                continue
            size = len(image)
            raw = obj.get_raw_data()
            local = raw.find(image)
            if local < 0 or raw.rfind(image) != local:
                continue
            offset = asset_offset + obj.byte_start + local
        else:
            continue
        key = (texture.m_Width, texture.m_Height, texture.m_TextureFormat,
               getattr(texture, 'm_MipCount', 1), size)
        groups[key].add(offset)


def texture_groups(groups):
    return [(sorted(offsets), key[-1]) for key, offsets in groups.items() if len(offsets) > 1]


def has_hidc(path):
    previous = b''
    with path.open('rb') as stream:
        try:
            while block := stream.read(1 << 20):
                previous = pack.check_hidc(block, previous)
        except pack.PreserveHIDC:
            return True
    return False


def loose_ranges(nodes):
    import UnityPy
    layout = {}
    preserved = set()
    offset = 0
    for name, path, _ in nodes:
        size = path.stat().st_size
        if has_hidc(path):
            preserved.add(name)
            print('保留 HIDC 原始节点', name, flush=True)
        else:
            layout[name] = offset, size
        offset += size
    pack.require(offset <= MAX_RAW, '散装资源总长度超过差分索引的 64 位地址范围')
    groups = defaultdict(set)
    for name, path, kind in nodes:
        if kind != 4 or name in preserved:
            continue
        try:
            objects = UnityPy.load(path.read_bytes()).objects
        except (ValueError, EOFError, TypeError, NotImplementedError, struct.error) as error:
            print('保留无法解析的序列化节点', name, error, flush=True)
            continue
        collect_textures(objects, layout, groups, layout[name][0])
    return texture_groups(groups), preserved


def ranges(path, directory):
    import UnityPy
    table = io.BytesIO(directory)
    nodes = {}
    for _ in range(int.from_bytes(table.read(4), 'big')):
        offset, length, _ = struct.unpack('>QQI', table.read(20))
        name = pack._cstr(table)
        nodes[name] = offset, length
    if not any(name.endswith('.resS') for name in nodes):
        return []
    groups = defaultdict(set)
    env = UnityPy.load(path.read_bytes())
    collect_textures(env.objects, nodes, groups)
    return texture_groups(groups)


def pairs(raw, groups):
    import numpy as np
    # Keep one-hop bases. Include mipmaps and any hidden color channels in the XOR.
    occupied = []
    for offsets, size in groups:
        bases = []
        for offset in offsets:
            if any(a < offset + size and offset < b for a, b in occupied):
                continue
            occupied.append((offset, offset + size))
            sample = raw[offset:offset + size:max(1, size // 8192)].copy()
            if bases:
                distance, base = min((np.count_nonzero(sample != data), start) for start, data in bases)
                if distance < len(sample) * 0.92:
                    yield offset, base, size
                    continue
            bases.append((offset, sample))


def compress(data, level):
    if level == 1:
        filters = LZMA2_FILTERS
        if len(data) <= pack.BLOCK:
            filters = [dict(filters[0], dict_size=pack.BLOCK)]
        return lzma.compress(data, format=lzma.FORMAT_XZ, filters=filters)
    return pack._lz4().compress(data, mode='high_compression', compression=level, store_size=False)


def encode_block(job, preferred=9, known_lz4=False):
    original, raw, transformed, level, repack_plain, plain_size = job
    if raw is None:
        return original, 0, 0, 0
    if transformed == raw and (level != 1 or not repack_plain):
        return original, 0, 0, 0
    # Only pack_loose owns the encoder for its temporary LZ4HC source.
    # For vendor bundles a previous match only changes the order of attempts.
    standard = original if known_lz4 else None
    rebuild = 9
    if not known_lz4:
        for rebuild in dict.fromkeys((preferred, 9, 12, 10, 3)):
            candidate = compress(raw, rebuild)
            if rebuild == 9:
                standard = candidate
            if candidate == original:
                break
        else:
            return original, 0, 0, 0
    delta = compress(transformed, level) if transformed != raw else None
    # A verified LZMA1 block gives a close reference for the XZ alternative.
    # Keep a margin for codec differences and measure close contests exactly.
    if plain_size and delta is not None:
        reference = min(len(original), plain_size)
        if len(delta) * 10 < reference * 9:
            return delta, rebuild, reference - len(delta), len(original) - len(delta)
    plain = standard if level == 9 and standard is not None else compress(raw, level)
    baseline = min(len(original), len(plain))
    if delta is None:
        delta = plain
    if len(delta) >= baseline:
        if len(plain) < len(original):
            return plain, rebuild, 0, len(original) - len(plain)
        return original, 0, 0, 0
    return delta, rebuild, baseline - len(delta), len(original) - len(delta)


def encode(src, out, codec, pool, *, groups=None, plain_blocks=None, known_lz4=False):
    import numpy as np
    level = {'lzma': 1, 'lz4hc': 9}[codec]
    with src.open('rb') as stream, tempfile.TemporaryFile(dir=out.parent) as scratch:
        _, blocks, directory, _, _ = pack.bundle_header(stream)
        start = stream.tell()
        if plain_blocks and (level != 1 or len(plain_blocks) != len(blocks) or
                             any(a[0] != b[0] for a, b in zip(plain_blocks, blocks))):
            plain_blocks = None
        total = sum(b[0] for b in blocks)
        # UnityPy loads whole existing bundles. Loose inputs already have a node index.
        if total > MAX_RAW or (groups is None and total > 1 << 30) or any(n > 4 << 20 for n, _, _ in blocks):
            return None
        generated = groups is not None
        # A generated loose-player source has no historical LZ4 bytes to keep.
        # Its XZ candidate can therefore recompress every block, not only the
        # blocks whose bytes changed through XOR.
        repack_plain = generated and level == 1
        if not generated:
            groups = ranges(src, directory)
        if not groups:
            return None
        raw = raw_buffer(total, scratch)
        pos = 0
        previous = b''
        for n, c, mode in blocks:
            block = pack.decode_block(stream.read(c), n, mode & 63)
            # Generated sources have already excluded HIDC node by node.
            if not generated:
                previous = pack.check_hidc(block, previous)
            raw[pos:pos+n] = np.frombuffer(block, dtype=np.uint8)
            pos += n
        spans = deque(sorted(pairs(raw, groups)))
        if not spans:
            return None
        stream.seek(0)
        header = stream.read(start)
        source_hash = hashlib.sha256(header)
        records = []
        accepted = set()
        saved = gross = pos = 0
        # Ordinary UnityFS stores incompressible blocks verbatim. Charge the
        # temporary LZ4 expansion to the candidate before publishing a DCU.
        expansion = sum(max(0, packed-n) for n, packed, _ in blocks) if generated else 0
        with tempfile.TemporaryFile(dir=out.parent) as body:
            pending = deque()
            preferred = 9

            def write_next():
                nonlocal saved, gross, preferred
                n, mode, changes, job = pending.popleft()
                data, rebuild, gain, difference = job.result()
                if rebuild and level == 1:
                    preferred = rebuild
                if not gain:
                    changes = []
                accepted.update(change[3] for change in changes)
                records.append([n, len(data), mode & 63, rebuild, [list(change[:3]) for change in changes]])
                body.write(data)
                saved += gain
                gross += difference

            for index, (n, c, mode) in enumerate(blocks):
                original = stream.read(c)
                source_hash.update(original)
                changes = []
                while spans and spans[0][0] + spans[0][2] <= pos:
                    spans.popleft()
                current = updated = None
                if mode & 63 in (2, 3):
                    for target, base, size in spans:
                        if target >= pos+n:
                            break
                        lo, hi = max(pos, target), min(pos+n, target+size)
                        if lo < hi:
                            changes.append((lo-pos, base+lo-target, hi-lo, target))
                    if changes or repack_plain:
                        current = raw[pos:pos+n].tobytes()
                        updated = current
                    if changes:
                        transformed = raw[pos:pos+n].copy()
                        for local, ref, length, _ in changes:
                            transformed[local:local+length] ^= raw[ref:ref+length]
                        updated = transformed.tobytes()
                plain_size = plain_blocks[index][1] if plain_blocks else None
                inputs = original, current, updated, level, repack_plain, plain_size
                job = pool.submit(encode_block, inputs, preferred, known_lz4)
                pending.append((n, mode, changes, job))
                pos += n
                if len(pending) >= 32:
                    write_next()
            while pending:
                write_next()
            if not accepted:
                return None
            tail = stream.read()
            source_hash.update(tail)
            meta = [source_hash.hexdigest(), level, len(header), len(tail), records]
            table = zlib.compress(json.dumps(meta, separators=(',', ':')).encode())
            magic = MAGIC64 if total > MAX_RAW32 else MAGIC
            overhead = len(magic) + 4 + len(table)
            if saved <= overhead or gross <= overhead + expansion:
                return None
            with out.open('xb') as dest:
                dest.write(magic + struct.pack('<I', len(table)) + table + header)
                body.seek(0)
                shutil.copyfileobj(body, dest)
                dest.write(tail)
            verify_encoded(out, stream, blocks, raw, meta, pool)
            return dict(textures=len(accepted), blocks=sum(bool(r[4]) for r in records),
                        saved=gross-overhead-expansion, delta_gain=min(saved, gross-expansion)-overhead,
                        sha256=meta[0])


def read_table(stream):
    magic = stream.read(8)
    pack.require(magic in (MAGIC, MAGIC64), 'Invalid archive')
    limit = MAX_RAW if magic == MAGIC64 else MAX_RAW32
    size = int.from_bytes(stream.read(4), 'little')
    pack.require(0 < size <= 16 << 20, 'Invalid table size')
    decoder = zlib.decompressobj()
    table = decoder.decompress(stream.read(size), 64 << 20)
    pack.require(decoder.eof and not decoder.unused_data, 'Invalid compressed table')
    digest, level, start, tail, records = json.loads(table)
    total = sum(row[0] for row in records)
    pack.require(0 < total <= limit and level in (1, 9) and 0 <= start <= 65 << 20 and 0 <= tail <= 64 << 20, 'Invalid archive bounds')
    for n, c, mode, rebuild, changes in records:
        pack.require(0 < n <= 4 << 20 and 0 < c <= 8 << 20, 'Invalid block length')
        pack.require(rebuild in (0, 3, 9, 10, 12) and (rebuild or not changes), 'Invalid encoder')
    return digest, level, start, tail, records


def decode_payload(data, record, level):
    n, c, mode, rebuild, _ = record
    pack.require(len(data) == c, 'Truncated block')
    if rebuild and level == 1:
        dec = lzma.LZMADecompressor(format=lzma.FORMAT_XZ, memlimit=64 << 20)
        plain = dec.decompress(data, max_length=n+1)
        pack.require(dec.eof and not dec.unused_data and len(plain) == n, 'Invalid XZ block')
        return plain
    return pack.decode_block(data, n, 3 if rebuild else mode)


def restore_file(src, out, pool):
    import numpy as np
    with src.open('rb') as stream, out.open('xb') as dest, tempfile.TemporaryFile(dir=out.parent) as scratch:
        digest, level, start, tail, records = read_table(stream)
        # Mark blocks that are used as XOR bases, including same-block and
        # cross-block references. Other blocks need no scratch writes.
        from bisect import bisect_right
        offsets = [0]
        for record in records:
            offsets.append(offsets[-1] + record[0])
        refs = [0] * len(offsets)
        for pos, (n, _, _, _, changes) in zip(offsets, records):
            for local, ref, length in changes:
                pack.require(0 < length <= n and 0 <= local <= n-length and 0 <= ref <= pos+local-length, 'Invalid reference')
                refs[bisect_right(offsets, ref)-1] += 1
                refs[bisect_right(offsets, ref+length-1)] -= 1
        raw = raw_buffer(offsets[-1], scratch)
        decoding, pending = deque(), deque()

        def flush_one():
            data, job = pending.popleft()
            dest.write(job.result() if job else data)

        def resolve():
            i, needed, data, job = decoding.popleft()
            pos, end = offsets[i:i+2]
            _, _, _, rebuild, changes = records[i]
            if job:
                plain = job.result()
                if needed:
                    current = raw[pos:end]
                    current[:] = np.frombuffer(plain, dtype=np.uint8)
                elif changes:
                    current = np.frombuffer(bytearray(plain), dtype=np.uint8)
                for local, ref, length in changes:
                    current[local:local+length] ^= raw[ref:ref+length]
                if rebuild:
                    if changes:
                        plain = current.tobytes()
                    pending.append((None, pool.submit(compress, plain, rebuild)))
            if not rebuild:
                pending.append((data, None))
            if len(pending) >= 16:
                flush_one()

        def read_exact(size):
            data = stream.read(size)
            pack.require(len(data) == size, 'Truncated archive')
            return data

        dest.write(read_exact(start))
        active = 0
        for i, record in enumerate(records):
            active += refs[i]
            data = read_exact(record[1])
            # Verbatim blocks with no dependants are covered by the final
            # file digest. Only decode those needed for reconstruction.
            job = pool.submit(decode_payload, data, record, level) if active or record[3] else None
            decoding.append((i, active, data if not record[3] else None, job))
            if len(decoding) >= 16:
                resolve()
        while decoding:
            resolve()
        while pending:
            flush_one()
        dest.write(read_exact(tail))
        pack.require(not stream.read(1), 'Unexpected trailing bytes')
    pack.require(pack.digest_file(out) == digest, 'UnityFS SHA-256 mismatch')
    return digest


def verify_encoded(archive, source, blocks, raw, meta, pool):
    """Check the saved DCU against the exact inputs of the successful LZ4 matches."""
    import numpy as np

    def check_block(data, record, pos):
        n, _, _, _, changes = record
        restored = np.frombuffer(decode_payload(data, record, level), dtype=np.uint8)
        if changes:
            restored = restored.copy()
            for local, ref, length in changes:
                pack.require(0 < length <= n and 0 <= local <= n-length and
                             0 <= ref <= pos+local-length, 'Invalid reference')
                restored[local:local+length] ^= raw[ref:ref+length]
        pack.require(np.array_equal(restored, raw[pos:pos+n]), '差分块回读与原始数据不一致')

    # The table binds each verified input to its exact rebuild level. Re-read
    # unchanged payloads verbatim and hash the source again to catch mutations.
    with archive.open('rb') as stream:
        magic = MAGIC64 if len(raw) > MAX_RAW32 else MAGIC
        pack.require(stream.read(8) == magic, '差分版本回读失败')
        stream.seek(0)
        table = read_table(stream)
        pack.require(list(table) == meta, '差分索引回读失败')
        digest, level, start, tail, records = table
        source.seek(0)
        header = stream.read(start)
        pack.require(header == source.read(start), '差分头部回读失败')
        original_hash = hashlib.sha256(header)
        pos = 0
        pending = deque()
        try:
            for record, (n, packed, _) in zip(records, blocks, strict=True):
                data = stream.read(record[1])
                original = source.read(packed)
                if record[3]:
                    pending.append(pool.submit(check_block, data, record, pos))
                    if len(pending) >= 16:
                        pending.popleft().result()
                else:
                    pack.require(data == original, '原始块回读失败')
                original_hash.update(original)
                pos += n
        finally:
            # Wait even on read/decode errors before releasing the raw memory map.
            wait(pending)
        for job in pending:
            job.result()
        ending = stream.read(tail)
        pack.require(ending == source.read() and not stream.read(1), '差分尾部回读失败')
        original_hash.update(ending)
        pack.require(original_hash.hexdigest() == digest, 'UnityFS SHA-256 mismatch')


def verified_delta(source, target, codec, pool, temporary, *, groups=None, plain_blocks=None, known_lz4=False):
    archive = target.with_name(target.name + SUFFIX)
    return encode(source, archive, codec, pool, groups=groups, plain_blocks=plain_blocks,
                  known_lz4=known_lz4)


def choose_delta(target, result, plain_size=None):
    """Compare verified files, including headers, padding, and the entire DCU index."""
    archive = target.with_name(target.name + SUFFIX)
    if plain_size is None:
        plain_size = target.stat().st_size
    size = archive.stat().st_size
    print(target.name, '普通打包', plain_size, '字节，差分打包', size, '字节', flush=True)
    if size >= plain_size:
        archive.unlink()
        print('差分未缩小，采用普通包', target.name, flush=True)
        return False
    target.unlink()
    result.update(delta_gain=plain_size-size, plain_bytes=plain_size, archive_bytes=size)
    return True


def plain_lz4(source, target):
    """Reuse the generated LZ4 stream, undoing only forced block expansion."""
    with source.open('rb') as stream, target.open('xb') as dest:
        prefix, blocks, directory, padding, base = pack.bundle_header(stream)
        pack.require(not padding, '临时主容器布局异常')
        if all(mode == 0 or c < n for n, c, mode in blocks):
            stream.seek(0)
            shutil.copyfileobj(stream, dest, 1 << 20)
            return
        entries = [(n, n, 0) if c >= n else (n, c, mode) for n, c, mode in blocks]
        info = bytes(16) + struct.pack('>I', len(entries))
        info += b''.join(struct.pack('>IIH', *entry) for entry in entries) + directory
        index = pack._lz4().compress(info, store_size=False)
        total = base + len(index) + sum(c for _, c, _ in entries)
        header = prefix + struct.pack('>QIII', total, len(index), len(info), 0x42)
        dest.write(header.ljust(base, b'\0') + index)
        for n, c, mode in blocks:
            block = stream.read(c)
            if mode and c >= n:
                block = pack.decode_block(block, n, mode)
            dest.write(block)


def pack_loose(nodes, target, codec, pool, temporary, workers):
    pack.require(any(name == 'globalgamemanagers' and flag == 4 for name, _, flag in nodes),
                 'globalgamemanagers 无效，无法生成可启动的 UnityFS 容器。')
    version = pack.player_revision(nodes)
    groups, preserved = loose_ranges(nodes)
    print('Unity 散装资源差分', len(nodes), '个节点，候选纹理',
          sum(len(offsets) for offsets, _ in groups), '张', flush=True)
    result = None
    if groups:
        # DCU requires individually reproducible LZ4 blocks even for XZ storage.
        source = temporary/'data.unity3d'
        pack.build_bundle(nodes, source, version, delta_source=True, workers=workers, store_raw=preserved,
                          block_size=4 * 1024 * 1024 if codec == 'lzma' else None)
        pack.verify_bundle(source, nodes)
        result = verified_delta(source, target, codec, pool, temporary, groups=groups, known_lz4=True)
        if codec == 'lz4hc':
            plain_lz4(source, target)
        source.unlink()
    # Ordinary LZMA1 and DCU XZ are different streams, even on equal block cuts.
    if not groups or codec != 'lz4hc':
        print('生成并校验普通主容器', codec, flush=True)
        pack.build_bundle(nodes, target, version, codec=codec, workers=workers, store_raw=preserved)
    pack.verify_bundle(target, nodes)
    if result and choose_delta(target, result):
        result['saved'] = result['delta_gain']
        return result
    return None


def compare_existing(stage, data, results, codec, *, loose, pool, prefer_delta):
    """Use the regular UnityFS packer's CRC and catalog rules for the baseline."""
    main = data/'data.unity3d'
    if not loose and main.is_file():
        candidate = stage.parent/'ordinary.unity3d'
        try:
            original = pack.scan_bundle(main, candidate, codec, block_pool=pool)
        except pack.PreserveHIDC:
            print('保留 HIDC 主容器', flush=True)
        else:
            if candidate.stat().st_size < main.stat().st_size:
                pack.require(pack.scan_bundle(candidate) == original, '普通主容器回读失败')
                candidate.replace(main)
        finally:
            candidate.unlink(missing_ok=True)
    for name in list(results):
        if not choose_delta(stage/name, results[name]):
            del results[name]
    pack.process_bundles(data, codec, block_pool=pool, prefer_delta=prefer_delta)


def repack_staged(stage, data, root, dest, codec, pool, workers, *, delta, crunch, quality,
                  bundles, try_delta, restored):
    """The input layout is already flattened. Only publish the new output layout."""
    main = data/'data.unity3d'
    temporary = stage.parent
    selected = {}
    converted = False
    pack.require(main.is_file(), '找不到已还原的 Unity 主容器')
    try:
        if delta or crunch:
            nodes = pack.extract_player(main, temporary/'nodes')
            if delta:
                target = temporary/'repacked.unity3d'
                result = pack_loose(nodes, target, codec, pool, temporary, workers)
                if result:
                    main.unlink()
                    target.with_name(target.name+SUFFIX).rename(main.with_name(main.name+SUFFIX))
                    selected[str(main.relative_to(stage))] = result
                else:
                    target.replace(main)
            else:
                version = pack.player_revision(nodes)
                nodes = pack.crunch_player(nodes, temporary, quality, workers)
                target = temporary/'crunch.unity3d'
                pack.build_bundle(nodes, target, version, codec=codec, workers=workers)
                pack.verify_bundle(target, nodes)
                target.replace(main)
            converted = True
        else:
            converted = pack.convert_main(main, codec, pool)
    except pack.PreserveHIDC as exc:
        print(exc, main.name, flush=True)
    stats = None
    if delta:
        # DCU can only reconstruct LZ4 blocks. Convert verified slow bundles
        # first, so their updated catalogue describes the exact DCU source.
        stats = pack.process_bundles(data, 'lz4hc', block_pool=pool, fast_load=True)
        candidates = {}
        for path in pack.bundle_files(data):
            if path.stat().st_size >= 256000:
                item = try_delta(path, path)
                if item:
                    candidates[path] = item
        if codec == 'lzma':
            sizes = {p: p.with_name(p.name+SUFFIX).stat().st_size for p in candidates}
            stats = pack.process_bundles(data, codec, block_pool=pool, delta_sizes=sizes)
            stats.pop('plain_sizes', None)
        for path, item in candidates.items():
            if choose_delta(path, item):
                selected[str(path.relative_to(stage))] = item
    elif bundles:
        stats = pack.process_bundles(data, codec, block_pool=pool, fast_load=codec == 'lz4hc')
    pack.require(restored or converted or selected or (stats and stats['processed']),
                 '没有可安全转换的资源，已保留当前游戏。')
    if converted:
        pack.update_pack_info(stage, root, dest, codec, stats, crunch=crunch)
    return selected


def process(root, data, dest, codec, restore=False, workers=6, library=False, repack=False,
            *, delta=False, crunch=False, quality=255, bundles=True):
    """Build a private storage tree or materialize a standalone player tree."""
    dest = Path(dest).resolve()
    pack.require(root not in dest.parents and not os.path.lexists(dest), '请选择独立的新目录')
    pack.require(type(workers) is int and 1 <= workers <= 16, '无效线程数')
    pack.validate_tree(root)
    storage = root/'.diffcut-unity'
    if repack:
        pack.require(restore and codec in ('lz4hc','lzma') and not (crunch and delta),
                     '重打包参数无效，图片差分不能与 Crunch 同时启用')
    plain_repack = repack and not library
    if library and not restore:
        pack.require(not storage.exists(), '目标已包含 Unity 差分库')
    def output_path(path):
        if library and restore and storage in path.parents:
            return path.relative_to(storage)
        return path.relative_to(root)
    files = sorted(p for p in root.rglob('*') if p.is_file())
    loose = not restore and not (data/'data.unity3d').exists() and (data/'globalgamemanagers').is_file()
    compare = loose or (library and not restore and (data/'data.unity3d').is_file())
    if loose:
        # Match the standalone packer's exclusions, without touching source files.
        files = [p for p in files if p.suffix.lower() not in pack.ARCHIVES
                 and not pack.is_void(root, p.relative_to(root))]
    archives = {p for p in files if p.suffix.lower() == SUFFIX}
    pack.require(bool(archives) == (restore and not plain_repack), '请确认源目录和操作模式')
    dest.parent.mkdir(parents=True, exist_ok=True)
    results = {}
    with tempfile.TemporaryDirectory(dir=dest.parent, prefix='.unity-diff-') as folder:
        temporary = Path(folder)
        stage = temporary / 'output'
        stage.mkdir()
        for directory in root.rglob('*'):
            if directory.is_dir():
                if loose and pack.is_void(root, directory.relative_to(root)):
                    continue
                if library and restore and directory == storage:
                    continue
                (stage / output_path(directory)).mkdir(exist_ok=True, parents=True)
        loose_result = None
        with ThreadPoolExecutor(workers) as pool:
            if loose:
                nodes, _, _ = pack.classify(data)
                main = data.relative_to(root)/'data.unity3d'
                loose_result = pack_loose(nodes, stage/main, codec, pool, temporary, workers)
                # Only omit nodes already verified in the generated container.
                bundled = {path for _, path, _ in nodes}
                files = [path for path in files if path not in bundled]

            def try_delta(path, target, plain_blocks=None):
                archive = target.with_name(target.name + SUFFIX)
                try:
                    return verified_delta(path, target, codec, pool, temporary, plain_blocks=plain_blocks)
                except (ValueError, struct.error, NotImplementedError, pack._lz4().LZ4BlockError) as error:
                    if archive.exists():
                        raise
                    print('保留原文件', path.relative_to(stage if repack else root), error, flush=True)
                    return None

            def prefer_delta(target, recompressed):
                relative = target.relative_to(stage)
                source = root / relative
                if source.stat().st_size < 256000:
                    return False
                plain_blocks = None
                if recompressed and codec == 'lzma':
                    with target.open('rb') as stream:
                        plain_blocks = pack.bundle_header(stream)[1]
                result = try_delta(source, target, plain_blocks)
                if result and choose_delta(target, result):
                    results[str(relative)] = result
                    return True
                return False

            for path in files:
                relative = output_path(path)
                target = stage / relative
                if repack and relative == Path('.diffcut-size.txt'):
                    continue
                if path in archives:
                    target = target.with_suffix('')
                    pack.require(data in path.parents and (target.name == 'data.unity3d' or target.suffix.lower() == '.bundle'), '未知归档')
                    results[str(relative)] = restore_file(path, target, pool)
                    continue
                # In comparison mode the ordinary pass supplies the verified
                # block sizes before deciding whether to retain each Bundle.
                eligible = path == data / 'data.unity3d' or (
                    not compare and data in path.parents and path.suffix.lower() == '.bundle')
                if not restore and eligible and path.stat().st_size >= 256000:
                    result = try_delta(path, target)
                    if result:
                        results[str(relative)] = result
                        if not compare:
                            continue
                with path.open('rb') as reader, target.open('xb') as writer:
                    shutil.copyfileobj(reader, writer, 1 << 20)
                pack.require(target.stat().st_size == path.stat().st_size, '文件复制失败')
            if repack:
                print('还原完成，开始重打包', codec.upper(), flush=True)
                results = repack_staged(stage, stage/data.name, root, dest, codec, pool, workers,
                                        delta=delta, crunch=crunch, quality=quality, bundles=bundles,
                                        try_delta=try_delta, restored=bool(archives))
            if compare:
                compare_existing(stage, stage/data.relative_to(root), results, codec,
                                 loose=loose, pool=pool, prefer_delta=prefer_delta)
        if loose_result:
            results[str(main)] = loose_result
        pack.require(results or compare or repack, '未找到可用的差分资源')
        if not restore or repack:
            for name, item in results.items():
                print('差分完成', name, '纹理', item['textures'], '块', item['blocks'],
                      '差分净节省', item['delta_gain'], '字节', flush=True)
        if results and (repack or (library and not restore)):
            # Keep writable files outside the smallest common read-only subtree.
            source = Path(os.path.commonpath([p.parent for p in stage.rglob('*.dcu')]))
            target = stage/storage.name/source.relative_to(stage)
            target.parent.mkdir(parents=True, exist_ok=True)
            source.rename(target)
        stage.rename(dest)
    return results
