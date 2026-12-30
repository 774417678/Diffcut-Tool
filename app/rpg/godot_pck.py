"""Standalone and executable-bound Godot PCK v3/v4 reader.

The module only parses data and never executes game code, scripts, extensions or
third-party unpackers. An encryption key is accepted only after structural and
cryptographic verification against the package itself.
"""
from concurrent.futures import ThreadPoolExecutor
from dataclasses import asdict, dataclass
from functools import lru_cache
from pathlib import Path
import base64
import hashlib
import io
import json
import mmap
import os
import re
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
BLOB_HDR = struct.Struct('<16sQ16s')
# At dir_offset an encrypted directory is: count(u32) + FileAccessEncrypted blob.
# Per-file encrypted entries start directly with a FileAccessEncrypted blob.

PACK_DIR_ENCRYPTED = 1
PACK_REL_FILEBASE = 2
ENTRY_FILE_ENCRYPTED = 1
ENTRY_FILE_REMOVAL = 2
ENTRY_FILE_DELTA = 4
MAX_DIR_BYTES = 128 << 20
MAX_REASONABLE_KEY_SCAN_BYTES = 512 << 20
# Stage budgets are counts of cryptographic gates or bounded work units.  Each
# lane has its own cap so an early random-data lane cannot starve later
# encodings; with no matching key the complete scan remains bounded.
# Aligned raw keys: candidate probes, including reversed byte order.  The gate
# cap bounds their sum and the bytes read are capped separately per segment.
KEY_RAW_ALIGNED_FORWARD_BUDGET = 280_000
KEY_RAW_ALIGNED_REVERSE_BUDGET = 280_000
KEY_RAW_ALIGNED_GATE_BUDGET = 560_000
# Bytewise raw keys: only offsets that are not 4-byte aligned are charged.
# 300k forward gates cover roughly 400 KB of unaligned windows; the reversed
# lane has its own 150k-gate budget (about 200 KB).  This is bounded coverage,
# not a promise to scan a 512 MiB file at every possible offset.
KEY_RAW_BYTEWISE_FORWARD_BUDGET = 300_000
KEY_RAW_BYTEWISE_REVERSE_BUDGET = 150_000
KEY_TEXT_BUDGET = 4_000
# Short-form budgets charge every generated candidate probe; an empty window
# costs one unit so a zero-filled region cannot make the generator unbounded.
KEY_SHORT_ALIGNED_BUDGET = 8_000
KEY_SHORT_BYTEWISE_BUDGET = 100_000
KEY_CONTAINER_BUDGET = 2_000
MAX_KEY_FALLBACK_PROBES = 8_000
MAX_CODE_SCAN_BYTES = 2 << 20
MAX_ALIGNED_SCAN_BYTES = 96 << 20
MAX_BYTEWISE_SCAN_BYTES = 96 << 20
MAX_TEXT_SCAN_BYTES = 32 << 20
MAX_TEXT_SCAN_SEGMENT_BYTES = 16 << 20
MAX_SHORT_BYTEWISE_SCAN_BYTES = 16 << 20
MAX_DIRECTORY_TAIL_BYTES = 25


def align16(n):
    return (n + 15) & ~15


def exact(stream, size):
    data = stream.read(size)
    if len(data) != size:
        raise ValueError('PCK 数据截断')
    return data


@lru_cache(maxsize=1)
def _aes_engine():
    """Load the bundled portable dependency, or the build/test Python runtime."""
    try:
        from Crypto.Cipher import AES
        return AES
    except ImportError:
        for candidate in (Path(sys.prefix) / 'Lib' / 'site-packages',
                          Path(sys.base_prefix) / 'Lib' / 'site-packages'):
            if candidate.is_dir() and str(candidate) not in sys.path:
                sys.path.append(str(candidate))
        try:
            from Crypto.Cipher import AES
            return AES
        except ImportError as exc:
            raise ValueError('PCK 解密需要随包提供的 PyCryptodome（Crypto.Cipher.AES）') from exc


def aes_cfb128(key, iv, data, decrypt=True):
    if not isinstance(key, (bytes, bytearray)) or len(key) != 32:
        raise ValueError('Godot PCK 密钥必须是 32 字节')
    if not isinstance(iv, (bytes, bytearray)) or len(iv) != 16:
        raise ValueError('Godot PCK IV 必须是 16 字节')
    AES = _aes_engine()
    mode = AES.MODE_CFB
    if decrypt:
        return AES.new(bytes(key), mode, iv=bytes(iv), segment_size=128).decrypt(bytes(data))
    return AES.new(bytes(key), mode, iv=bytes(iv), segment_size=128).encrypt(bytes(data))


def _encrypt_blob(plain, key):
    """Encode a Godot FileAccessEncrypted blob with fresh IV and MD5."""
    if not isinstance(plain, bytes):
        plain = bytes(plain)
    iv = os.urandom(16)
    padded = plain + bytes(align16(len(plain)) - len(plain))
    return BLOB_HDR.pack(hashlib.md5(plain).digest(), len(plain), iv) + aes_cfb128(key, iv, padded, False)


@dataclass(frozen=True)
class Entry:
    """One directory entry. ``offset`` is the absolute container position."""
    name: str
    offset: int
    size: int
    md5: str
    flags: int = 0
    stored_size: int = 0
    relative_offset: int = 0

    @property
    def video(self):
        return Path(self.name).suffix.lower() in VIDEO

    @property
    def encrypted(self):
        return bool(self.flags & ENTRY_FILE_ENCRYPTED)


def _path(raw, path_len):
    if path_len <= 0 or path_len > 8192 or path_len % 4:
        raise ValueError('PCK 路径长度无效')
    if len(raw) != path_len:
        raise ValueError('PCK 路径字段截断')
    raw = raw.rstrip(b'\0')
    if not raw or len(raw) > path_len:
        raise ValueError('PCK 路径填充异常')
    try:
        name = raw.decode('utf-8')
    except UnicodeDecodeError as exc:
        raise ValueError('PCK 路径不是有效 UTF-8') from exc
    if '\x00' in name:
        raise ValueError('PCK 路径含 NUL')
    return safe_name(name.removeprefix('res://'))


def parse_entries(blob, count, version, offset_base=0, trailing_zero_limit=0, consumed_only=False):
    """Parse a directory and store absolute container offsets in Entry.offset.

    ``trailing_zero_limit`` is used for official embedded archives whose
    8-byte aligned tail can leave 0..7 zero bytes after a plain directory.
    None means accept arbitrary bytes after the declared record count.
    """
    rows, consumed = _parse_entries_core(blob, count, version, offset_base)
    remaining = blob[consumed:]
    if remaining and trailing_zero_limit is not None:
        if trailing_zero_limit == 0 or len(remaining) > trailing_zero_limit or any(remaining):
            raise ValueError('PCK 目录尾部异常：剩 %d 字节' % len(remaining))
    return (rows, consumed) if consumed_only else rows


def _parse_entries_core(blob, count, version, offset_base=0):
    """Return (entries, consumed_bytes) for the exact directory record stream."""
    if count < 0 or count > 250000:
        raise ValueError('PCK 条目数越界')
    if len(blob) > MAX_DIR_BYTES:
        raise ValueError('PCK 目录超过 128 MiB')
    pos = 0
    rows = []
    names, dirs = set(), set()
    for index in range(count):
        if pos + 4 > len(blob):
            raise ValueError('PCK 目录条目截断')
        path_len, = struct.unpack_from('<I', blob, pos)
        pos += 4
        if pos + path_len + RECORD.size > len(blob):
            raise ValueError('PCK 路径或记录越界')
        name = _path(blob[pos:pos + path_len], path_len)
        pos += path_len
        offset, size, md5, flags = RECORD.unpack_from(blob, pos)
        pos += RECORD.size
        if flags & ~(ENTRY_FILE_ENCRYPTED | ENTRY_FILE_REMOVAL | ENTRY_FILE_DELTA):
            raise ValueError('PCK 含不支持的条目标志：' + name)
        if flags & ENTRY_FILE_REMOVAL:
            raise ValueError('不支持删除条目：' + name)
        if flags & ENTRY_FILE_DELTA:
            raise ValueError('不允许带 delta 标志的 PCK：' + name)
        if offset + size > (1 << 64) - 1:
            raise ValueError('PCK 条目偏移溢出：' + name)
        key = name.casefold()
        parts = key.split('/')
        if len(parts) > 128:
            raise ValueError('目录层级过深')
        prefixes = {'/'.join(parts[:i]) for i in range(1, len(parts))}
        if key in names or key in dirs or names & prefixes:
            raise ValueError('PCK 文件或目录冲突：' + name)
        names.add(key)
        dirs.update(prefixes)
        stored = size
        if flags & ENTRY_FILE_ENCRYPTED:
            if size > (1 << 63) - 1 or BLOB_HDR.size + align16(size) < BLOB_HDR.size:
                raise ValueError('PCK 加密条目长度溢出：' + name)
            stored = BLOB_HDR.size + align16(size)
        rows.append(Entry(name, offset_base + offset, size, md5.hex(), flags, stored, offset))
    return rows, pos


def _normalize_header(raw, offset, archive_end, embedded=False):
    magic, version, major, minor, patch, flags, base, directory = HEADER.unpack(raw)
    if magic != b'GDPC':
        raise ValueError('不是标准 GDPC 包，未读取条目')
    if version not in (3, 4) or major != 4:
        raise ValueError('仅支持 Godot 4 PCK v3 / v4')
    if flags & ~(PACK_DIR_ENCRYPTED | PACK_REL_FILEBASE):
        raise ValueError('PCK 含不支持的全局标志')
    rel = archive_end - offset
    if rel < 104 or not 104 <= base <= rel:
        raise ValueError('PCK file_base 越界')
    # Godot 4 adds pck_start_pos to both header fields for v3/v4, including
    # officially executable-embedded archives. Entry offsets remain relative
    # to file_base.
    if not base <= directory <= rel - 4:
        raise ValueError('PCK 目录偏移越界')
    return dict(version=version, godot='%d.%d.%d' % (major, minor, patch), flags=flags,
                file_base=offset + base, dir_offset=offset + directory,
                bytes=archive_end, archive_offset=offset, archive_bytes=rel,
                archive_end=archive_end, embedded=bool(embedded or offset),
                relative_file_base=base, relative_dir_offset=directory)


def _read_header_at(stream, offset, archive_end, embedded=False):
    if offset < 0 or archive_end - offset < HEADER.size:
        return None
    stream.seek(offset)
    raw = stream.read(HEADER.size)
    if len(raw) != HEADER.size:
        return None
    try:
        return _normalize_header(raw, offset, archive_end, embedded)
    except (ValueError, struct.error):
        return None


def _valid_gdpc_header(data, offset, total_length):
    """Compatibility helper: validate GDPC in a bytes-like object at ``offset``."""
    if offset < 0 or offset + HEADER.size > len(data) or total_length > len(data):
        return None
    try:
        return _normalize_header(bytes(data[offset:offset + HEADER.size]), offset, total_length, offset != 0)
    except (ValueError, struct.error):
        return None


