package io.diffcut.mobile;

import java.io.*;
import java.nio.*;
import java.util.*;
import java.util.zip.*;

/** CGT v2 writer: one reference, clipped row-major tiles, or a full XOR. */
final class CutEncoder {
    private static byte[] pack(byte[] bytes,int size,int level) throws IOException {
        ByteArrayOutputStream result=new ByteArrayOutputStream();
        Deflater z=new Deflater(level);
        try(DeflaterOutputStream stream=new DeflaterOutputStream(result,z,32768)) {
            stream.write(bytes,0,size);
        } finally { z.end(); }
        return result.toByteArray();
    }
    static byte[] encode(byte[] base,byte[] target,int w,int h,int level) throws IOException {
        return encode(new DeltaCodec.Base(base),target,w,h,level,Integer.MAX_VALUE);
    }
    static byte[] encode(DeltaCodec.Base ref,byte[] target,int w,int h,int level,int budget) throws IOException {
        byte[] base=ref.rgba;
        int len=DeltaCodec.size(w,h);
        DeltaCodec.check(base.length==len && target.length==len && (level==1||level==3||level==6||level==9),"encoder input");
        if(budget<108)return null;
        int mode=2,body=0;
        byte[] packed=new byte[0];
        if(DeltaCodec.NATIVE) {
            int[] kind=new int[1];
            // Match desktop: only use tiles below one third coverage, deflate once.
            byte[] diff=DeltaCodec.difference(base,target,w,h,kind);
            DeltaCodec.check(diff!=null,"native difference");
            mode=kind[0]; body=diff.length;
            if(mode!=2) {
                Deflater z=new Deflater(level);
                try {
                    int cap=Math.min(budget-108,body+(body>>8)+1024);
                    byte[] dest=new byte[cap];
                    z.setInput(diff);z.finish();
                    int n=0;
                    while(!z.finished() && n<cap) {
                        int produced=z.deflate(dest,n,cap-n);
                        if(produced==0)break;
                        n+=produced;
                    }
                    if(!z.finished())return null;
                    packed=Arrays.copyOf(dest,n);
                } finally { z.end(); }
            }
        } else if(!Arrays.equals(base,target)) {
            byte[] xor=new byte[len];
            for(int i=0;i<len;i++) xor[i]=(byte)(base[i]^target[i]);
            mode=0; body=len; packed=pack(xor,len,level);
            int cols=(w+31)/32, count=0, tiles=cols*((h+31)/32);
            ByteBuffer b=ByteBuffer.allocate(len+4+4*tiles).order(ByteOrder.LITTLE_ENDIAN);
            b.putInt(0);
            for(int id=0;id<tiles;id++) {
                int x=id%cols*32,y=id/cols*32,end=Math.min(h,y+32),row=Math.min(32,w-x)*4;
                boolean changed=false;
                for(int j=y;j<end && !changed;j++) {
                    int p=4*(j*w+x);
                    for(int i=p;i<p+row;i++) if(xor[i]!=0) { changed=true;break; }
                }
                if(!changed)continue;
                count++; b.putInt(id);
                for(int j=y;j<end;j++) b.put(xor,4*(j*w+x),row);
            }
            b.putInt(0,count);
            byte[] partial=pack(b.array(),b.position(),level);
            if(partial.length<packed.length) { mode=1; body=b.position(); packed=partial; }
        }
        if(packed.length>budget-108)return null;
        return ByteBuffer.allocate(108+packed.length).order(ByteOrder.LITTLE_ENDIAN)
                .putLong(0x41544c4544544743L).put((byte)1).put((byte)mode).putShort((short)32)
                .putInt(w).putInt(h).putLong(len).putLong(body).putLong(packed.length)
                .put(ref.digest).put(mode==2?ref.digest:DeltaCodec.hash(target)).put(packed).array();
    }
    // Area-averaged 9x8 luminance on neutral grey, only for candidate ranking.
    static long hash(byte[] pixels,int w,int h) {
        if(DeltaCodec.NATIVE)return DeltaCodec.luma(pixels,w,h);
        long bits=0;
        for(int y=0;y<8;y++) {
            int last=0;
            for(int x=0;x<9;x++) {
                int left=x*w/9,right=Math.max(left+1,(x+1)*w/9),top=y*h/8,bottom=Math.max(top+1,(y+1)*h/8);
                long sum=0;
                for(int j=top;j<bottom;j++) for(int i=left;i<right;i++) {
                    int p=4*(j*w+i),alpha=pixels[p+3]&255;
                    int luma=(77*(pixels[p]&255)+150*(pixels[p+1]&255)+29*(pixels[p+2]&255))>>8;
                    sum+=alpha*luma+(255-alpha)*127;
                }
                int value=(int)(sum/((right-left)*(bottom-top)*255L));
                if(x>0)bits=(bits<<1)|(value>last?1:0);
                last=value;
            }
        }
        return bits;
    }
}
