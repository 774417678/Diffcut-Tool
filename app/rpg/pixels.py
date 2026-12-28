from collections import defaultdict
import ctypes
import os
from pathlib import Path
import numpy as np, zlib, codec

def _load_native():
    if os.name != 'nt' or os.environ.get('DCTOOL_NATIVE_DIFF') == '0':
        return None
    try:
        return ctypes.CDLL(str(Path(__file__).with_name('diff-native.dll').resolve()))
    except (OSError, AttributeError):
        return None

_dll = _load_native()
native_diff = getattr(_dll,'diff_body_v1',None)
native_restore = getattr(_dll,'restore_v1',None) if os.getenv('DCTOOL_RESTORE')!='0' else None
if native_restore:
    native_restore.argtypes = [ctypes.c_char_p,ctypes.c_int,ctypes.c_int,ctypes.c_char_p,
                               ctypes.c_int,ctypes.c_int,ctypes.c_int,ctypes.c_void_p,ctypes.c_int]
native_features = getattr(_dll,'features_v1',None) if os.getenv('DCTOOL_FEATURES')!='0' else None
native_decode = getattr(_dll,'decode_rgba_v1',None) if os.getenv('DCTOOL_DECODE')!='0' else None
native_compress = getattr(_dll,'compress_body_v1',None) if os.getenv('DCTOOL_COMPRESS')!='0' else None
if native_diff:
    native_diff.argtypes = [ctypes.c_char_p, ctypes.c_void_p, ctypes.c_int, ctypes.c_int,
                            ctypes.c_void_p, ctypes.c_int]
native_planar=getattr(_dll,'planar_body_v1',None)
native_tiled=getattr(_dll,'tiled_body_v1',None)
if native_diff:
    for fn in (native_planar,native_tiled):
        if fn:fn.argtypes=native_diff.argtypes
if native_features:
    native_features.argtypes = [ctypes.c_void_p,ctypes.c_int,ctypes.c_int,ctypes.POINTER(ctypes.c_uint64),
                                ctypes.c_void_p,ctypes.c_int]
if native_decode:
    native_decode.argtypes = [ctypes.c_char_p, ctypes.c_int, ctypes.c_int, ctypes.c_int,
                              ctypes.c_void_p, ctypes.c_int]
native_analyze = getattr(_dll,'decode_features_v1',None) if native_decode and native_features else None
if native_analyze:
    native_analyze.argtypes = native_decode.argtypes + native_features.argtypes[3:]
if native_compress:
    native_compress.argtypes = [ctypes.c_void_p, ctypes.c_int, ctypes.c_int, ctypes.c_void_p, ctypes.c_int]

def _pointer(raw):
    if isinstance(raw,bytes):return raw
    return ctypes.byref(ctypes.c_ubyte.from_buffer(raw))

def restore(base,w,h,compressed,mode,length):
    size=codec._size(w,h)
    if not native_restore or len(base)!=size:return None
    raw=bytearray(size)
    if native_restore(base,w,h,compressed,len(compressed),mode,length,_pointer(raw),size):
        return raw