def _check_header(stream):
    length = os.fstat(stream.fileno()).st_size
    stream.seek(0)
    magic = exact(stream, 4) if length >= 4 else b''
    if magic == b'HCPK':
        raise ValueError('检测到 HCPK 自定义 Godot 包，不是标准 GDPC，暂不支持')
    if magic != b'GDPC':
        raise ValueError('不是标准独立 GDPC 包，未读取条目')
    stream.seek(0)
    raw = exact(stream, HEADER.size)
    return _normalize_header(raw, 0, length, False)


def _directory_tail_kind(tail, archive_bytes=None, embedded=False):
    """Validate the logical bytes after the final directory record.

    The record parser establishes the exact logical end.  A standalone writer
    may leave up to seven zero alignment bytes and/or a four-byte ``GDPC``
    marker on either side of that alignment. An official embedded export adds
    a second 8-byte alignment before its footer and includes those 0..7 zero
    bytes in ``pck_size``, so embedded packages allow seven additional zero
    bytes. Raw PE ``pck`` sections can then carry unrelated zero slack after
    the chosen logical end; the caller trims that slack only when every byte
    is zero. Non-zero unknown trailers are always rejected.
    """
    if not tail:
        return 'eof'
    if len(tail) > MAX_DIRECTORY_TAIL_BYTES:
        raise ValueError('PCK 目录尾部异常')
    pad_limit = 14 if embedded else 7
    if len(tail) <= pad_limit and not any(tail):
        return 'zero'
    if tail == b'GDPC':
        return 'marker'
    if tail.startswith(b'GDPC'):
        rest = tail[4:]
        if rest and len(rest) <= pad_limit and not any(rest):
            return 'marker-zero'
    marker = tail.find(b'GDPC')
    if 0 < marker <= 7 and not any(tail[:marker]):
        rest = tail[marker + 4:]
        if not rest:
            return 'zero-marker'
        if len(rest) <= pad_limit and not any(rest):
            return 'zero-marker-zero'
    raise ValueError('PCK 目录尾部异常')


def _stream_all_zero(stream, start, end):
    """Return True only for a readable all-zero half-open byte range."""
    if end < start:
        return False
    pos = start
    while pos < end:
        stream.seek(pos)
        chunk = stream.read(min(CHUNK, end - pos))
        if not chunk or any(chunk):
            return False
        pos += len(chunk)
    return True


def _classic_index_tail(stream, header, records_end):
    """Return the number of bytes after the final record.

    ``records_end`` is produced by the exact record parser, so only a small
    set of alignment/trailer forms may follow it. The archive end itself was
    established by the standalone EOF or an official footer boundary.
    """
    archive_end = min(header['archive_end'], header['bytes'])
    trailing = archive_end - records_end
    if trailing < 0:
        raise ValueError('PCK 目录尾部短于记录')
    if trailing > MAX_DIRECTORY_TAIL_BYTES:
        raise ValueError('PCK 目录尾部异常')
    stream.seek(records_end)
    tail = exact(stream, trailing) if trailing else b''
    _directory_tail_kind(tail, header['archive_bytes'], bool(header.get('embedded')))
    return trailing


def _read_classic_index(stream, header):
    """Read a plain directory using its actual record count, not file slack.

    Godot records the entry count before the directory and ends standalone
    archives with GDPC; embedded exports add zero alignment and a footer. The
    record parser determines the exact end so unrelated PE section padding or
    a footer is never parsed as another entry.
    """
    start = header['dir_offset']
    stream.seek(start)
    count, = struct.unpack('<I', exact(stream, 4))
    if count > 250000:
        raise ValueError('PCK 条目数越界')
    remaining = header['bytes'] - start - 4
    if remaining < 0 or remaining > MAX_DIR_BYTES + 64:
        raise ValueError('PCK 目录超过 128 MiB')
    blob = exact(stream, remaining)
    rows, consumed = _parse_entries_core(blob, count, header['version'], header['file_base'])
    records_end = start + 4 + consumed
    tail_len = _classic_index_tail(stream, header, records_end)
    if consumed + tail_len != len(blob):
        raise ValueError('PCK 目录尾部长度不一致')
    return rows, count


def _validate_rows(rows, header, directory_start):
    base = header['file_base']
    spans = []
    aliases = 0
    seen = set()
    for row in rows:
        start = row.offset
        end = start + row.stored_size
        if start < base or start > directory_start:
            raise ValueError('PCK 条目越界：' + row.name)
        if row.stored_size and (end < start or end > directory_start):
            raise ValueError('PCK 条目越界：' + row.name)
        if row.stored_size:
            # Deduplicated Godot packages may point several names at one
            # complete payload.  Only an exact duplicate range is permitted;
            # partial or mismatching overlaps remain rejected.
            signature = (start, end, row.md5)
            if signature in seen:
                aliases += 1
                continue
            seen.add(signature)
        spans.append((start, end, row.name))
    end = base
    for start, stop, name in sorted(spans):
        if stop > start and start < end:
            raise ValueError('PCK 数据区重叠：' + name)
        if stop > start:
            end = max(end, stop)
    if aliases and sum(e.size for e in rows) > 32 * header['archive_bytes']:
        raise ValueError('共享区间展开体积异常')
    return end, aliases


def _key_material(text):
    """Accept a 64-hex key, 32 raw bytes, or a small base64/raw text encoding."""
    if isinstance(text, bytes):
        if len(text) == 32:
            return text
        if len(text) == 64 and re.fullmatch(rb'[0-9a-fA-F]{64}', text):
            return bytes.fromhex(text.decode('ascii'))
        return None
    if not isinstance(text, str):
        return None
    value = text.strip()
    if value.startswith(('0x', '0X')):
        value = value[2:]
    if re.fullmatch(r'[0-9a-fA-F]{64}', value):
        return bytes.fromhex(value)
    if re.fullmatch(r'[A-Za-z0-9+/_-]{43}=?|[A-Za-z0-9+/_-]{44}={0,2}', value):
        try:
            out = base64.b64decode(value + '=' * (-len(value) % 4),
                                   altchars=b'-_' if '-' in value or '_' in value else None)
            if len(out) == 32:
                return out
        except Exception:
            pass
    try:
        raw = value.encode('utf-8')
    except UnicodeEncodeError:
        return None
    if len(raw) == 32:
        return raw
    return None


def parse_key(value):
    if value is None:
        return None
    key = _key_material(value)
    if key is None:
        raise ValueError('密钥必须是 32 字节、64 位十六进制、Base64 或 32 字符原文')
    return key


def _decrypt_dir_blob(stream, key, header, *, records=False):
    start = header['dir_offset']
    stream.seek(start)
    count, = struct.unpack('<I', exact(stream, 4))
    body = exact(stream, BLOB_HDR.size)
    md5_expected, plain_len, iv = BLOB_HDR.unpack(body)
    if plain_len <= 0 or plain_len > MAX_DIR_BYTES or plain_len & 3:
        raise ValueError('PCK 加密目录长度无效')
    blob_end = start + 4 + BLOB_HDR.size + align16(plain_len)
    if blob_end > header['bytes']:
        raise ValueError('PCK 加密目录越界')
    cipher = exact(stream, align16(plain_len))
    plain = aes_cfb128(key, iv, cipher)[:plain_len]
    if hashlib.md5(plain).digest() != md5_expected:
        return None
    rows = parse_entries(plain, count, header['version'], header['file_base'])
    # The encrypted directory is one self-contained FileAccessEncrypted blob;
    # anything after it is container alignment, a footer or PE section slack.
    _validate_directory_padding(stream, header, blob_end)
    if records:
        return bytearray(plain), blob_end
    return rows, count


def _validate_directory_padding(stream, header, blob_end):
    """Allow only zero alignment bytes, an optional marker or footer boundary."""
    archive_end = min(header['archive_end'], header['bytes'])
    if blob_end > archive_end:
        raise ValueError('PCK 目录超出归档范围')
    tail_len = archive_end - blob_end
    if tail_len > MAX_DIRECTORY_TAIL_BYTES:
        raise ValueError('PCK 目录尾部异常')
    if not tail_len:
        return blob_end
    stream.seek(blob_end)
    tail = exact(stream, tail_len)
    _directory_tail_kind(tail, header['archive_bytes'], bool(header.get('embedded')))
    return blob_end


def _candidate_plausible(stream_or_data, h):
    if h['archive_bytes'] < 128:
        return False
    tail = h['bytes'] - h['dir_offset']
    if tail < 4:
        return False
    if not (h['flags'] & PACK_DIR_ENCRYPTED) and tail > MAX_DIR_BYTES + 64:
        return False
    # An encrypted directory is small relative to its archive for normal
    # exports, but permit large encrypted indexes; the key/MD5 validates it.
    if (h['flags'] & PACK_DIR_ENCRYPTED) and h['archive_offset'] and tail > (MAX_DIR_BYTES + 64):
        return False
    if isinstance(stream_or_data, (bytes, bytearray, mmap.mmap)):
        raw = stream_or_data[h['dir_offset']:h['dir_offset'] + 4]
    else:
        stream_or_data.seek(h['dir_offset'])
        raw = stream_or_data.read(4)
    if len(raw) != 4:
        return False
    count, = struct.unpack('<I', raw)
    if count > 250000:
        return False
    if not (h['flags'] & PACK_DIR_ENCRYPTED) and count == 0 and tail > 12:
        return False
    return True


def _pe_pck_section(stream, total):
    """Return raw (pointer, size) entries of PE sections named pck."""
    if total < 0x40:
        return []
    stream.seek(0)
    if stream.read(2) != b'MZ':
        return []
    stream.seek(0x3c)
    pe, = struct.unpack('<I', exact(stream, 4))
    if pe < 0 or pe + 24 > total:
        return []
    stream.seek(pe)
    if exact(stream, 4) != b'PE\0\0':
        return []
    header = exact(stream, 20)
    sections, = struct.unpack_from('<H', header, 2)
    opt_size, = struct.unpack_from('<H', header, 16)
    table = pe + 24 + opt_size
    out = []
    for i in range(min(sections, 96)):
        at = table + i * 40
        if at + 40 > total:
            break
        stream.seek(at)
        raw = exact(stream, 40)
        name = raw[:8].rstrip(b'\0').decode('latin1', 'replace')
        vsize, vaddr, rsize, rptr = struct.unpack_from('<IIII', raw, 8)
        if name == 'pck' and rptr and rptr < total:
            out.append((rptr, min(rsize, total - rptr)))
    return out


