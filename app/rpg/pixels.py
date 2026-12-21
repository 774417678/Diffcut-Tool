from collections import defaultdict
import numpy as np, zlib, codec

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


def encode(a,b,w,h,level=3):
    size=codec._size(w,h)
    if len(a)!=size or len(b)!=size:raise ValueError('Incorrect pixel length')
    if a==b:return codec.encode(a,b,w,h)
    x=np.bitwise_xor(np.frombuffer(a,'<u4'),np.frombuffer(b,'<u4')).reshape(h,w)
    # Collapse 32x32 tiles in C, including partial edge tiles.
    tiles=np.bitwise_or.reduceat(np.bitwise_or.reduceat(x,np.arange(0,w,32),axis=1),np.arange(0,h,32),axis=0)
    changed=np.flatnonzero(tiles)
    if len(changed)*3 < tiles.size:
        parts=[codec._U32.pack(len(changed))]
        for idx in changed.tolist():
            y,col=divmod(idx,tiles.shape[1]); y*=32;col*=32
            parts.extend((codec._U32.pack(idx),x[y:y+32,col:col+32].tobytes()))
        body=b''.join(parts);mode=1;length=len(body)
    else:
        body=x;mode=0;length=size
    data=zlib.compress(body,level)
    return codec._HEADER.pack(codec._MAGIC,1,mode,32,w,h,size,length,len(data),codec._digest(a),codec._digest(b))+data