def _sample_buffer(w,h):
    dx,dy=max(1,w//48),max(1,h//48)
    return np.empty(((h+dy-1)//dy,(w+dx-1)//dx),dtype='<u4')

def features(raw,w,h):
    if not native_features or len(raw)!=codec._size(w,h):return None
    sample=_sample_buffer(w,h)
    dh=ctypes.c_uint64()
    if native_features(_pointer(raw),w,h,ctypes.byref(dh),sample.ctypes.data,sample.nbytes):
        return dh.value,sample

def analyze_png(buf,w,h,analyze):
    if not native_decode or len(buf)>80<<20 or buf[24:29] not in (b'\x08\x06\0\0\0',b'\x08\x03\0\0\0'):
        return None,None
    out=bytearray(codec._size(w,h))
    args=(buf,len(buf),w,h,_pointer(out),len(out))
    if analyze and native_analyze:
        sample=_sample_buffer(w,h)
        dh=ctypes.c_uint64()
        status=native_analyze(*args,ctypes.byref(dh),sample.ctypes.data,sample.nbytes)
        if status==2:return out,(dh.value,sample)
    else:
        status=native_decode(*args)
    return (out,None) if status==1 else (None,None)

def decode_png(buf,w,h):
    return analyze_png(buf,w,h,False)[0]

def _compress(body,level):
    if native_compress and isinstance(body,np.ndarray):
        out=np.empty(body.nbytes+body.nbytes//64+1024,dtype=np.uint8)
        used=native_compress(body.ctypes.data,body.nbytes,level,out.ctypes.data,len(out))
        if 0<used<=len(out):return out[:used].tobytes()
    return zlib.compress(body,level)

class CandidateIndex:
    """Multi-index hashing. r+1 disjoint bands guarantee recall at radius r."""
    def __init__(self, radius):
        self.radius = radius
        self.bands = []
        offset = 0
        for n in range(radius + 1):
            width = 64 // (radius + 1) + (n < 64 % (radius + 1))
            self.bands.append((offset, (1 << width) - 1))
            offset += width
        self.buckets = defaultdict(list)
        self.hashes = {}

    def keys(self, record):
        for band, (shift, mask) in enumerate(self.bands):
            yield record['width'], record['height'], band, (record['dhash'] >> shift) & mask

    def query(self, record, limit):
        candidates = set()
        for key in self.keys(record):
            candidates.update(self.buckets[key])
        ranked = sorted(((self.hashes[i] ^ record['dhash']).bit_count(), i) for i in candidates)
        return [i for distance, i in ranked[:limit] if distance <= self.radius]

    def add(self, index, record):
        self.hashes[index] = record['dhash']
        for key in self.keys(record):
            self.buckets[key].append(index)


def encode(a,b,w,h,level=3,*,max_size=None,base_digest=None,strategy=0):
    if type(strategy) is not int or strategy not in (0,1,2):
        raise ValueError("Invalid delta strategy")
    size=codec._size(w,h)
    if len(a)!=size or len(b)!=size:raise ValueError('Incorrect pixel length')
    if max_size is not None and max_size<codec._HEADER.size:return None
    if a==b:
        digest=base_digest or codec._digest(a)
        return codec._HEADER.pack(codec._MAGIC,1,codec._SAME,32,w,h,size,0,0,digest,digest)
    budget = None if max_size is None else max_size-codec._HEADER.size
    best = None
    # 0: legacy, 1: planar first with legacy fallback, 2: compare all three streams.
    for mode,body in _bodies(a,b,w,h,strategy):
        data=_compress(body,level)
        if (budget is None or len(data)<=budget) and (best is None or len(data)<len(best[2])):
            best=(mode,memoryview(body).nbytes,data)
            if strategy!=2:break
        del body,data
    if best is None:return None
    mode,length,data=best
    return codec._HEADER.pack(codec._MAGIC,1,mode,32,w,h,size,length,len(data),base_digest or codec._digest(a),codec._digest(b))+data


def _bodies(a,b,w,h,strategy):
    size=w*h*4
    tiles=((w+31)//32)*((h+31)//32)
    native = native_diff and isinstance(a,bytes) and isinstance(b,(bytes,bytearray))
    if strategy:
        if native and native_planar:
            buf=np.empty(size+(w*h+7)//8,np.uint8)
            n=native_planar(a,_pointer(b),w,h,buf.ctypes.data,len(buf))
            if not (w*h+7)//8<n<=len(buf):raise ValueError('Invalid planar length')
            yield codec._PLANAR,buf[:n]
            del buf
        else:
            mask=np.frombuffer(a,'<u4')!=np.frombuffer(b,'<u4')
            colors=np.frombuffer(b,np.uint8).reshape(-1,4)[mask]
            yield codec._PLANAR,np.concatenate((np.packbits(mask,bitorder='little'),colors.T.ravel()))
            del mask,colors
    fn=native_tiled if strategy==2 else native_diff
    if native and fn:
        buf=np.empty(size+4*(tiles+1),np.uint8)
        n=fn(a,_pointer(b),w,h,buf.ctypes.data,len(buf))
        if not 0<=n<=len(buf):raise ValueError('Invalid native delta length')
        yield int(n>0),buf[:n or size]
        del buf
    else:
        yield _numpy_body(a,b,w,h,force_tiles=strategy==2)
    if strategy==2:
        yield codec._FULL,np.frombuffer(a,'<u4')^np.frombuffer(b,'<u4')


def _numpy_body(a,b,w,h,force_tiles=False):
    x=np.bitwise_xor(np.frombuffer(a,'<u4'),np.frombuffer(b,'<u4')).reshape(h,w)
    # Collapse 32x32 tiles in C, including partial edge tiles.
    tiles=np.bitwise_or.reduceat(np.bitwise_or.reduceat(x,np.arange(0,w,32),axis=1),np.arange(0,h,32),axis=0)
    changed=np.flatnonzero(tiles)
    if force_tiles or len(changed)*3 < tiles.size:
        parts=[codec._U32.pack(len(changed))]
        for idx in changed.tolist():
            y,col=divmod(idx,tiles.shape[1]); y*=32;col*=32
            parts.extend((codec._U32.pack(idx),x[y:y+32,col:col+32].tobytes()))
        return 1,b''.join(parts)
    return 0,x