def _find_archive_end(stream, header, upper_end, max_slack=7, embedded=True):
    """Locate an archive end in ``[records_or_blob_end, upper_end]``.

    Plain directories have an exact parsed record length. Encrypted
    directories have an exact blob length derived from the authenticated
    length field. A trailer may carry up to ``MAX_DIRECTORY_TAIL_BYTES`` of
    legal zero / ``GDPC`` marker combinations. A raw PE section may also have
    unrelated zero slack after that logical archive end. This helper is used
    only for footerless PE sections; official footer archives use the footer's
    own ``pck_size`` as an exact boundary.
    """
    if upper_end <= header['archive_offset'] + HEADER.size:
        return None

    if header['flags'] & PACK_DIR_ENCRYPTED:
        try:
            stream.seek(header['dir_offset'])
            struct.unpack('<I', exact(stream, 4))
            _, plain_len, _ = BLOB_HDR.unpack(exact(stream, BLOB_HDR.size))
            if plain_len <= 0 or plain_len > MAX_DIR_BYTES or plain_len & 3:
                return None
            natural_end = header['dir_offset'] + 4 + BLOB_HDR.size + align16(plain_len)
        except (ValueError, struct.error):
            return None
        if not (header['archive_offset'] + HEADER.size <= natural_end <= upper_end):
            return None
        records_end = natural_end
        records_kind = 'blob'
    else:
        # Plain directory: parse the exact record stream from dir_offset. The
        # section may include zero slack, so feed the parser the available
        # bytes and use the consumed count rather than guessing at EOF.
        try:
            start = header['dir_offset']
            stream.seek(start)
            count, = struct.unpack('<I', exact(stream, 4))
            if count > 250000:
                return None
            available = min(MAX_DIR_BYTES, upper_end - start - 4)
            if available < 0:
                return None
            blob = exact(stream, available)
            rows, consumed = _parse_entries_core(blob, count, header['version'], header['file_base'])
            records_end = start + 4 + consumed
        except (ValueError, struct.error):
            return None
        if records_end > upper_end:
            return None
        records_kind = 'records'

    # Prefer the longest legal trailer first. For a marker form, the marker
    # must reappear only when the extra marker is contiguous with the original
    # logical tail and every byte after it is zero slack.
    longest = upper_end - records_end
    for tail_len in range(min(MAX_DIRECTORY_TAIL_BYTES, longest), -1, -1):
        end = records_end + tail_len
        if end < records_end:
            continue
        h = dict(header)
        h['archive_end'] = end
        h['bytes'] = end
        h['archive_bytes'] = end - header['archive_offset']
        try:
            if records_kind == 'blob':
                _validate_directory_padding(stream, h, records_end)
            else:
                _classic_index_tail(stream, h, records_end)
        except ValueError:
            continue
        if end < upper_end and not _stream_all_zero(stream, end, upper_end):
            # Zero slack after the logical tail is allowed. Continue only if a
            # longer preserved trailer could consume the non-zero byte.
            continue
        return h
    return None


def discover_pck(path):
    """Locate a standalone GDPC or an executable-bound standard GDPC.

    Returns normalized headers whose file_base/dir_offset are absolute offsets
    in the containing file. Official v4/v3 exports append u64 pck_size + GDPC
    and Windows also records a PE "pck" section. HCPK is never recognized.
    """
    path = Path(path).absolute()
    if not nw.regular(path):
        raise ValueError('需要普通文件')
    total = path.stat().st_size
    if total < HEADER.size:
        return []
    with path.open('rb') as stream:
        head = exact(stream, 4)
        if head == b'HCPK':
            return []
        if head == b'GDPC':
            h = _read_header_at(stream, 0, total, False)
            if h is not None and _candidate_plausible(stream, h):
                return [h]
            return []
        if total >= 12 + HEADER.size and (head[:2] == b'MZ' or head[:4] == b'\x7fELF'):
            # Official footer: [pck_start] ... [u64 pck_size]["GDPC"].
            stream.seek(total - 4)
            if stream.read(4) == b'GDPC':
                stream.seek(total - 12)
                ds, = struct.unpack('<Q', exact(stream, 8))
                # pck_size spans from the GDPC header through alignment padding;
                # the 12-byte footer itself is outside it.
                archive_end = total - 12
                start = archive_end - ds
                if 0 <= start <= total and ds >= HEADER.size:
                    h = _read_header_at(stream, start, archive_end, True)
                    if h is not None and _candidate_plausible(stream, h):
                        return [h]
            found = []
            # Windows PE "pck" section. The section's raw pointer can predate
            # the actual GDPC start by 0..7 bytes. Official Godot 4.x layouts:
            #   * embedded footer + PE section: the footer's u64 pck_size is
            #     authoritative, and header['bytes'] = archive_end (above).
            #   * a raw section without footer: section_end is the best upper
            #     bound; trailing zero slack is trimmed by the tail validators
            #     only when it matches allowed alignment. A non-zero slack
            #     byte means this is not a trustworthy archive boundary.
            for rptr, rsize in _pe_pck_section(stream, total):
                section_end = min(total, rptr + rsize)
                for delta in range(8):
                    at = rptr + delta
                    if at >= section_end or at >= total:
                        continue
                    h = _read_header_at(stream, at, section_end, True)
                    if h is None or not _candidate_plausible(stream, h):
                        continue
                    # A raw PE section without an official footer is bounded
                    # by the section's raw extent. The exact parser finds the
                    # archive boundary inside it and accepts only a short
                    # legal zero/marker tail; never leak arbitrary slack in.
                    h = _find_archive_end(stream, h, section_end, 7, True)
                    if h is not None and _candidate_plausible(stream, h):
                        found.append(h)
                        break
            if found:
                return found
            # Custom embedders sometimes append GDPC without official footer.
            if total <= MAX_REASONABLE_KEY_SCAN_BYTES:
                with mmap.mmap(stream.fileno(), 0, access=mmap.ACCESS_READ) as mm:
                    pos = mm.find(b'GDPC')
                    while pos >= 0:
                        if pos:
                            h = _valid_gdpc_header(mm, pos, total)
                            if h is not None and _candidate_plausible(mm, h):
                                found.append(h)
                        pos = mm.find(b'GDPC', pos + 1)
                if found:
                    return found
    return []


class Pack:
    def __init__(self, path, key=None, exe=None, auto_key=True):
        self.path = Path(path).absolute()
        if not nw.regular(self.path):
            raise ValueError('需要普通 PCK 文件')
        self.key = parse_key(key) if key is not None else None
        self.key_source = None
        self.file_base = 0
        with self.path.open('rb') as stream:
            self.identity = self.signature(stream)
            self.container_bytes = os.fstat(stream.fileno()).st_size
            header = _check_header(stream)
            self.file_base = header['file_base']
            self._header = header
            rows, count = self._load_index(stream, header, exe, auto_key)
            self.info = self._info(header, rows, count, False, stream)
        self.by_name = {e.name: e for e in rows}
        self.entries = rows

    @staticmethod
    def signature(stream):
        s = os.fstat(stream.fileno())
        return s.st_dev, s.st_ino, s.st_size, s.st_mtime_ns

    def check(self, stream):
        if self.signature(stream) != self.identity:
            raise ValueError('PCK 在处理期间发生变化')

    def _verify_file_key(self, stream, rows):
        """Verify an explicit or auto-discovered key against encrypted files."""
        if self.key is None:
            raise ValueError('PCK 逐文件已加密但没有密钥')
        if not any(e.encrypted for e in rows):
            return
        try:
            blobs = _sample_file_blobs(stream, rows)
        except (ValueError, struct.error) as exc:
            raise ValueError('逐文件加密条目读取失败：' + str(exc)) from exc
        if not blobs or not _verify_file_blobs(self.key, blobs):
            raise ValueError('密钥与逐文件加密块不匹配')

    def _load_index(self, stream, header, exe, auto_key):
        directory_encrypted = bool(header['flags'] & PACK_DIR_ENCRYPTED)
        if not directory_encrypted:
            rows, count = _read_classic_index(stream, header)
            _validate_rows(rows, header, header['dir_offset'])
            if any(e.encrypted for e in rows):
                if self.key is None:
                    if exe is None and auto_key:
                        exe = self._guess_exe()
                    if exe is not None and auto_key:
                        key, source = _find_key_for_files(rows, header, self.path, exe)
                        if key is None:
                            raise ValueError('PCK 含逐文件加密，但未在 EXE 中验证到密钥')
                        self.key, self.key_source = key, source
                    else:
                        raise ValueError('PCK 含逐文件加密，需要 key 或 exe 提供密钥')
                self._verify_file_key(stream, rows)
            return rows, count
        if self.key is None:
            if not auto_key:
                raise ValueError('PCK 目录已加密，需要密钥')
            if exe is None:
                exe = self._guess_exe()
            if exe is None:
                raise ValueError('PCK 目录已加密，需要 key 或 exe 自动发现密钥')
            key, source = _find_key_for_directory(stream, header, exe)
            if key is None:
                raise ValueError('未在提供文件中验证到目录密钥')
            self.key, self.key_source = key, source
        result = _decrypt_dir_blob(stream, self.key, header)
        if result is None:
            raise ValueError('目录解密后的 MD5 不匹配，密钥错误')
        rows, count = result
        _validate_rows(rows, header, header['dir_offset'])
        self._verify_file_key(stream, rows)
        return rows, count

    def _guess_exe(self):
        stem = self.path.stem
        same = sorted(self.path.parent.glob(stem + '.exe'), key=lambda p: p.name.casefold())
        choices = [p for p in same if p.is_file() and not p.is_symlink()]
        if not choices:
            choices = [p for p in self.path.parent.glob('*.exe') if p.is_file() and not p.is_symlink()]
        if len(choices) == 1:
            return choices[0]
        if len(choices) > 1:
            narrowed = [p for p in choices if stem.casefold() in p.stem.casefold()]
            if len(narrowed) == 1:
                return narrowed[0]
        return None

    def _info(self, header, rows, count, embedded=False, stream=None):
        videos = [r for r in rows if r.video]
        encrypted = sum(1 for r in rows if r.encrypted)
        samples = 0
        layout_checked = False
        if self.key is not None and stream is not None:
            layout_checked = True
            if encrypted:
                try:
                    samples = len(_sample_file_blobs(stream, rows))
                except (ValueError, struct.error):
                    samples = 0
        info = dict(status='standard', version=header['version'], godot=header['godot'],
                    flags=header['flags'], encrypted=bool(header['flags'] & PACK_DIR_ENCRYPTED),
                    directory_encrypted=bool(header['flags'] & PACK_DIR_ENCRYPTED),
                    file_encrypted=encrypted, encrypted_files=encrypted,
                    files=count, bytes=header['archive_bytes'],
                    unpacked_bytes=sum(r.size for r in rows),
                    stored_bytes=sum(r.stored_size for r in rows), videos=len(videos),
                    video_bytes=sum(r.size for r in videos),
                    key_source=self.key_source, key_checked=self.key is not None,
                    key_verified=dict(directory_md5=bool(header['flags'] & PACK_DIR_ENCRYPTED),
                                      file_samples=samples, layout=layout_checked))
        seen = set()
        aliases = 0
        for row in rows:
            if row.stored_size:
                signature = (row.offset, row.stored_size, row.md5)
                if signature in seen:
                    aliases += 1
                else:
                    seen.add(signature)
        if aliases:
            info['aliases'] = aliases
        if embedded:
            info.update(embedded=True, archive_offset=header['archive_offset'],
                        archive_bytes=header['archive_bytes'], archive_end=header['archive_end'],
                        bytes=self.container_bytes)
        return info

    def videos(self, names=None):
        if names is None:
            return [e for e in self.entries if e.video]
        if not isinstance(names, list) or not names or len(set(names)) != len(names):
            raise ValueError('请选择不重复的视频路径')
        if any(name not in self.by_name or not self.by_name[name].video for name in names):
            raise ValueError('视频路径不在清单中')
        return [self.by_name[name] for name in names]

    def _read_entry(self, stream, entry, output=None, verify=True):
        stream.seek(entry.offset)
        digest = hashlib.md5()
        if entry.encrypted:
            if self.key is None:
                raise ValueError('缺少文件解密密钥：' + entry.name)
            header_raw = exact(stream, BLOB_HDR.size)
            expected, plain_len, iv = BLOB_HDR.unpack(header_raw)
            if plain_len != entry.size:
                raise ValueError('加密条目长度与索引不一致：' + entry.name)
            remaining = align16(plain_len)
            if entry.stored_size != BLOB_HDR.size + remaining:
                raise ValueError('加密条目存储长度与索引不一致：' + entry.name)
            cipher = exact(stream, remaining)
            plain = aes_cfb128(self.key, iv, cipher)[:plain_len]
            digest.update(plain)
            if verify and (digest.digest() != expected or digest.hexdigest() != entry.md5):
                raise ValueError('PCK 解密文件 MD5 校验失败：' + entry.name)
            if output is not None:
                output.write(plain)
            return plain_len
        remaining = entry.size
        while remaining:
            block = exact(stream, min(CHUNK, remaining))
            digest.update(block)
            if output is not None:
                output.write(block)
            remaining -= len(block)
        if verify and digest.hexdigest() != entry.md5:
            raise ValueError('PCK MD5 校验失败：' + entry.name)
        return entry.size

    @property
    def protected(self):
        return bool(self.info['directory_encrypted'] or self.info['encrypted_files'])

    def read_bytes(self, stream, entry):
        data = io.BytesIO()
        self._read_entry(stream, entry, data)
        return data.getvalue()

    def reopen(self, path):
        # A temporary file has no matching executable. Reuse only this pack's key.
        return Pack(path, key=self.key, auto_key=False)

    def offset(self, entry):
        return entry.offset

    def visit_videos(self, consumer, workdir, names=None, progress=None):
        rows = self.videos(names)
        total = sum(e.size for e in rows)
        done = 0
        with self.path.open('rb') as src:
            self.check(src)
            for i, entry in enumerate(rows, 1):
                with tempfile.TemporaryDirectory(dir=workdir, prefix='.dt-video-') as tmp:
                    p = Path(tmp) / ('input' + Path(entry.name).suffix.lower())
                    with p.open('xb') as out:
                        self._read_entry(src, entry, out)
                    consumer(entry, p)
                done += entry.size
                if progress:
                    progress(i, len(rows), done, total)
            self.check(src)

    def process(self, rows, stage=None, workers=4, progress=None):
        ordered = sorted(rows, key=lambda e: e.offset)
        total = sum(e.size for e in rows)
        count = done = 0

        def batch(group):
            with self.path.open('rb') as src:
                self.check(src)
                for entry in group:
                    if stage is None:
                        self._read_entry(src, entry, None)
                    else:
                        target = stage / entry.name
                        target.parent.mkdir(exist_ok=True, parents=True)
                        with target.open('xb') as out:
                            self._read_entry(src, entry, out)
                self.check(src)
            return len(group), sum(e.size for e in group)

        with ThreadPoolExecutor(max_workers=max(1, min(8, workers))) as pool:
            for start in range(0, len(rows), 1024):
                group = ordered[start:start + 1024]
                for n, size in pool.map(batch, [group[i:i + 32] for i in range(0, len(group), 32)]):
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
            stage = Path(tmp) / 'out'
            stage.mkdir()
            result = self.process(rows, stage, **kwargs)
            stage.rename(dest)
        return result


