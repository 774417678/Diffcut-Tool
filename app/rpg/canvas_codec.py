"""MV 1.6 PNG atlas. All rectangles overwrite every RGBA byte including alpha=0."""
import hashlib
import io
import json
from PIL import Image
import numpy as np
import codec


def _bounds(mask):
    y = np.flatnonzero(mask.any(axis=1))
    x = np.flatnonzero(mask.any(axis=0))
    return (int(x[0]),int(y[0]),int(x[-1]+1),int(y[-1]+1)) if x.size else None


def _rectangles(mask, box):
    # Coalesce consecutive occupied tile runs vertically, then trim their edges.
    h,w = mask.shape
    tiles = np.logical_or.reduceat(np.logical_or.reduceat(mask,np.arange(0,h,32),axis=0),
                                   np.arange(0,w,32),axis=1)
    spans,active = [],{}
    for y,line in enumerate(tiles):
        changes = np.flatnonzero(np.diff(np.r_[False,line,False])).tolist()
        following = {}
        for i in range(0,len(changes),2):
            left,right = changes[i:i+2]
            key = (left,right)
            if key in active:
                item = active[key]
                item[3] = min(h,(y+1)*32)
            else:
                item = [left*32,y*32,min(w,right*32),min(h,(y+1)*32)]
                spans.append(item)
                if len(spans)>256:return [box]
            following[key] = item
        active = following
    rects = []
    for x,y,x1,y1 in spans:
        a,b,c,d = _bounds(mask[y:y1,x:x1])
        rects.append((x+a,y+b,x+c,y+d))
    if sum((c-a)*(d-b) for a,b,c,d in rects) >= (box[2]-box[0])*(box[3]-box[1])*0.93:
        return [box]
    return rects


def _pack(rects, box):
    rects = sorted(rects,key=lambda p:(p[3]-p[1],p[2]-p[0]),reverse=True)
    area = sum((c-a)*(d-b) for a,b,c,d in rects)
    width = max(max(c-a for a,b,c,d in rects),int(area**0.5))
    u=v=band=right=0
    table=[]
    for a,b,c,d in rects:
        dx,dy=c-a,d-b
        if u+dx>width:
            v+=band
            u=band=0
        table.append([a,b,dx,dy,u,v])
        u+=dx
        right=max(right,u)
        band=max(band,dy)
    if right*(v+band)>min(1<<24,(box[2]-box[0])*(box[3]-box[1])*1.3) or v+band>8192:
        return _pack([box],box) if len(rects)>1 else (right,v+band,table)
    return right,v+band,table


def atlas(a,b,w,h,single=False):
    changed = (np.frombuffer(a,'<u4')!=np.frombuffer(b,'<u4')).reshape(h,w)
    box = _bounds(changed)
    if not box:return None
    aw,ah,rects = _pack([box] if single else _rectangles(changed,box),box)
    buf = np.zeros((ah,aw),'<u4')
    target = np.frombuffer(b,'<u4').reshape(h,w)
    for x,y,dx,dy,u,v in rects:
        buf[v:v+dy,u:u+dx]=target[y:y+dy,x:x+dx]
    return Image.fromarray(buf.view('u1').reshape(ah,aw,4)),rects


def digest(data):
    return hashlib.sha256(data).hexdigest()


def signature(payload,rects):
    h = hashlib.sha256(json.dumps(rects,separators=(',',':')).encode('ascii'))
    h.update(payload)
    return h.hexdigest()


def png(image):
    f=io.BytesIO()
    image.save(f,format='PNG',compress_level=3)
    return f.getvalue()


