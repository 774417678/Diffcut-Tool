package io.diffcut.mobile;

import java.io.*;
import java.nio.ByteBuffer;
import java.nio.channels.FileChannel;
import java.util.*;
import javax.crypto.Cipher;
import javax.crypto.Mac;
import javax.crypto.spec.GCMParameterSpec;
import javax.crypto.spec.SecretKeySpec;
import org.json.JSONArray;
import org.json.JSONObject;

/** Reads and decrypts a DCP v1 pack. Format verified against DCP_AssetProtection. */
final class DcpPack implements Closeable {
    private static final byte[] MAGIC="DCPPK001".getBytes(java.nio.charset.StandardCharsets.US_ASCII);
    private static final long MAX_ENTRY_SIZE=128L*1024*1024;
    static final class Entry { final long offset,size; Entry(long offset,long size){this.offset=offset;this.size=size;} }

    private final FileChannel channel;
    private final byte[] key;
    private final Map<String,Entry> index=new HashMap<>();

    DcpPack(FileChannel channel,byte[] key) throws IOException {
        this.key=key;
        this.channel=channel;
        try {
            long packSize=channel.size();
            if(packSize<48) throw new IOException("DCP 文件过短");
            byte[] header=readAt(0,48);
            if(!Arrays.equals(Arrays.copyOf(header,8),MAGIC)) throw new IOException("不是 DCPPK001 资源包");
            byte[] headerIv=Arrays.copyOfRange(header,8,20);
            byte[] headerTag=Arrays.copyOfRange(header,20,36);
            long offset=big(header,36,8), length=big(header,44,4);
            if(offset<48 || length<=0 || length>64L*1024*1024 || offset>packSize || length>packSize-offset)
                throw new IOException("DCP 索引长度无效");
            if(length>Integer.MAX_VALUE) throw new IOException("DCP 索引过大");
            byte[] encrypted=readAt(offset,(int)length);
            byte[] plain=decrypt(headerIv,headerTag,encrypted);

            JSONObject root=new JSONObject(new String(plain,java.nio.charset.StandardCharsets.UTF_8));
            Iterator<String> keys=root.keys();
            while(keys.hasNext()) {
                String name=keys.next();
                JSONArray row=root.optJSONArray(name);
                if(row==null || row.length()!=2) continue;
                long o=row.optLong(0,-1), s=row.optLong(1,-1);
                if(o>=48 && s>=28 && s<=MAX_ENTRY_SIZE && o<=packSize && s<=packSize-o)
                    index.put(name,new Entry(o,s));
            }
        } catch(IOException e) { throw e; }
          catch(Exception e) { throw new IOException("无法读取 DCP 资源包："+e.getMessage(),e); }
    }


    boolean contains(String path) { return index.containsKey(entryKey(path)); }
    Entry entry(String path) { return index.get(entryKey(path)); }

    byte[] read(String path) throws IOException {
        Entry e=entry(path);
        if(e==null) throw new FileNotFoundException(path);
        try {
            byte[] iv=readAt(e.offset,12), tag=readAt(e.offset+12,16);
            if(e.size<28 || e.size>MAX_ENTRY_SIZE || e.offset>channel.size() || e.size>channel.size()-e.offset)
                throw new IOException("DCP 资源长度无效");
            byte[] cipher=readAt(e.offset+28,(int)(e.size-28));
            return decryptWith(key,iv,tag,cipher,keyFor(path));
        } catch(Exception ex) { throw new IOException("DCP 文件校验失败："+path,ex); }
    }

    private byte[] keyFor(String path) {
        try {
            Mac mac=Mac.getInstance("HmacSHA256");
            mac.init(new SecretKeySpec(key,"HmacSHA256"));
            return mac.doFinal(path.toLowerCase(Locale.ROOT).getBytes(java.nio.charset.StandardCharsets.UTF_8));
        } catch(Exception e) { throw new IllegalStateException(e); }
    }
    private String entryKey(String path) {
        try {
            byte[] digest=keyFor(path);
            char[] out=new char[digest.length*2];
            final char[] digits="0123456789abcdef".toCharArray();
            for(int i=0;i<digest.length;i++) { int b=digest[i]&255; out[i*2]=digits[b>>>4]; out[i*2+1]=digits[b&15]; }
            return new String(out);
        } catch(IllegalStateException e) { throw e; }
    }

    private byte[] decrypt(byte[] iv,byte[] tag,byte[] cipher) throws Exception {
        return decryptWith(key,iv,tag,cipher,MAGIC);
    }
    private static byte[] decryptWith(byte[] key,byte[] iv,byte[] tag,byte[] cipher,byte[] aad) throws Exception {
        Cipher c=Cipher.getInstance("AES/GCM/NoPadding");
        c.init(Cipher.DECRYPT_MODE,new SecretKeySpec(key,"AES"),new GCMParameterSpec(128,iv));
        c.updateAAD(aad);
        byte[] payload=new byte[cipher.length+tag.length];
        System.arraycopy(cipher,0,payload,0,cipher.length);
        System.arraycopy(tag,0,payload,cipher.length,tag.length);
        return c.doFinal(payload);
    }

    private static long big(byte[] b,int off,int len) {
        long v=0; for(int i=0;i<len;i++) v=(v<<8)|(b[off+i]&255L); return v;
    }
    private byte[] readAt(long position,int length) throws IOException {
        if(position<0 || length<0 || length>128*1024*1024) throw new IOException("DCP 偏移无效");
        ByteBuffer buf=ByteBuffer.allocate(length);
        long pos=position;
        while(buf.hasRemaining()) {
            int n=channel.read(buf,pos);
            if(n<=0) throw new IOException("DCP 文件不完整");
            pos+=n;
        }
        return buf.array();
    }
    @Override public void close() {
        try { channel.close(); } catch(Exception ignored) { }
    }
}