def transfer(stream, row, output=None, key=None, verify=True):
    """Copy/verify one entry, preserving the worker's historical API.

    Entry.offset is absolute. Encrypted entries use the per-file blob header;
    callers with an existing Pack normally use Pack._read_entry instead.
    """
    if row.encrypted:
        if key is None:
            raise ValueError('加密条目需要 Pack 或密钥：' + row.name)
        stream.seek(row.offset)
        header_raw = exact(stream, BLOB_HDR.size)
        expected, plain_len, iv = BLOB_HDR.unpack(header_raw)
        if plain_len != row.size:
            raise ValueError('加密条目长度与索引不一致：' + row.name)
        cipher = exact(stream, align16(plain_len))
        plain = aes_cfb128(parse_key(key), iv, cipher)[:plain_len]
        if verify and (hashlib.md5(plain).digest() != expected or hashlib.md5(plain).hexdigest() != row.md5):
            raise ValueError('PCK 解密文件 MD5 校验失败：' + row.name)
        if output is not None:
            output.write(plain)
        return
    stream.seek(row.offset)
    remaining = row.size
    digest = hashlib.md5()
    while remaining:
        block = exact(stream, min(CHUNK, remaining))
        digest.update(block)
        if output is not None:
            output.write(block)
        remaining -= len(block)
    if verify and digest.hexdigest() != row.md5:
        raise ValueError('PCK MD5 校验失败：' + row.name)


def _first_block_probe(key, iv, cipher, max_prefix=None):
    """Cheap first-block AES-CFB prefilter; never accepts a key by itself."""
    AES = _aes_engine()
    try:
        mask = AES.new(bytes(key), AES.MODE_ECB).encrypt(bytes(iv))
    except ValueError:
        return None
    # CFB-128 plaintext block = ciphertext block XOR AES-ECB(key, IV).  Use one
    # 128-bit integer XOR rather than building a per-byte generator in Python.
    first = (int.from_bytes(mask, 'little') ^ int.from_bytes(cipher[:16], 'little')).to_bytes(16, 'little')
    return first[:max_prefix] if max_prefix else first


def _plausible_plain_prefix(block):
    if len(block) < 16:
        return True
    magic4 = block[:4]
    magic2 = block[:2]
    known = (b'GDSC', b'RSRC', b'GST2', b'OggS', b'RIFF', b'\x89PNG', b'PK\x03\x04',
             b'\x1f\x8b', b'\x28\xb5\x2f\xfd', b'<?xm', b'{"', b'[gd')
    if magic4 in known or magic2 in (b'PK', b'\x1f\x8b') or block.startswith(b'\x89PNG'):
        return True
    if block.count(0) >= 8:
        return True
    printable = sum(1 for b in block if 32 <= b < 127 or b in (9, 10, 13))
    return printable >= 12


def _memoized(fn):
    """Cache positive verifier results within one bounded scan.

    Negative results are deliberately not retained: a bytewise scan may test
    hundreds of thousands of distinct windows, and caching every rejection can
    consume far more memory than the scan itself.
    """
    cache = {}
    def wrapped(key):
        key = bytes(key)
        if key in cache:
            return cache[key]
        value = fn(key)
        if value:
            cache[key] = value
        return value
    return wrapped


def _sample_file_blobs(stream, rows):
    """Read small representative encrypted payloads for second-factor checks."""
    samples = sorted((e for e in rows if e.encrypted and e.stored_size > 0),
                     key=lambda e: (e.size, e.offset))[:3]
    blobs = []
    for entry in samples:
        stream.seek(entry.offset)
        raw = exact(stream, entry.stored_size)
        expected, length, iv = BLOB_HDR.unpack(raw[:BLOB_HDR.size])
        if length != entry.size or entry.stored_size != BLOB_HDR.size + align16(length):
            raise ValueError('加密条目头长度不一致：' + entry.name)
        blobs.append((entry, expected, iv, raw[BLOB_HDR.size:]))
    return blobs


def _verify_file_blobs(key, blobs):
    for entry, expected, iv, cipher in blobs:
        plain = aes_cfb128(key, iv, cipher)[:entry.size]
        if hashlib.md5(plain).digest() != expected or hashlib.md5(plain).hexdigest() != entry.md5:
            return False
    return True


def _find_key_for_directory(stream, header, exe):
    stream.seek(header['dir_offset'])
    count, = struct.unpack('<I', exact(stream, 4))
    md5_expected, plain_len, iv = BLOB_HDR.unpack(exact(stream, BLOB_HDR.size))
    if plain_len <= 0 or plain_len > MAX_DIR_BYTES or plain_len & 3:
        raise ValueError('PCK 加密目录长度无效')
    align_len = align16(plain_len)
    if header['dir_offset'] + 4 + BLOB_HDR.size + align_len > header['bytes']:
        raise ValueError('PCK 加密目录越界')
    cipher = exact(stream, align_len)

    def probe(key):
        first = _first_block_probe(key, iv, cipher, 16)
        if first is None:
            return False
        path_len = int.from_bytes(first[:4], 'little')
        return 4 <= path_len <= 8192 and path_len % 4 == 0

    def verify(key):
        plain = aes_cfb128(key, iv, cipher)[:plain_len]
        if hashlib.md5(plain).digest() != md5_expected:
            return False
        try:
            rows = parse_entries(plain, count, header['version'], header['file_base'])
            _validate_rows(rows, header, header['dir_offset'])
        except (ValueError, struct.error):
            return False
        if any(e.encrypted for e in rows):
            # A directory-only match is insufficient when per-file encryption
            # is present: the same key must authenticate sampled file headers,
            # decrypted contents and index MD5 values as well.
            try:
                blobs = _sample_file_blobs(stream, rows)
            except (ValueError, struct.error):
                return False
            if not blobs or not _verify_file_blobs(key, blobs):
                return False
        return True

    return _find_key(exe, _memoized(probe), fallback=_memoized(verify))


def _find_key_for_files(rows, header, pck_path, exe):
    with Path(pck_path).open('rb') as stream:
        blobs = _sample_file_blobs(stream, rows)
    if not blobs:
        return None, None

    def full(key):
        return _verify_file_blobs(key, blobs)

    def probe(key):
        # First-block gate only; full() authorizes with both header and content
        # MD5 plus directory index MD5 for every sampled encrypted entry.
        for entry, expected, iv, cipher in blobs:
            first = _first_block_probe(key, iv, cipher, min(64, len(cipher)))
            if first is None or not _plausible_plain_prefix(first[:min(16, entry.size)]):
                return False
        return True

    return _find_key(exe, _memoized(probe), fallback=_memoized(full))