def restore(a,data,w,h,m):
    if len(a)!=codec._size(w,h) or digest(a)!=m['baseRaw']:raise ValueError('Atlas base mismatch')
    rects=m['rects']
    if not isinstance(rects,list) or not 1<=len(rects)<=256:raise ValueError('Invalid atlas count')
    if signature(data,rects)!=m['signature']:raise ValueError('Atlas data mismatch')
    with Image.open(io.BytesIO(data)) as im:
        expected='WEBP' if m.get('format','png').startswith('webp') else 'PNG'
        if im.format!=expected or im.is_animated:raise ValueError('Invalid atlas image')
        codec._size(*im.size)
        if list(im.size)!=m['size']:raise ValueError('Invalid atlas dimensions')
        return compose(a,im.convert('RGBA'),w,h,rects,m['target'])


def compose(a,im,w,h,rects,target=None):
    src=np.frombuffer(im.tobytes(),'<u4').reshape(im.height,im.width)
    dest=np.frombuffer(a,'<u4').reshape(h,w).copy()
    remaining=w*h
    for row in rects:
        if not isinstance(row,list) or len(row)!=6 or any(type(v)!=int or v<0 for v in row):
            raise ValueError('Invalid atlas rectangle')
        x,y,dx,dy,u,v=row
        remaining-=dx*dy
        if not dx or not dy or x+dx>w or y+dy>h or v+dy>src.shape[0] or u+dx>src.shape[1] or remaining<0:
            raise ValueError('Atlas out of bounds')
        dest[y:y+dy,x:x+dx]=src[v:v+dy,u:u+dx]
    raw=dest.tobytes()
    if target is not None and digest(raw)!=target:raise ValueError('Atlas target mismatch')
    return raw



def color_chunks(data):
    pos=8
    chunks=[]
    while pos+12<=len(data):
        end=pos+12+int.from_bytes(data[pos:pos+4],'big')
        kind=data[pos+4:pos+8]
        if kind==b'IDAT':break
        if kind in (b'iCCP',b'gAMA',b'cHRM',b'sRGB',b'cICP'):
            chunks.append(data[pos:end])
        pos=end
    return b''.join(chunks)


_FLAG='--disable-accelerated-2d-canvas'
_FIELD=('"chromium-args":"'+_FLAG+'",').encode('ascii')


def configure(root,index):
    """On the staged MV copy only. Preserve unrelated JSON bytes for export."""
    import re
    import translation
    p=root/'package.json'
    before=translation.read(p,4<<20)
    obj=json.loads(before.decode('utf-8-sig'))
    args=obj.get('chromium-args','')
    if not isinstance(args,str):raise ValueError('无效的 NW.js 配置')
    if _FLAG in args.split():return
    add='chromium-args' not in obj
    if add:
        pos=before.index(b'{')+1
        field=_FIELD if obj else _FIELD[:-1]
    else:
        match=re.search(rb'"chromium-args"\s*:\s*"',before)
        if not match:raise ValueError('不支持的 NW.js 参数格式')
        pos=match.end()
        field=(_FLAG+' ').encode('ascii')
    after=before[:pos]+field+before[pos:]
    obj['chromium-args']=_FLAG if add else _FLAG+' '+args
    if json.loads(after.decode('utf-8-sig'))!=obj:raise ValueError('NW.js 参数校验失败')
    index['canvasPackage']=dict(before=digest(before),after=digest(after),offset=pos,added=add,empty=add and field==_FIELD[:-1])
    p.write_bytes(after)


def rollback(root,index):
    import translation
    p=root/'package.json'
    data=translation.read(p,(4<<20)+128)
    info=index['canvasPackage']
    pos=info['offset']
    field=(_FIELD[:-1] if info.get('empty') else _FIELD) if info['added'] else (_FLAG+' ').encode('ascii')
    if type(pos)!=int or pos<0 or digest(data)!=info['after'] or not data.startswith(field,pos):
        raise ValueError('副本的 package.json 已修改，无法安全撤销 Canvas 参数')
    original=data[:pos]+data[pos+len(field):]
    if digest(original)!=info['before']:raise ValueError('原始配置校验失败')
    p.write_bytes(original)
