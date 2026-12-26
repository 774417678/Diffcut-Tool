package io.diffcut.mobile;

import android.graphics.*;
import java.io.*;
import java.nio.*;
import java.util.*;
import java.util.zip.CRC32;

/** A conservative subset of PNG. Reject unknown metadata instead of losing it. */
final class CutImage {
    final int w,h;
    final byte[] pixels,prefix,color;
    private static final byte[] PNG=ByteBuffer.allocate(16).putLong(0x89504e470d0a1a0aL).putLong(0x0000000d49484452L).array();
    private CutImage(int w,int h,byte[] pixels,byte[] prefix,byte[] color) {
        this.w=w;this.h=h;this.pixels=pixels;this.prefix=prefix;this.color=color;
    }
    private DeltaCodec.Base reference;
    synchronized DeltaCodec.Base reference() {
        if(reference==null)reference=new DeltaCodec.Base(pixels);
        return reference;
    }
    static String hex(byte[] bytes) {
        String digits="0123456789abcdef";StringBuilder s=new StringBuilder();
        for(byte b:bytes)s.append(digits.charAt((b&255)>>4)).append(digits.charAt(b&15));
        return s.toString();
    }
    private static Bitmap bitmap(byte[] bytes,int off,int length,int w,int h) {
        BitmapFactory.Options o=new BitmapFactory.Options();o.inPremultiplied=false;o.inScaled=false;
        o.inPreferredConfig=Bitmap.Config.ARGB_8888;
        Bitmap b=BitmapFactory.decodeByteArray(bytes,off,length,o);
        if(b!=null && (b.getWidth()!=w || b.getHeight()!=h || b.getConfig()!=Bitmap.Config.ARGB_8888 || b.getRowBytes()!=4*w)) {
            b.recycle();return null;
        }
        return b;
    }
    // Only size the allocation here. parse() still validates the header, chunks and CRC.
    static int pixelBytes(byte[] head,int limit) {
        ByteBuffer buf=ByteBuffer.wrap(head);
        int off=buf.getLong(0)==0x5250474d56000000L && buf.getLong(8)==0x0003010000000000L?16:0;
        int w=buf.getInt(off+16),h=buf.getInt(off+20);
        if(w<=0||h<=0||w>16383||h>16383||4L*w*h>limit||head[off+24]!=8)return 0;
        return w*h*4;
    }
    static CutImage parse(byte[] bytes,byte[] key,int max) {
        if(bytes.length<49)return null;
        ByteBuffer buf=ByteBuffer.wrap(bytes);int off=0;
        byte[] prefix=new byte[0];
        if(buf.getLong(0)==0x5250474d56000000L && buf.getLong(8)==0x0003010000000000L) {
            if(key==null || bytes.length<65)return null;
            off=16;prefix=Arrays.copyOf(bytes,32);
            for(int i=0;i<16;i++) bytes[off+i]^=key[i];
        }
        for(int i=0;i<16;i++)if(bytes[off+i]!=PNG[i])return null;
        int w=buf.getInt(off+16),h=buf.getInt(off+20),type=bytes[off+25];
        if(w<=0||h<=0||w>16383||h>16383||4L*w*h>max||bytes[off+24]!=8)return null;
        ByteArrayOutputStream color=new ByteArrayOutputStream();
        int write=off+8;boolean done=false;
        CRC32 crc=new CRC32();
        for(int pos=write;pos<=bytes.length-12;) {
            int len=buf.getInt(pos),tag=buf.getInt(pos+4);
            if(len<0 || len>bytes.length-pos-12)return null;
            crc.reset();crc.update(bytes,pos+4,len+4);
            if((int)crc.getValue()!=buf.getInt(pos+len+8))return null;
            switch(tag) {
                case 0x69434350:case 0x67414d41:case 0x73524742:case 0x6348524d:
                    if(color.size()+len+12>96000)return null;
                    color.write(bytes,pos,len+12);break;
                case 0x74524e53: if(type!=3)return null;
                case 0x49484452:case 0x504c5445:case 0x49444154:case 0x49454e44:
                    System.arraycopy(bytes,pos,bytes,write,len+12);write+=len+12;break;
                case 0x74455874:case 0x69545874:case 0x7a545874: // plain, international and compressed text
                case 0x74494d45:case 0x70485973:break; // timestamp / physical resolution
                default:return null;
            }
            pos+=len+12;
            if(tag==0x49454e44) {done=pos==bytes.length;break;}
        }
        if(!done)return null;
        Bitmap image=bitmap(bytes,off,write-off,w,h);if(image==null)return null;
        try {
            byte[] rgba=new byte[w*h*4];image.copyPixelsToBuffer(ByteBuffer.wrap(rgba));
            return new CutImage(w,h,rgba,prefix,color.toByteArray());
        } finally {image.recycle();}
    }
    private static native byte[] encodeExact(byte[] pixels,int w,int h,int limit,int level);
    private static final class Native {
        static {System.loadLibrary("cutwebp");}
        static byte[] encode(CutImage image,int limit,int level) {
            return encodeExact(image.pixels,image.w,image.h,limit,level);
        }
    }
    byte[] webp(byte[] key,int original,int level) {
        byte[] icc=WebpColor.fromPng(color);if(icc==null)return null;
        int extra=prefix.length==0?0:16;
        byte[] result=Native.encode(this,original-extra,level);
        if(result==null || result.length<16)return null;
        Bitmap check=bitmap(result,0,result.length,w,h);if(check==null)return null;
        try {
            byte[] decoded=new byte[pixels.length];check.copyPixelsToBuffer(ByteBuffer.wrap(decoded));
            if(!Arrays.equals(pixels,decoded))return null;
        } finally {check.recycle();}
        result=WebpColor.attach(result,icc,w,h);
        if(result==null || result.length+extra>=original)return null;
        if(extra==0)return result;
        for(int i=0;i<16;i++) result[i]^=key[i];
        return ByteBuffer.allocate(result.length+16).put(prefix,0,16).put(result).array();
    }
}