def _executable_segments(data):
    """Return (name, file_offset, size) segments, including PE/ELF overlays."""
    segments = []
    if len(data) >= 0x40 and data[:2] == b'MZ':
        pe, = struct.unpack_from('<I', data, 0x3c)
        if pe + 24 <= len(data) and data[pe:pe + 4] == b'PE\0\0':
            sections = struct.unpack_from('<H', data, pe + 6)[0]
            opt_size, = struct.unpack_from('<H', data, pe + 20)
            opt = pe + 24
            end = 0
            for index in range(min(sections, 96)):
                at = opt + opt_size + index * 40
                if at + 40 > len(data):
                    break
                name = data[at:at + 8].rstrip(b'\0').decode('latin1', 'replace')
                vsize, vaddr, raw_size, raw_ptr = struct.unpack_from('<IIII', data, at + 8)
                if raw_ptr and raw_size and raw_ptr + raw_size <= len(data):
                    segments.append((name or '#%d' % index, raw_ptr, raw_size))
                    end = max(end, raw_ptr + raw_size)
            if end < len(data):
                segments.append(('overlay', end, len(data) - end))
    elif len(data) >= 52 and data[:4] == b'\x7fELF':
        width = 64 if data[4] == 2 else 32
        headers = []
        strings = b''
        try:
            if width == 64:
                shoff, = struct.unpack_from('<Q', data, 0x28)
                shentsize, = struct.unpack_from('<H', data, 0x3a)
                shnum, = struct.unpack_from('<H', data, 0x3c)
                shstrndx, = struct.unpack_from('<H', data, 0x3e)
                fmt = '<IIQQQQIIQQ'
            else:
                shoff, = struct.unpack_from('<I', data, 0x20)
                shentsize, = struct.unpack_from('<H', data, 0x2e)
                shnum, = struct.unpack_from('<H', data, 0x30)
                shstrndx, = struct.unpack_from('<H', data, 0x32)
                fmt = '<IIIIIIIIII'
            if shentsize >= struct.calcsize(fmt) and shoff and shnum:
                for i in range(min(shnum, 4096)):
                    at = shoff + i * shentsize
                    if at + struct.calcsize(fmt) > len(data):
                        break
                    headers.append(struct.unpack_from(fmt, data, at))
                if 0 <= shstrndx < len(headers):
                    sh = headers[shstrndx]
                    off, size = sh[4], sh[5]
                    if off + size <= len(data):
                        strings = data[off:off + size]
        except struct.error:
            headers = []
        end = 0
        for i, sh in enumerate(headers):
            name_off = sh[0]
            off, size = sh[4], sh[5]
            name = ''
            if strings and name_off < len(strings):
                name = strings[name_off:].split(b'\0', 1)[0].decode('latin1', 'replace')
            if off and size and off + size <= len(data):
                segments.append((name or 'elf#%d' % i, off, size))
                end = max(end, off + size)
        if end and end < len(data):
            segments.append(('overlay', end, len(data) - end))
    if not segments:
        segments.append(('bytes', 0, len(data)))
    return segments


_TEXT_HEX_ASCII = re.compile(rb'(?i)(?<![0-9a-f])[0-9a-f]{64}(?![0-9a-f])')
_TEXT_HEX_UTF16LE = re.compile(rb'(?:[0-9A-Fa-f]\x00){64}')
_TEXT_HEX_UTF16BE = re.compile(rb'(?:\x00[0-9A-Fa-f]){64}')
_B64_BYTES = re.compile(rb'(?<![A-Za-z0-9+/_=-])[A-Za-z0-9+/_-]{43,}={0,2}(?![A-Za-z0-9+/_=-])')
_B64_U8 = re.compile(rb'(?:[A-Za-z0-9+/_]\x00){43,}(?:=\x00){0,2}')
_B64_U16BE = re.compile(rb'(?:\x00[A-Za-z0-9+/_]){43,}(?:\x00=){0,2}')

def _decode_b64_text(raw, encoding):
    try:
        text = raw.decode(encoding).strip()
    except UnicodeDecodeError:
        return None
    for alt in (False, True):
        try:
            out = base64.b64decode(text + '=' * (-len(text) % 4), altchars=b'-_' if alt else None, validate=True)
            if len(out) == 32:
                return out
        except Exception:
            pass
    return None


def _b64_candidates(seg, ptr):
    """Yield ASCII base64-decoded 32-byte keys at their byte offset."""
    for m in _B64_BYTES.finditer(seg):
        raw = m.group()
        for alt in (False, True):
            try:
                out = base64.b64decode(raw + b'=' * (-len(raw) % 4),
                                       altchars=b'-_' if alt else None, validate=True)
                if len(out) == 32:
                    yield out, ptr + m.start(), 'base64'
                    break
            except Exception:
                pass


def _utf16_text_candidates(seg, ptr):
    """Yield UTF-16LE/BE hex and base64 keys using the text's true encoding.

    Both endian views can match the same bytes: a UTF-16BE string followed by
    a NUL also looks like a UTF-16LE string shifted one byte later, and the
    shifted view still decodes to the same characters. Emit matches in byte
    offset order so the earliest, true encoding wins deduplication. The
    decoded text is always validated as hex/base64 of exactly 32 key bytes.
    """
    found = []
    for rx, enc, suffix in (
        (_TEXT_HEX_UTF16LE, 'utf-16le', 'hex'),
        (_TEXT_HEX_UTF16BE, 'utf-16be', 'hex'),
    ):
        for m in rx.finditer(seg):
            try:
                text = m.group().decode(enc)
                out = bytes.fromhex(text)
            except (ValueError, UnicodeDecodeError):
                continue
            if len(out) == 32:
                found.append((m.start(), m.end(), out, enc + '-' + suffix))
    for rx, enc in ((_B64_U8, 'utf-16le'), (_B64_U16BE, 'utf-16be')):
        for m in rx.finditer(seg):
            out = _decode_b64_text(m.group(), enc)
            if out is not None:
                found.append((m.start(), m.end(), out, enc + '-base64'))
    # The same UTF-16 ASCII bytes can decode correctly from an adjacent byte
    # lane (e.g. a NUL-padded LE string viewed as BE one byte earlier). Prefer
    # the aligned code-unit start; at the same start prefer the longer match.
    found.sort(key=lambda item: (0 if item[0] % 4 == 0 else 1 if item[0] % 2 == 0 else 2,
                                 item[0], -(item[1] - item[0])))
    yielded = set()
    for start, end, out, label in found:
        marker = (out, start)
        if marker in yielded:
            continue
        yielded.add(marker)
        yield out, ptr + start, label


def _text_candidates(seg, ptr):
    """Yield (key, file offset, encoding label) from encoded text constants."""
    for m in _TEXT_HEX_ASCII.finditer(seg):
        try:
            yield bytes.fromhex(m.group().decode('ascii')), ptr + m.start(), 'ascii-hex'
        except ValueError:
            pass
    yield from _utf16_text_candidates(seg, ptr)
    yield from _b64_candidates(seg, ptr)


def _rank_segment(item):
    name = item[0].lower()
    if name == '.data':
        return (0, name)
    if name in ('.rdata', '.rodata'):
        return (1, name)
    if name == 'overlay':
        return (2, name)
    if name == '.text':
        return (4, name)
    return (3, name)


def _short_candidates(buf, base, step):
    """Yield padded/repeated 16/8/4-byte key encodings lazily."""
    for at in range(0, max(0, len(buf) - 7), step):
        yield from _short_candidates_at(buf, at, base)


def _short_candidates_at(buf, at, base=0):
    """Yield the short-key encodings that start at one buffer position."""
    s16, s8, s4 = buf[at:at + 16], buf[at:at + 8], buf[at:at + 4]
    if len(s16) == 16:
        for key, kind in ((s16 + s16, 'repeat16'),
                          (s16 + bytes(16), 'zeropad16'),
                          (s16[::-1] + s16[::-1], 'repeat16-reversed'),
                          (s16 + bytes(8) + s8, 'pad16-8')):
            if key != bytes(32) and len(set(key)) >= 2:
                yield key, base + at, kind
    if len(s8) == 8:
        for key, kind in ((s8 * 4, 'repeat8'), (s8 + bytes(24), 'zeropad8')):
            if key != bytes(32) and len(set(key)) >= 2:
                yield key, base + at, kind
    if len(s4) == 4:
        key = s4 * 8
        if key != bytes(32) and len(set(key)) >= 2:
            yield key, base + at, 'repeat4'


