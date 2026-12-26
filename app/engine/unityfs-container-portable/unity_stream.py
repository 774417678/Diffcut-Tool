"""Read original UnityFS byte ranges from a DCTUFS01 archive."""
from bisect import bisect_right
from collections import OrderedDict
import io
import os
import struct
from threading import RLock

import pack
import unity_diff


class BlockCache:
    """One byte budget for decoded bases and rebuilt blocks across a session."""
    def __init__(self, limit=64 << 20):
        self.limit = limit
        self.items = OrderedDict()
        self.used = self.peak = self.hits = 0
        self.lock = RLock()

    def fetch(self, key, load):
        if key in self.items:
            self.hits += 1
            self.items.move_to_end(key)
            return self.items[key]
        data = load()
        if len(data) <= self.limit:
            while self.used + len(data) > self.limit:
                self.used -= len(self.items.popitem(last=False)[1])
            self.items[key] = data
            self.used += len(data)
            self.peak = max(self.peak, self.used)
        return data


class Archive:
    def __init__(self, path, cache, *, direct=False):
        self.path = path
        self.cache = cache
        self.identity = object()
        self.requests = self.bytes_read = self.rebuilds = 0
        self.delta_blocks = set()
        with path.open('rb') as stream:
            self.wide = stream.read(8) == unity_diff.MAGIC64
            stream.seek(0)
            self.digest, self.level, start, tail, self.records = unity_diff.read_table(stream)
            self.prefix = stream.tell()
            header = io.BytesIO(stream.read(start))
            stream.seek(-tail, os.SEEK_END)
            end = stream.tell()
            prefix, blocks, directory, padding, base = pack.bundle_header(header, archived_tail=stream.read(tail))
            pack.require(header.tell() == start and len(blocks) == len(self.records), 'DCU index mismatch')
        self.raw = [0]
        self.stored = [self.prefix + start]
        self.original = [start]
        targets = []
        for record, block in zip(self.records, blocks):
            n, c, mode, rebuild, changes = record
            size, packed, flags = block
            pack.require(n == size and mode == flags & 63 and (packed == c or rebuild and mode in (2, 3)),
                         'Invalid original block')
            for local, ref, length in changes:
                dest = self.raw[-1] + local
                pack.require(0 < length <= n and 0 <= local <= n-length and 0 <= ref <= dest-length,
                             'Invalid reference')
                pack.require(not targets or dest >= targets[-1], 'Overlapping targets')
                # Targets are ordered. The reference must be wholly inside an unchanged gap,
                # even if the base and the delta share the same physical block.
                index = bisect_right(targets, ref)
                pack.require(index % 2 == 0 and (index == len(targets) or ref+length <= targets[index]),
                             'Chained reference')
                targets.extend((dest, dest+length))
            self.raw.append(self.raw[-1] + n)
            self.stored.append(self.stored[-1] + c)
            self.original.append(self.original[-1] + packed)
        pack.require(self.stored[-1] == end, 'DCU payload size mismatch')
        self.size = self.original[-1] + tail
        self.virtual_header = None
        if direct:
            self._direct_layout(prefix, blocks, directory, padding, base)

    def _direct_layout(self, prefix, blocks, directory, padding, base):
        # Keep node offsets and the full uncompressed byte stream (including padding)
        # for Addressables CRC. Only blocks that would need recompression become raw.
        table = bytearray(16)
        table.extend(struct.pack('>I', len(blocks)))
        offsets = [0]
        for (n, length, flags), record in zip(blocks, self.records):
            if record[3]:
                length, flags = n, flags & 64
            table.extend(struct.pack('>IIH', n, length, flags))
            offsets.append(offsets[-1]+length)
        table.extend(directory)
        packed = pack._lz4().compress(table, store_size=False)
        start = base + len(packed)
        if padding:
            start = (start+15) & ~15
        self.size = start + offsets[-1]
        header = prefix + struct.pack('>QIII', self.size, len(packed), len(table), 0x42 | padding)
        self.virtual_header = (header.ljust(base, b'\0') + packed).ljust(start, b'\0')
        self.original = [start + offset for offset in offsets]

    @staticmethod
    def _read(stream, offset, length):
        stream.seek(offset)
        data = stream.read(length)
        pack.require(len(data) == length, 'Truncated archive')
        return data

    def _plain(self, stream, i):
        def load():
            data = self._read(stream, self.stored[i], self.records[i][1])
            return unity_diff.decode_payload(data, self.records[i], self.level)
        return self.cache.fetch((self.identity, i, 'plain'), load)

    def _rebuild(self, stream, i):
        _, _, _, level, changes = self.records[i]
        plain = self._plain(stream, i)
        if changes:
            import numpy as np
            current = np.frombuffer(plain, dtype=np.uint8).copy()
            for local, ref, length in changes:
                while length:
                    base = bisect_right(self.raw, ref) - 1
                    count = min(length, self.raw[base+1] - ref)
                    data = self._plain(stream, base)
                    current[local:local+count] ^= np.frombuffer(data, np.uint8, count, ref-self.raw[base])
                    local += count
                    ref += count
                    length -= count
            plain = current.tobytes()
        result = plain if self.virtual_header is not None else unity_diff.compress(plain, level)
        pack.require(len(result) == self.original[i+1] - self.original[i], 'Rebuilt length mismatch')
        self.rebuilds += 1
        if changes:
            self.delta_blocks.add(i)
        return result

    def read(self, offset, length):
        pack.require(offset >= 0 and length >= 0, 'Negative read')
        end = min(offset+length, self.size)
        if offset >= end:
            return b''
        parts = []
        with self.cache.lock, self.path.open('rb') as stream:
            self.requests += 1
            self.bytes_read += end-offset
            if offset < self.original[0]:
                stop = min(end, self.original[0])
                if self.virtual_header is None:
                    parts.append(self._read(stream, self.prefix+offset, stop-offset))
                else:
                    parts.append(self.virtual_header[offset:stop])
                offset = stop
            while offset < min(end, self.original[-1]):
                i = bisect_right(self.original, offset) - 1
                local = offset-self.original[i]
                count = min(end, self.original[i+1])-offset
                if self.virtual_header is not None and self.records[i][3] and not self.records[i][4]:
                    parts.append(self._plain(stream, i)[local:local+count])
                elif self.records[i][3]:
                    block = self.cache.fetch((self.identity, i, 'original'), lambda: self._rebuild(stream, i))
                    parts.append(block[local:local+count])
                else:
                    parts.append(self._read(stream, self.stored[i]+local, count))
                offset += count
            if offset < end:
                parts.append(self._read(stream, self.stored[-1]+offset-self.original[-1], end-offset))
        return b''.join(parts)
