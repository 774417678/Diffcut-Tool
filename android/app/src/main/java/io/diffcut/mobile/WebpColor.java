package io.diffcut.mobile;

import java.nio.*;
import java.util.*;
import java.util.zip.*;

/** Keep the original RGB ICC bytes, not a conversion to the display profile. */
final class WebpColor {
    private static final int MAX=512*1024;
    private static byte[] profile(byte[] data,int start,int end) {
        int p=start;
        while(p<end && data[p]!=0)p++;
        if(p==start || p-start>79 || p+2>=end || data[p+1]!=0)return null;
        Inflater z=new Inflater();
        try {
            z.setInput(data,p+2,end-p-2);
            byte[] size=new byte[4];if(z.inflate(size)!=4)return null;
            int length=ByteBuffer.wrap(size).getInt();
            if(length<132 || length>MAX)return null;
            byte[] icc=Arrays.copyOf(size,length+1);int n=4;
            while(n<icc.length && !z.finished()) {
                int k=z.inflate(icc,n,icc.length-n);if(k==0)break;n+=k;
            }
            ByteBuffer buf=ByteBuffer.wrap(icc);
            if(n!=length || !z.finished() || z.getRemaining()!=0 || buf.getInt(36)!=0x61637370 || buf.getInt(16)!=0x52474220)return null;
            return Arrays.copyOf(icc,length);
        } catch(DataFormatException bad) {return null;} finally {z.end();}
    }
    static byte[] fromPng(byte[] color) {
        ByteBuffer b=ByteBuffer.wrap(color);boolean srgb=false,custom=false;byte[] icc=null;
        while(b.hasRemaining()) {
            if(b.remaining()<12)return null;
            int n=b.getInt(),tag=b.getInt(),p=b.position();
            if(n<0 || n>b.remaining()-4)return null;
            switch(tag) {
                case 0x69434350:
                    if(icc!=null || (icc=profile(color,p,p+n))==null)return null;
                    break;
                case 0x73524742:if(n!=1 || (color[p]&255)>3)return null;srgb=true;break;
                case 0x67414d41:if(n!=4 || b.getInt(p)!=45455)custom=true;break;
                case 0x6348524d:custom=true;break;
                default:return null;
            }
            b.position(p+n+4);
        }
        if(icc!=null)return srgb?null:icc;
        return custom&&!srgb?null:new byte[0];
    }
    private static void u24(ByteBuffer b,int n) {b.put((byte)n).put((byte)(n>>8)).put((byte)(n>>16));}
    // encodeExact produces one VP8L chunk. Use an extended RIFF only for ICC.
    static byte[] attach(byte[] data,byte[] icc,int w,int h) {
        if(icc.length==0)return data;
        if(data.length<25)return null;
        ByteBuffer d=ByteBuffer.wrap(data).order(ByteOrder.LITTLE_ENDIAN);
        if(d.getInt(0)!=0x46464952 || d.getInt(4)!=data.length-8 || d.getInt(8)!=0x50424557 ||
           d.getInt(12)!=0x4c385056 || data[20]!=0x2f)return null;
        int padded=icc.length+(icc.length&1);
        ByteBuffer out=ByteBuffer.allocate(data.length+26+padded).order(ByteOrder.LITTLE_ENDIAN);
        out.putInt(0x46464952).putInt(out.capacity()-8).putInt(0x50424557);
        out.putInt(0x58385056).putInt(10).putInt(0x20|((data[24]&0x10)!=0?0x10:0));
        u24(out,w-1);u24(out,h-1);
        out.putInt(0x50434349).putInt(icc.length).put(icc);
        if(padded!=icc.length)out.put((byte)0);
        return out.put(data,12,data.length-12).array();
    }
}