def _find_key(exe, probe, fallback=None):
    """Find and fully verify a 32-byte Godot PCK key in a PE/ELF or blob.

    ``probe`` is a cheap first-block/classifier gate. Only ``fallback`` (or an
    authoritative ``probe`` supplied by a legacy caller) can accept a key.
    Standalone key blobs and mapped executable sections share the same staged
    scanner; every lane has an independent bound so a large random file cannot
    make key discovery unbounded.
    """
    path = Path(exe).absolute()
    if not nw.regular(path):
        raise ValueError('密钥来源必须是普通文件：' + str(exe))
    size = path.stat().st_size
    if size > MAX_REASONABLE_KEY_SCAN_BYTES:
        raise ValueError('密钥来源文件过大，拒绝无界扫描')
    data = path.read_bytes()
    segments = sorted(_executable_segments(data), key=_rank_segment)
    is_blob = all(name == 'bytes' for name, _, _ in segments)
    default = bytes(32)
    authoritative = fallback or probe

    # Budgets count candidate windows/probes.  guard is a final shared cap on
    # the number of accept() calls, mainly to keep unusual inputs defensive.
    raw_fwd = [KEY_RAW_ALIGNED_FORWARD_BUDGET]
    raw_rev = [KEY_RAW_ALIGNED_REVERSE_BUDGET]
    raw_windows = [KEY_RAW_ALIGNED_GATE_BUDGET]
    byte_fwd = [KEY_RAW_BYTEWISE_FORWARD_BUDGET]
    byte_rev = [KEY_RAW_BYTEWISE_REVERSE_BUDGET]
    text_budget = [KEY_TEXT_BUDGET]
    short_align = [KEY_SHORT_ALIGNED_BUDGET]
    short_byte = [KEY_SHORT_BYTEWISE_BUDGET]
    container = [KEY_CONTAINER_BUDGET]
    fallback_budget = [MAX_KEY_FALLBACK_PROBES]
    guard = [sum(b[0] for b in (raw_fwd, raw_rev, byte_fwd, byte_rev,
                                text_budget, short_align, short_byte,
                                container, fallback_budget))]

    def accept(key, at, kind, region):
        k = bytes(key)
        if len(k) != 32 or k == default or len(set(k)) < 2:
            return None
        if guard[0] <= 0:
            return None
        # Charge every full candidate window to the shared bound.  Individual
        # stage budgets below are the primary limits; this is a last resort.
        guard[0] -= 1
        # A full decrypt/MD5 verifier is the authority.  When the caller also
        # supplied a cheap first-block gate, run that gate first so a noisy
        # blob does not pay for a directory or file decryption per window.
        if fallback is not None and not probe(k):
            return None
        if not authoritative(k):
            return None
        label = kind if fallback is None else kind + '-verified'
        return k, {'section': region, 'offset': at,
                   'aligned': 4 if at % 4 == 0 else 1, 'encoding': label}

    def code_like(name):
        return name.lower() in ('.text', '.textbss', '__text')

    # 1) Four-byte-aligned raw windows.  Windows are visited across the whole
    # blob (bounded by MAX_ALIGNED_SCAN_BYTES) until the independent aligned
    # window budget runs out.  Forward and reversed byte order have separate
    # probe budgets, so noisy aligned data cannot starve the reverse lane.
    for name, ptr, seg_size in segments:
        if raw_windows[0] <= 0 or guard[0] <= 0:
            break
        limit = min(seg_size, MAX_ALIGNED_SCAN_BYTES)
        seg = data[ptr:ptr + limit]
        for at in range(0, max(0, len(seg) - 31), 4):
            if raw_windows[0] <= 0 or (raw_fwd[0] <= 0 and raw_rev[0] <= 0) or guard[0] <= 0:
                break
            # Charge skipped/all-zero windows too, otherwise a zero-filled
            # 96 MiB region could spin in Python without consuming a budget.
            raw_windows[0] -= 1
            key = seg[at:at + 32]
            if key == default or len(set(key)) < 2:
                continue
            if raw_fwd[0] > 0:
                raw_fwd[0] -= 1
                r = accept(key, ptr + at, 'raw', name)
                if r:
                    return r
            rev = key[::-1]
            if raw_rev[0] > 0 and rev != key:
                raw_rev[0] -= 1
                r = accept(rev, ptr + at, 'reversed', name)
                if r:
                    return r

    # 2) Raw bytewise lanes for offsets that are not 4-byte aligned.  Aligned
    # offsets were already handled above.  Forward and reverse have separate
    # contiguous-prefix budgets; each budget also bounds work on padded/zero
    # regions where no probe is necessary.
    for name, ptr, seg_size in segments:
        if (byte_fwd[0] <= 0 and byte_rev[0] <= 0) or guard[0] <= 0:
            break
        if not is_blob and code_like(name):
            continue
        limit = min(seg_size, MAX_BYTEWISE_SCAN_BYTES)
        seg = data[ptr:ptr + limit]
        for at in range(1, max(0, len(seg) - 31)):
            if byte_fwd[0] <= 0:
                break
            if at & 3 == 0:
                continue
            byte_fwd[0] -= 1
            r = accept(seg[at:at + 32], ptr + at, 'raw-bytewise', name)
            if r:
                return r
        for at in range(1, max(0, len(seg) - 31)):
            if byte_rev[0] <= 0 or guard[0] <= 0:
                break
            if at & 3 == 0:
                continue
            key = seg[at:at + 32]
            rev = key[::-1]
            if rev == key:
                byte_rev[0] -= 1
                continue
            byte_rev[0] -= 1
            r = accept(rev, ptr + at, 'raw-bytewise-reversed', name)
            if r:
                return r

    # 3) ASCII/UTF-16LE/BE hex and standard or URL-safe Base64 constants in
    # non-code regions (or anywhere in a standalone key blob).
    for name, ptr, seg_size in segments:
        if text_budget[0] <= 0 or guard[0] <= 0:
            break
        if not is_blob and code_like(name):
            continue
        limit = min(seg_size, MAX_TEXT_SCAN_BYTES)
        seg = data[ptr:ptr + limit]
        for key, at, kind in _text_candidates(seg, ptr):
            if text_budget[0] <= 0 or guard[0] <= 0:
                break
            text_budget[0] -= 1
            r = accept(key, at, kind, name)
            if r:
                return r

    # 4) Repeated or zero-padded 16/8/4-byte constants at aligned offsets.
    # Generated encodings are charged individually; a window that produces no
    # encoding (for example an all-zero region) is still charged one unit.
    for name, ptr, seg_size in segments:
        if short_align[0] <= 0 or guard[0] <= 0:
            break
        if not is_blob and code_like(name):
            continue
        limit = min(seg_size, MAX_ALIGNED_SCAN_BYTES)
        seg = data[ptr:ptr + limit]
        for at in range(0, max(0, len(seg) - 7), 4):
            if short_align[0] <= 0 or guard[0] <= 0:
                break
            candidates = list(_short_candidates_at(seg, at, ptr))
            if not candidates:
                short_align[0] -= 1
                continue
            for key, key_at, kind in candidates:
                if short_align[0] <= 0 or guard[0] <= 0:
                    break
                short_align[0] -= 1
                r = accept(key, key_at, kind, name)
                if r:
                    return r

    # 5) Bounded short-form fallback on a non-aligned prefix.  Aligned offsets
    # were already covered by stage 4; skipping them avoids duplicate probes.
    for name, ptr, seg_size in segments:
        if short_byte[0] <= 0 or guard[0] <= 0:
            break
        if not is_blob and code_like(name):
            continue
        limit = min(seg_size, MAX_SHORT_BYTEWISE_SCAN_BYTES)
        seg = data[ptr:ptr + limit]
        for at in range(0, max(0, len(seg) - 7)):
            if short_byte[0] <= 0 or guard[0] <= 0:
                break
            if at & 3 == 0:
                continue
            candidates = list(_short_candidates_at(seg, at, ptr))
            if not candidates:
                short_byte[0] -= 1
                continue
            for key, key_at, kind in candidates:
                if short_byte[0] <= 0 or guard[0] <= 0:
                    break
                short_byte[0] -= 1
                r = accept(key, key_at, kind, name)
                if r:
                    return r

    # 6) Header gaps and container-wide aligned windows.  A standalone blob
    # already went through stage 1, so this is only needed for PE/ELF headers.
    if not is_blob:
        for at in range(0, max(0, len(data) - 31), 4):
            if container[0] <= 0 or guard[0] <= 0:
                break
            container[0] -= 1
            r = accept(data[at:at + 32], at, 'raw', 'container')
            if r:
                return r

    # 7) Bounded final fallback: code sections, where a small unusual raw
    # constant may sit outside the ranked data sections.  It still has to pass
    # the cheap gate and the authoritative verifier through accept().
    if fallback is not None:
        for name, ptr, seg_size in segments:
            if fallback_budget[0] <= 0 or guard[0] <= 0:
                break
            if not code_like(name):
                continue
            limit = min(seg_size, MAX_CODE_SCAN_BYTES)
            seg = data[ptr:ptr + limit]
            for at in range(0, max(0, len(seg) - 31), 4):
                if fallback_budget[0] <= 0 or guard[0] <= 0:
                    break
                fallback_budget[0] -= 1
                r = accept(seg[at:at + 32], ptr + at, 'raw', name)
                if r:
                    return r
    return None, None

def _rewrite_blocks(pack, target, *, replacements=None, added=None, deduplicate=False):
    """Write to a private staging file. Keep original path bytes, flags, gaps and trailer."""
    header = pack._header
    if pack.info.get('embedded') or header['archive_offset'] or pack.info.get('aliases'):
        raise ValueError('需要未共享数据区的独立 PCK')
    if pack.protected and pack.key is None:
        raise ValueError('加密回封缺少已验证密钥')
    replacements = replacements or {}
    added = added or {}
    if deduplicate and (replacements or added):
        raise ValueError('须先变换媒体，再按成品内容去重')
    if set(added) & pack.by_name.keys() or not set(replacements) <= pack.by_name.keys():
        raise ValueError('回封资源路径冲突或不存在')
    base, directory = header['file_base'], header['dir_offset']
    with pack.path.open('rb') as src, target.open('xb') as dst:
        pack.check(src)
        if pack.info['directory_encrypted']:
            decoded = _decrypt_dir_blob(src, pack.key, header, records=True)
            if decoded is None:
                raise ValueError('目录复核失败')
            records, end = decoded
            src.seek(end)
            tail = exact(src, header['archive_end']-end)
        else:
            src.seek(directory+4)
            records = bytearray(exact(src, header['archive_end']-directory-4))
        fields = {}
        pos = 0
        for row in pack.entries:
            pos += 4 + struct.unpack_from('<I', records, pos)[0]
            fields[row.name] = pos
            pos += RECORD.size
        if not pack.info['directory_encrypted']:
            tail = records[pos:]
            del records[pos:]
        if pos != len(records):
            raise ValueError('PCK 目录长度不一致')

        def copy(stop):
            while src.tell() < stop:
                dst.write(exact(src, min(CHUNK, stop-src.tell())))

        def identical(a, b):
            # Different IVs do not imply different content. Never share across flags.
            if a.encrypted:
                return pack.read_bytes(src, a) == pack.read_bytes(src, b)
            for i in range(0, a.size, CHUNK):
                n = min(CHUNK, a.size-i)
                src.seek(a.offset+i)
                left = exact(src, n)
                src.seek(b.offset+i)
                if left != exact(src, n):
                    return False
            return True

        src.seek(0)
        first = {}
        duplicates = saved = 0
        budget = pack.info['bytes'] - (pack.info['unpacked_bytes']+31)//32
        for row in sorted(pack.entries, key=lambda e: (e.offset, e.stored_size)):
            field = fields[row.name]
            offset = row.offset-base-saved
            if row.name in replacements:
                copy(row.offset)
                data = Path(replacements[row.name]).read_bytes()
                RECORD.pack_into(records, field, offset, len(data), hashlib.md5(data).digest(), row.flags)
                block = _encrypt_blob(data, pack.key) if row.encrypted else data
                pad = (row.stored_size-len(block)) % 16
                dst.write(block)
                dst.write(bytes(pad))
                saved += row.stored_size-len(block)-pad
                src.seek(row.offset+row.stored_size)
                continue
            if not row.stored_size and row.offset < src.tell():
                offset = dst.tell()-base
            elif deduplicate and row.stored_size >= 16:
                signature = row.flags, row.size, row.md5
                if signature not in first:
                    first[signature] = row, offset
                else:
                    previous, shared = first[signature]
                    gain = row.stored_size//16*16
                    copy(row.offset)
                    if saved+gain <= budget and identical(previous, row):
                        offset = shared
                        saved += gain
                        duplicates += 1
                        dst.write(bytes(row.stored_size-gain))
                        src.seek(row.offset+row.stored_size)
                    else:
                        src.seek(row.offset)
            struct.pack_into('<Q', records, field, offset)
        copy(directory)
        if dst.tell() != directory-saved:
            raise ValueError('PCK 数据区偏移错误')
        for name, data in added.items():
            path = name.encode('utf8')
            path += bytes(-len(path) % 4)
            dst.write(bytes(-dst.tell() % 16))
            records.extend(struct.pack('<I', len(path))+path)
            records.extend(RECORD.pack(dst.tell()-base, len(data), hashlib.md5(data).digest(), 0))
            dst.write(data)
        new_directory = dst.tell()
        dst.write(struct.pack('<I', len(pack.entries)+len(added)))
        dst.write(_encrypt_blob(records, pack.key) if pack.info['directory_encrypted'] else records)
        dst.write(tail)
        dst.seek(32)
        dst.write(struct.pack('<Q', new_directory))
        pack.check(src)
    return duplicates, saved


def _compact_blocks(pack, target):
    return _rewrite_blocks(pack, target, deduplicate=True)


