"""Lossless, single-base RGBA deltas with bounded zlib decoding.

encode(base_rgba, target_rgba, width, height) -> bytes
decode(base_rgba, payload, width, height) -> bytes

RGBA bytes are never converted through an image format. RGB values under zero
alpha therefore remain intact. Invalid inputs raise ValueError or TypeError.
Images are limited to 64 MiB of RGBA bytes and 65536 pixels on either axis.
The caller supplies a complete base image, never another delta payload.

Wire format, little endian: <8sBBHIIQQQ32s32s followed by one zlib stream.
Fields are magic, version, mode, tile edge, width, height, RGBA byte length,
uncompressed body length, compressed body length, base SHA-256, target SHA-256.
Modes 0/1/2 are full XOR, tiled XOR, identical. Identical has no stream or body.
Mode 3 stores a row-major LSB-first bit per pixel (zero padding), followed by
R, G, B, A planes of the selected target pixels, each in increasing pixel order.
A tiled body is a uint32 count followed by ascending uint32 tile indices and
exact edge-clipped RGBA XOR bytes. Tiles use row-major 32x32 cells.
"""

import hashlib
import struct
import zlib

import numpy as np

__all__ = ["encode", "decode"]

_MAGIC = b"CGTDELTA"
_VERSION = 1
_FULL, _TILED, _SAME, _PLANAR = 0, 1, 2, 3
_TILE = 32
_HEADER = struct.Struct("<8sBBHIIQQQ32s32s")
_U32 = struct.Struct("<I")
_MAX_RGBA = 64 * 1024 * 1024
_MAX_DIMENSION = 65536
# Conservative bound on clipped-cell count for any admitted image.
_MAX_TILES = 65536
_MAX_BODY = _MAX_RGBA + _MAX_RGBA // 32
_MAX_COMPRESSED = _MAX_BODY + 1024 * 1024


def _size(width, height):
    if type(width) is not int or type(height) is not int:
        raise TypeError("width and height must be integers")
    if not (1 <= width <= _MAX_DIMENSION and 1 <= height <= _MAX_DIMENSION):
        raise ValueError("image dimensions exceed codec limits")
    length = width * height * 4
    if length > _MAX_RGBA:
        raise ValueError("RGBA image exceeds 64 MiB limit")
    return length


def _bytes(value, length, name):
    if not isinstance(value, bytes):
        raise TypeError(name + " must be bytes")
    if len(value) != length:
        raise ValueError(name + " has incorrect length")


def _digest(value):
    return hashlib.sha256(value).digest()


