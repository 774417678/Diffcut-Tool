package io.diffcut.mobile;

import java.io.*;
import java.nio.*;
import java.security.*;
import java.util.*;
import java.util.zip.*;

/** Decoder for the portable Diffcut RGBA payload. No WebView or Android dependencies. */
final class DeltaCodec {
    static final boolean NATIVE=loadNative();
    private static boolean loadNative() {
        try { System.loadLibrary("diffcutpng"); return nativeVersion()==1; }
        catch(LinkageError | SecurityException ignored) { return false; }
    }
    private static native int nativeVersion();
    static native long luma(byte[] pixels,int w,int h);
    static native byte[] difference(byte[] base,byte[] target,int w,int h,int[] mode);
    private static native boolean applyXor(byte[] out,byte[] raw,int w,int h,int mode,int size);
    static final int MAX=16*1024*1024; // Mobile working set: at most 4 MP per frame.
    static void check(boolean ok,String reason) throws IOException {
        if(!ok) throw new IOException("CGT: "+reason);
    }
    static int size(int w,int h) throws IOException {
        check(w>0 && h>0 && w<=65536 && h<=65536 && 4L*w*h<=MAX,"dimensions");
        return w*h*4;
    }
    static byte[] hash(byte[] b) {
        try { return MessageDigest.getInstance("SHA-256").digest(b); }
        catch(NoSuchAlgorithmException impossible) { throw new AssertionError(impossible); }
    }
    private static byte[] inflate(byte[] payload,int length) throws IOException {
        Inflater z=new Inflater();
        try {
            z.setInput(payload,108,payload.length-108);
            byte[] raw=new byte[length+1]; int pos=0;
            while(pos<raw.length && !z.finished()) {
                int n=z.inflate(raw,pos,raw.length-pos);
                if(n==0) break;
                pos+=n;
            }
            check(pos==length && z.finished() && z.getRemaining()==0,"zlib length");
            return raw;
        } catch(DataFormatException e) { throw new IOException("CGT: zlib",e); }
        finally { z.end(); }
    }
    static final class Base {
        final byte[] rgba, digest;
        // Takes ownership; reconstructors must never mutate these pixels.
        Base(byte[] rgba) { this.rgba=rgba; digest=hash(rgba); }
        int size() { return rgba.length+digest.length; }
    }
    static byte[] decode(byte[] base,byte[] payload,int w,int h) throws IOException {
        return decode(new Base(base),payload,w,h);
    }
    static byte[] decode(Base base,byte[] payload,int w,int h) throws IOException {
        int length=size(w,h), cols=(w+31)/32, tiles=cols*((h+31)/32);
        check(base.rgba.length==length && payload.length>=108 && payload.length<=MAX+1310832,"length");
        ByteBuffer p=ByteBuffer.wrap(payload).order(ByteOrder.LITTLE_ENDIAN);
        check(p.getLong()==0x41544c4544544743L && p.get()==1,"magic/version");
        int mode=p.get();
        check(p.getShort()==32 && p.getInt()==w && p.getInt()==h && p.getLong()==length,"geometry");
        long body=p.getLong(), packed=p.getLong();
        check(packed==payload.length-108,"packed length");
        byte[] before=new byte[32], after=new byte[32]; p.get(before); p.get(after);
        check(Arrays.equals(before,base.digest),"base SHA-256");
        if(mode==2) {
            check(body==0 && packed==0 && Arrays.equals(before,after),"duplicate");
            return base.rgba;
        }
        check(packed>0 && ((mode==0 && body==length) || (mode==1 && body>4 && body<=length+4*tiles+4)),"mode/body");
        byte[] raw=inflate(payload,(int)body), out=base.rgba.clone();
        if(NATIVE) {
            check(applyXor(out,raw,w,h,mode,(int)body),"invalid XOR body");
        } else if(mode==0) {
            for(int i=0;i<length;i++) out[i]^=raw[i];
        } else {
            ByteBuffer b=ByteBuffer.wrap(raw,0,(int)body).order(ByteOrder.LITTLE_ENDIAN);
            int n=b.getInt(), last=-1;
            check(n>0 && n<=tiles,"tile count");
            for(int i=0;i<n;i++) {
                check(b.remaining()>=4,"short index");
                int id=b.getInt(); check(id>last && id<tiles,"tile order"); last=id;
                int x=(id%cols)*32,y=(id/cols)*32, row=Math.min(32,w-x)*4, end=Math.min(h,y+32);
                check(b.remaining()>=row*(end-y),"short tile");
                int cursor=b.position(), change=0;
                for(;y<end;y++) {
                    int start=4*(y*w+x);
                    for(int j=0;j<row;j++) { byte v=raw[cursor++]; change|=v; out[start+j]^=v; }
                }
                check(change!=0,"empty tile"); b.position(cursor);
            }
            check(!b.hasRemaining(),"trailing tiles");
        }
        check(Arrays.equals(after,hash(out)),"target SHA-256");
        return out;
    }
    private static void chunk(ByteBuffer out,int tag,byte[] bytes) {
        CRC32 crc=new CRC32();
        out.putInt(bytes.length);
        int start=out.position(); out.putInt(tag).put(bytes);
        crc.update(out.array(),start,4+bytes.length); out.putInt((int)crc.getValue());
    }
    static byte[] packPng(byte[] packed,int w,int h,byte[] color,byte[] prefix) throws IOException {
        size(w,h); check(prefix.length==0 || prefix.length==32,"PNG prefix");
        ByteBuffer out=ByteBuffer.allocate(57+color.length+packed.length+(prefix.length==0?0:16));
        out.putLong(0x89504e470d0a1a0aL);
        chunk(out,0x49484452,ByteBuffer.allocate(13).putInt(w).putInt(h).put((byte)8).put((byte)6).array());
        out.put(color);
        chunk(out,0x49444154,packed); chunk(out,0x49454e44,new byte[0]);
        if(prefix.length!=0) { System.arraycopy(out.array(),16,out.array(),32,out.position()-16); System.arraycopy(prefix,0,out.array(),0,32); }
        return out.array();
    }
    static byte[] png(byte[] rgba,int w,int h,byte[] color,byte[] prefix) throws IOException {
        check(rgba.length==size(w,h) && (prefix.length==0 || prefix.length==32),"PNG size");
        ByteArrayOutputStream packed=new ByteArrayOutputStream(); Deflater z=new Deflater(1);
        try(DeflaterOutputStream stream=new DeflaterOutputStream(packed,z,32768)) {
            for(int i=0;i<h;i++) { stream.write(0); stream.write(rgba,i*w*4,w*4); }
        } finally { z.end(); }
        return packPng(packed.toByteArray(),w,h,color,prefix);
    }
}