def compact(pack, dest, workers, webp, method, quality, cache, progress, deduplicate=True):
    if pack.info.get('aliases'):
        raise ValueError('已共享数据的 PCK 可读取和导出，重新裁剪请使用原包')
    if pack.info.get('embedded'):
        raise ValueError('嵌入 EXE/PE/ELF 的 Godot PCK 暂不支持压缩/重封')
    if type(deduplicate) is not bool:
        raise ValueError('deduplicate 应为布尔值')
    if type(workers) is not int or not 1 <= workers <= 16 or type(webp) is not bool:
        raise ValueError('Godot 并发数应为 1–16，webp 应为布尔值')
    if not dest or Path(dest).suffix.lower() != '.pck':
        raise ValueError('需要新的 .pck 输出路径')
    target = Path(dest).absolute()
    if os.path.lexists(target):
        raise FileExistsError(target)
    for parent in target.parents:
        nw.directory(parent)
    if shutil.disk_usage(target.parent).free < pack.info['bytes']*(2 if webp else 1):
        raise OSError('PCK 暂存空间不足')

    def phase(label):
        def tick(n, count, done, total):
            if progress and (n == count or n % (32*max(1, count//384)) == 0):
                print(json.dumps(dict(event='progress', phase=label, completed=n, total=count)), flush=True)
        return tick

    pack.process(pack.entries, workers=workers, progress=phase('源包校验'))
    names = []
    if webp and pack.info['version'] == 4 and pack.info['godot'].startswith('4.7.'):
        with pack.path.open('rb') as src:
            pack.check(src)
            for e in sorted(pack.entries, key=lambda e: e.offset):
                if e.name.lower().endswith('.ctex') and 81 <= e.size <= 64 << 20:
                    if e.encrypted:
                        marker = pack.read_bytes(src, e)[64:72]
                    else:
                        src.seek(e.offset+64)
                        marker = exact(src, 8)
                    if marker == b'WEBPVP8L':
                        names.append(e.name)
    with tempfile.TemporaryDirectory(dir=target.parent, prefix='.dt-compact-') as temp:
        work = Path(temp)
        current = pack
        changes = {}
        if names:
            from godot_webp import compress
            path = work/'images.pck'
            result = compress(pack, str(path), names, workers, cache=cache, method=method,
                              quality=quality, progress=phase('无损 WebP'))
            if result['count']:
                current = pack.reopen(path)
                changes = {r['name']: r['ctex_sha256'] for r in result['entries'] if r['saved']}
                if list(current.by_name) != list(pack.by_name):
                    raise ValueError('贴图回封后路径不符')
                with current.path.open('rb') as stream:
                    for e in current.entries:
                        if e.name in changes:
                            if hashlib.sha256(current.read_bytes(stream, e)).hexdigest() != changes[e.name]:
                                raise ValueError('贴图回封摘要不符')
                        elif e.md5 != pack.by_name[e.name].md5 or e.size != pack.by_name[e.name].size:
                            raise ValueError('未选条目发生变化')
        out = work/'out.pck'
        duplicates, dedup = _compact_blocks(current, out) if deduplicate else (0, 0)
        if not duplicates:
            out.unlink(missing_ok=True)
            shutil.copyfile(current.path, out)
        check = current.reopen(out)
        if (list(current.by_name) != list(check.by_name) or
                check.info['flags'] != current.info['flags'] or check.info.get('aliases', 0) != duplicates or
                any((a.size, a.md5, a.flags) != (b.size, b.md5, b.flags)
                    for a, b in zip(current.entries, check.entries)) or
                check.info['bytes'] != current.info['bytes']-dedup):
            raise ValueError('去重后清单或体积不符')
        report = check.process(check.entries, workers=workers, progress=phase('成品复核'))
        with pack.path.open('rb') as src:
            pack.check(src)
        before, after = pack.info['bytes'], check.info['bytes']
        if os.path.lexists(target):
            raise FileExistsError(target)
        out.rename(target)
    return dict(format='godot-pck-1', files=pack.info['files'], verified=report['verified'],
                deduplicate=deduplicate, duplicates=duplicates, dedup_saved=dedup, webp=len(changes), candidates=len(names),
                directory_encrypted=check.info['directory_encrypted'], encrypted_files=check.info['encrypted_files'],
                webp_saved=before-current.info['bytes'], before=before, after=after, saved=before-after)


def compact_media(pack, dest, workers, webp, method, webp_quality, cache, progress, deduplicate,
                  video_mode, quality, av1_preset, av1_crf, audio, opus_rate, embedded_source=False):
    """Transcode before CTEX and block sharing. Never edit an existing game or its runtime."""
    if pack.info.get('aliases'):
        raise ValueError('已共享数据的 PCK 可读取和导出，重新裁剪请使用原包')
    if pack.info.get('embedded'):
        return _compact_embedded_media(pack, dest, workers, webp, method, webp_quality, cache, progress,
                                       deduplicate, video_mode, quality, av1_preset, av1_crf, audio, opus_rate)
    if video_mode not in (None, 'keep', 'inter', 'av1') or type(audio) is not bool:
        raise ValueError('无效的 Godot 媒体设置')
    if dest and os.path.lexists(dest):raise FileExistsError(dest)
    if not dest or Path(dest).suffix.lower() != '.pck':
        raise ValueError('需要新的 .pck 输出路径')
    if type(workers) is not int or not 1 <= workers <= 16 or type(webp) is not bool or type(deduplicate) is not bool:
        raise ValueError('无效的 Godot 压缩参数')
    target = Path(dest).absolute()
    for parent in target.parents:
        nw.directory(parent)
    videos = [e.name for e in pack.videos() if e.name.lower().endswith('.ogv')]
    notes = []
    stats = dict(video_mode=video_mode or 'keep', av1_preset=av1_preset, av1_crf=av1_crf,
                 quality=quality, audio=audio, opus_rate=opus_rate, videos=0, soundtracks=0, voices=0,
                 audio_files=sum(e.name.endswith(('.mp3str','.oggvorbisstr','.sample')) for e in pack.entries),
                 runtime_bytes=0, notes=notes, skipped={})
    def tick(label):
        def report(n,total,*args):
            if progress and (n==total or n % max(1,total//20)==0):
                print(json.dumps(dict(event='progress',phase=label,completed=n,total=total)),flush=True)
        return report


    if video_mode in ('inter','av1') and not videos:
        notes.append('未找到 OGV 视频')
    extension_ok = pack.info['version']==4 and pack.info['godot'].startswith('4.7.')
    from godot_gpu import prepare as gpu_prepare, supported
    from godot_av1 import lib
    from godot_voice import discover
    capable=supported(pack,lib) and (embedded_source or nw.regular(pack.path.with_suffix('.exe')))
    voices=bool(audio and capable and discover(pack))
    gpu=webp and capable
    stats.update(gpu=0,gpu_saved=0,gpu_candidates=0,voice_saved=0,skipped_voices=0)
    if (audio or webp) and not capable:notes.append('缺少同名 EXE 或扩展 ABI 不兼容，保留 GPU 与配音')
    av1 = video_mode=='av1' and bool(videos)
    inter = video_mode=='inter' and bool(videos)
    if audio and not voices:
        notes.append('没有可用的非循环 Vorbis 配音映射')
    if av1 and not extension_ok:
        notes.append('AV1 需要 Godot 4.7 独立 PCK v4，已保留原资源')
        av1 = False
    if gpu or av1 or voices or inter:
        tick('媒体处理前校验')(0,1)
        pack.process(pack.entries, workers=workers, progress=tick('媒体处理前校验'))
    with tempfile.TemporaryDirectory(dir=target.parent,prefix='.dt-media-') as tmp:
        work=Path(tmp)
        release=work/'media'
        current=pack
        runtime=[]
        extra={}
        if gpu:
            textures=gpu_prepare(current,work,workers,progress,stats)
            if set(textures)&set(extra):raise ValueError('GPU 重复替换')
            extra.update(textures)
        if av1 or voices or extra:
            from godot_av1 import convert,expected,digest
            tick('AV1 视频' if av1 else 'Opus 配音')(0,len(videos) if av1 else 1)
            info=convert(current,release,videos if av1 else [],workers,progress,av1_preset,av1_crf,
                         opus_rate if voices else None,None,'av1' if av1 else None,quality,
                         extra=extra,embedded_source=embedded_source or current.path!=pack.path)
            stats.update(voices=info.get('voices',0),soundtracks=info.get('soundtracks',0),
                         voice_saved=info.get('voice_saved',0),skipped=info.get('skipped',{}),
                         skipped_voices=info.get('skipped_voices',0))
            stats['videos']=info['count']-stats['voices']-len(extra)
            if voices and not stats['voices']:
                notes.append('没有符合格式和节省要求的配音，保留原音频')
            if info['count']:
                current=pack.reopen(release/pack.path.name)
                for key,sha in expected.items():
                    if key=='dct.gdextension':continue
                    f=release/key
                    if digest(f)!=sha:raise ValueError('播放扩展校验失败')
                    to=target.parent/key
                    if os.path.lexists(to):
                        if not nw.regular(to) or digest(to)!=sha:raise FileExistsError('播放组件同名冲突 '+key)
                    else:
                        stats['runtime_bytes']+=f.stat().st_size
                        runtime.append((f,to))
        if inter:
            from godot_video import compress
            from delta import audio_encoder
            ff=audio_encoder()
            if not ff:raise ValueError('Theora 需要 FFmpeg')
            path=work/'theora.pck'
            tick('Theora 帧间')(0,len(videos))
            info=compress(current.path,path,names=videos,ff=ff,quality=quality,workers=workers,
                          progress=tick('Theora 帧间'),pack=current,theora_mode='inter')
            stats.update(videos=info['count'],soundtracks=info['soundtracks'],skipped=info['skipped'])
            if info['count']:current=pack.reopen(path)
        if stats['skipped']:
            notes.append('跳过 %d 段视频，首项原因是%s'%(len(stats['skipped']),next(iter(stats['skipped'].values()))))
        report=compact(current,work/'result.pck',workers,webp,method,webp_quality,cache,progress,deduplicate)
        with pack.path.open('rb') as src:pack.check(src)
        before=pack.info['bytes']
        report.update(before=before,saved=before-report['after'],media_saved=before-current.info['bytes'],
                      workers=workers,webp_method=method,webp_quality=webp_quality,**stats)
        moved=[]
        try:
            for f,to in runtime:
                if os.path.lexists(to):raise FileExistsError(to)
                f.rename(to)
                moved.append(to)
            if os.path.lexists(target):raise FileExistsError(target)
            (work/'result.pck').rename(target)
        except Exception:
            for to in moved:to.unlink(missing_ok=True)
            raise
        return report


def _compact_embedded_media(pack, dest, workers, webp, method, webp_quality, cache, progress, deduplicate,
                            video_mode, quality, av1_preset, av1_crf, audio, opus_rate):
    """Compact an official footer-bound GDPC and publish a new runnable EXE copy."""
    if not dest or Path(dest).suffix.lower() != '.exe':
        raise ValueError('嵌入 PCK 压缩必须输出到尚不存在的新 .exe')
    target = Path(dest).absolute()
    if os.path.lexists(target):
        raise FileExistsError(target)
    if pack.info.get('aliases'):
        raise ValueError('已共享数据区间的嵌入 PCK 不允许再次回封')
    header = pack._header
    source_size = pack.path.stat().st_size
    if source_size - header['archive_end'] != 12:
        raise ValueError('仅支持带官方 12 字节 GDPC footer 的嵌入 EXE')
    with pack.path.open('rb') as stream:
        stream.seek(source_size - 4)
        if exact(stream, 4) != b'GDPC':
            raise ValueError('嵌入 EXE 缺少官方 GDPC footer')
        stream.seek(source_size - 12)
        footer_size, = struct.unpack('<Q', exact(stream, 8))
        if footer_size != header['archive_bytes']:
            raise ValueError('EXE footer 长度与识别到的 PCK 边界不一致')
    for parent in target.parents:
        nw.directory(parent)
    with tempfile.TemporaryDirectory(dir=target.parent, prefix='.dt-embedded-') as temp:
        work = Path(temp)
        standalone = work / 'source.pck'
        compacted = work / 'compact.pck'
        with pack.path.open('rb') as src, standalone.open('xb') as dst:
            src.seek(header['archive_offset'])
            remaining = header['archive_bytes']
            while remaining:
                block = exact(src, min(CHUNK, remaining))
                dst.write(block)
                remaining -= len(block)
        with standalone.open('r+b') as stream:
            stream.seek(24)
            stream.write(struct.pack('<Q', header['relative_file_base']))
            stream.write(struct.pack('<Q', header['relative_dir_offset']))
        standalone_pack = Pack(standalone)
        report = compact_media(standalone_pack, str(compacted), workers, webp, method, webp_quality,
                               cache, progress, deduplicate, video_mode, quality, av1_preset,
                               av1_crf, audio, opus_rate, embedded_source=True)
        if os.path.lexists(target):
            raise FileExistsError(target)
        with target.open('xb') as dst, pack.path.open('rb') as src, compacted.open('rb') as pck:
            src.seek(0)
            remaining = header['archive_offset']
            while remaining:
                block = exact(src, min(CHUNK, remaining))
                dst.write(block)
                remaining -= len(block)
            shutil.copyfileobj(pck, dst, CHUNK)
            new_pck_size = compacted.stat().st_size
            dst.write(struct.pack('<Q', new_pck_size))
            dst.write(b'GDPC')
        try:
            rebuilt = _open_pack(target)
            verified = rebuilt.process(rebuilt.entries, workers=workers)
            if verified['verified'] != report['files'] or not set(pack.by_name)<=set(rebuilt.by_name):
                raise ValueError('重组 EXE 的 PCK 全量校验数量不符')
        except Exception:
            target.unlink(missing_ok=True)
            raise
        # The embedded staging directory is temporary. Publish dependencies beside the new EXE.
        moved=[]
        try:
            if report['runtime_bytes']:
                from godot_av1 import expected,digest
                for key,sha in expected.items():
                    if key=='dct.gdextension':continue
                    dep=work/key
                    out=target.parent/key
                    if digest(dep)!=sha:raise ValueError('嵌入运行库摘要不符')
                    if os.path.lexists(out):
                        if not nw.regular(out) or digest(out)!=sha:raise FileExistsError(out)
                    else:
                        dep.rename(out)
                        moved.append(out)
        except Exception:
            target.unlink(missing_ok=True)
            for out in moved:out.unlink(missing_ok=True)
            raise
        report.update(container='embedded-exe', original_files=pack.info['files'], verified=verified['verified'],
                      before=source_size, after=target.stat().st_size,
                      pck_before=pack.info['archive_bytes'], pck_after=new_pck_size,
                      saved=source_size-target.stat().st_size)
        return report
def _repack_encrypted(pack, dest, replacements=None, *, added=None, progress=None):
    """Keep source flags, validate both sides, publish only a complete new PCK."""
    if pack.info.get('embedded') or pack.key is None or pack.info.get('aliases'):
        raise ValueError('加密回封需要独立 PCK、已验证密钥且无共享数据区间')
    replacements = {} if replacements is None else replacements
    added = added or {}
    if not isinstance(replacements, dict) or not set(replacements).issubset(pack.by_name):
        raise ValueError('replacements 必须是 PCK 内路径到普通文件路径的对象')
    if not dest or Path(dest).suffix.lower() != '.pck' or os.path.lexists(dest):
        raise ValueError('请指定尚不存在的新 .pck 输出路径')
    target = Path(dest).absolute()
    for parent in target.parents:
        nw.directory(parent)
    for name, path in replacements.items():
        if not isinstance(path, (str, Path)) or not nw.regular(Path(path)):
            raise ValueError('替换资源必须是普通文件：' + name)
    # Untouched blocks are checked in the final pass. Validate originals before replacing them.
    if replacements:
        pack.process([pack.by_name[name] for name in replacements])
    with tempfile.TemporaryDirectory(dir=target.parent, prefix='.dt-repack-') as tmp:
        out = Path(tmp)/'checked.pck'
        _rewrite_blocks(pack, out, replacements=replacements, added=added)
        check = pack.reopen(out)
        if list(check.by_name) != list(pack.by_name)+list(added) or check.info['flags'] != pack.info['flags']:
            raise ValueError('加密回封后的目录校验失败')
        for e in check.entries:
            old = pack.by_name.get(e.name)
            if e.flags != (old.flags if old else 0):
                raise ValueError('加密标志发生变化：'+e.name)
            if e.name in replacements:
                with Path(replacements[e.name]).open('rb') as stream:
                    expected = hashlib.file_digest(stream, 'md5').hexdigest()
            elif old:
                expected = old.md5
            else:
                expected = hashlib.md5(added[e.name]).hexdigest()
            if e.md5 != expected:
                raise ValueError('回封内容摘要不符：'+e.name)
        report = check.process(check.entries, progress=progress)
        if report['verified'] != len(check.entries):
            raise ValueError('加密回封未全量复核')
        with pack.path.open('rb') as src:
            pack.check(src)
        if os.path.lexists(target):
            raise FileExistsError(target)
        out.rename(target)
    return dict(files=len(check.entries), replaced=len(replacements), verified=report['verified'],
                bytes=check.info['bytes'], directory_encrypted=check.info['directory_encrypted'],
                encrypted_files=check.info['encrypted_files'])


def _open_pack(path, key=None, exe=None, auto_key=True):
    path = Path(path).absolute()
    if not nw.regular(path):
        raise ValueError('需要普通文件')
    candidates = discover_pck(path)
    if not candidates:
        return Pack(path, key=key, exe=exe, auto_key=auto_key)
    total = path.stat().st_size
    candidates.sort(key=lambda h: (h['archive_end'] in (total, total - 12), h['archive_bytes']), reverse=True)
    h = candidates[0]
    if h['archive_offset'] == 0:
        return Pack(path, key=key, exe=exe, auto_key=auto_key)
    return PackBound(path, h, key=key, exe=exe, auto_key=auto_key)


class PackBound(Pack):
    """A standard GDPC archive embedded in an executable or another container."""

    def __init__(self, path, header, key=None, exe=None, auto_key=True):
        self.path = Path(path).absolute()
        if not nw.regular(self.path):
            raise ValueError('需要普通文件')
        self.key = parse_key(key) if key is not None else None
        self.key_source = None
        self.file_base = header['file_base']
        self._header = header
        self._container_header = header
        with self.path.open('rb') as stream:
            self.identity = self.signature(stream)
            self.container_bytes = os.fstat(stream.fileno()).st_size
            rows, count = self._load_index(stream, header, exe or self.path, auto_key)
            self.info = self._info(header, rows, count, True, stream)
        self.by_name = {e.name: e for e in rows}
        self.entries = rows


def find_key(path, exe=None):
    """Public key discovery helper. A key is returned only after verification."""
    pack = _open_pack(path, exe=exe)
    return pack.key, pack.info


def inspect_file(path):
    """Probe a standalone or executable-bound standard Godot v3/v4 archive."""
    path = Path(path).absolute()
    if not nw.regular(path):
        raise ValueError('需要普通文件')
    with path.open('rb') as stream:
        head = stream.read(4)
    if head == b'HCPK':
        raise ValueError('检测到 HCPK 自定义 Godot 包，不是标准 GDPC，暂不支持')
    candidates = discover_pck(path)
    if not candidates:
        return Pack(path).info
    total = path.stat().st_size
    candidates.sort(key=lambda h: (h['archive_end'] in (total, total - 12), h['archive_bytes']), reverse=True)
    h = candidates[0]
    pack = Pack(path) if h['archive_offset'] == 0 else PackBound(path, h)
    return pack.info


def dispatch(action, path, dest=None, names=None, workers=4, progress=False, quality=6, theora_mode='intra', cache=None, av1_preset=8, av1_crf=35, webp_method=5, webp_quality=90, all_ogv=False, opus_rate=32, voice_names=None, video_mode=None, key=None, exe=None, webp=True, deduplicate=True, audio=False, replacements=None):
    pack = _open_pack(path, key=key, exe=exe)
    if action == 'findkey':
        return dict(key=pack.key.hex() if pack.key else None, key_source=pack.key_source,
                    key_checked=pack.key is not None, info=pack.info)
    if action == 'repack-encrypted':
        return _repack_encrypted(pack, dest, replacements)
    if pack.info.get('aliases') and action not in ('probe', 'list', 'videos', 'verify', 'extract', 'stage-videos', 'findkey'):
        raise ValueError('已共享数据的 PCK 可读取和导出，重新裁剪请使用原包')
    rebuild_actions = ('compact', 'compress-media', 'compress-voice', 'compress-av1', 'compress-webp', 'compress-videos')
    if action in rebuild_actions and pack.info.get('embedded') and action != 'compact':
        raise ValueError('嵌入 EXE/PE/ELF 的 Godot PCK 暂不支持压缩/重封')
    if action == 'compact':
        if names is not None or all_ogv:
            raise ValueError('compact 只处理完整 PCK')
        return compact_media(pack, dest, workers, webp, webp_method, webp_quality, cache, progress,
                             deduplicate, video_mode, quality, av1_preset, av1_crf, audio, opus_rate)
    if all_ogv:
        if all_ogv is not True or action not in ('compress-av1', 'compress-videos', 'compress-media') or names is not None:
            raise ValueError('all_ogv 仅用于回封视频，不能与清单同时使用')
        names = [e.name for e in pack.videos() if Path(e.name).suffix.lower() == '.ogv']
        if not names and action != 'compress-media':
            return dict(count=0, skipped={})
    if action == 'compress-media':
        if video_mode not in ('av1', 'inter', 'intra') or names is None:
            raise ValueError('需要视频配置和清单')
        from godot_av1 import convert
        return convert(pack, dest, names, workers, progress, av1_preset, av1_crf, opus_rate, voice_names, video_mode, quality)
    if action == 'compress-voice':
        from godot_av1 import convert
        return convert(pack, dest, [], workers, progress, voice_rate=opus_rate, voice_names=names)
    if action == 'compress-av1':
        from godot_av1 import convert
        return convert(pack, dest, names, workers, progress, av1_preset, av1_crf)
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