def encode(base_rgba: bytes, target_rgba: bytes, width: int, height: int) -> bytes:
    """Choose the smaller compressed full-XOR or changed-tile-XOR body."""
    length = _size(width, height)
    _bytes(base_rgba, length, "base_rgba")
    _bytes(target_rgba, length, "target_rgba")
    base_hash, target_hash = _digest(base_rgba), _digest(target_rgba)
    if base_rgba == target_rgba:
        return _HEADER.pack(_MAGIC, _VERSION, _SAME, _TILE, width, height,
                            length, 0, 0, base_hash, target_hash)

    xor = np.bitwise_xor(np.frombuffer(base_rgba, dtype=np.uint8),
                         np.frombuffer(target_rgba, dtype=np.uint8))
    full = zlib.compress(xor, level=6)
    image = xor.reshape(height, width, 4)
    columns = (width + _TILE - 1) // _TILE
    parts = []
    count = 0
    for y in range(0, height, _TILE):
        for x in range(0, width, _TILE):
            tile = image[y:y + _TILE, x:x + _TILE]
            if np.any(tile):
                index = (y // _TILE) * columns + x // _TILE
                parts.extend((_U32.pack(index), tile.tobytes()))
                count += 1
    body = _U32.pack(count) + b"".join(parts)
    tiled = zlib.compress(body, level=6)
    mode, raw_length, compressed = _FULL, length, full
    if len(tiled) < len(full):
        mode, raw_length, compressed = _TILED, len(body), tiled
    return _HEADER.pack(_MAGIC, _VERSION, mode, _TILE, width, height,
                        length, raw_length, len(compressed), base_hash,
                        target_hash) + compressed


def _inflate(compressed, expected):
    inflater = zlib.decompressobj()
    try:
        raw = inflater.decompress(compressed, expected + 1)
    except zlib.error as exc:
        raise ValueError("invalid zlib stream") from exc
    if (len(raw) != expected or not inflater.eof or inflater.unconsumed_tail
            or inflater.unused_data):
        raise ValueError("zlib length mismatch, truncation or trailing data")
    return raw


def decode(base_rgba: bytes, payload: bytes, width: int, height: int, *, restore=None) -> bytes:
    """Validate dimensions, lengths and both hashes before returning RGBA."""
    length = _size(width, height)
    _bytes(base_rgba, length, "base_rgba")
    if not isinstance(payload, bytes):
        raise TypeError("payload must be bytes")
    if not (_HEADER.size <= len(payload) <= _HEADER.size + _MAX_COMPRESSED):
        raise ValueError("payload length exceeds codec limits")
    (magic, version, mode, tile_edge, stored_width, stored_height,
     stored_length, body_length, compressed_length, base_hash,
     target_hash) = _HEADER.unpack_from(payload)
    if magic != _MAGIC or version != _VERSION or tile_edge != _TILE:
        raise ValueError("unsupported delta header")
    if (stored_width, stored_height, stored_length) != (width, height, length):
        raise ValueError("delta image dimensions or RGBA length mismatch")
    if mode not in (_FULL, _TILED, _SAME, _PLANAR):
        raise ValueError("unsupported delta mode")
    if compressed_length != len(payload) - _HEADER.size:
        raise ValueError("compressed length mismatch or trailing bytes")
    if _digest(base_rgba) != base_hash:
        raise ValueError("base SHA-256 mismatch")
    if mode == _SAME:
        if body_length or compressed_length or target_hash != base_hash:
            raise ValueError("invalid identical-image delta")
        return base_rgba

    columns = (width + _TILE - 1) // _TILE
    tile_count = columns * ((height + _TILE - 1) // _TILE)
    if mode == _FULL and body_length != length:
        raise ValueError("full XOR length mismatch")
    if mode == _TILED and not (4 < body_length <= length + 4 * tile_count + 4):
        raise ValueError("tiled XOR length exceeds image bounds")
    masks = (width * height + 7) // 8
    if mode == _PLANAR and (not masks < body_length <= masks + length or (body_length - masks) % 4):
        raise ValueError("invalid planar length")
    if body_length > _MAX_BODY or not compressed_length:
        raise ValueError("invalid compressed body length")
    compressed = payload[_HEADER.size:]
    if restore is not None:
        result = restore(base_rgba, width, height, compressed, mode, body_length)
        if result is not None:
            if len(result) != length or _digest(result) != target_hash:
                raise ValueError("target SHA-256 mismatch")
            return bytes(result)
    raw = _inflate(compressed, body_length)
    base = np.frombuffer(base_rgba, dtype=np.uint8)
    if mode == _FULL:
        result = np.bitwise_xor(base, np.frombuffer(raw, dtype=np.uint8)).tobytes()
    elif mode == _PLANAR:
        bits = np.unpackbits(np.frombuffer(raw, np.uint8, count=masks), bitorder="little")
        count = (body_length - masks) // 4
        if bits[width * height:].any() or np.count_nonzero(bits) != count:
            raise ValueError("invalid planar mask")
        image = base.copy().reshape(-1, 4)
        image[bits[:width * height].view(bool)] = np.frombuffer(raw, np.uint8, offset=masks).reshape(4, count).T
        result = image.tobytes()
    else:
        count = _U32.unpack_from(raw)[0]
        if not (1 <= count <= tile_count):
            raise ValueError("invalid changed-tile count")
        image = base.copy().reshape(height, width, 4)
        offset, previous = 4, -1
        for _ in range(count):
            if offset + 4 > len(raw):
                raise ValueError("truncated tile index")
            index = _U32.unpack_from(raw, offset)[0]
            offset += 4
            if not (previous < index < tile_count):
                raise ValueError("duplicate, unordered or out-of-range tile")
            previous = index
            y, x = divmod(index, columns)
            y, x = y * _TILE, x * _TILE
            tile = image[y:y + _TILE, x:x + _TILE]
            end = offset + tile.size
            if end > len(raw):
                raise ValueError("truncated tile XOR bytes")
            delta = np.frombuffer(raw, dtype=np.uint8, count=tile.size,
                                  offset=offset).reshape(tile.shape)
            if not np.any(delta):
                raise ValueError("unchanged tile in changed-tile stream")
            np.bitwise_xor(tile, delta, out=tile)
            offset = end
        if offset != len(raw):
            raise ValueError("trailing tile data")
        result = image.tobytes()
    if _digest(result) != target_hash:
        raise ValueError("target SHA-256 mismatch")
    return result
