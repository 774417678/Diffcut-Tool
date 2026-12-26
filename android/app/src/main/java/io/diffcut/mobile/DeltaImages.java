package io.diffcut.mobile;

import android.graphics.*;
import android.util.LruCache;
import android.util.Log;
import java.io.*;
import java.nio.*;
import java.nio.charset.StandardCharsets;
import java.util.*;
import org.json.*;
import static io.diffcut.mobile.DeltaCodec.check;

/** Read through the game's read-only SAF tree. Preserve the original wire prefix for the engine. */
final class DeltaImages {
    private final GameTree tree;
    private final boolean nativePng=NativePng.available();
    private final java.util.concurrent.atomic.AtomicBoolean reported=new java.util.concurrent.atomic.AtomicBoolean();
    private final DeltaWork work;
    final FrameResponses responses=new FrameResponses(Math.min(32L<<20,Runtime.getRuntime().maxMemory()/8));
    private final Map<String,Frame> frames=new HashMap<>();
    // Keep decoded bases separately so large output PNGs cannot evict hot bases.
    private final LruCache<String,DeltaCodec.Base> bases=new LruCache<String,DeltaCodec.Base>(20*1024*1024) {
        @Override protected int sizeOf(String k,DeltaCodec.Base v) { return v.size(); }
    };
    private final LruCache<String,byte[]> cache=new LruCache<String,byte[]>(8*1024*1024) {
        @Override protected int sizeOf(String k,byte[] v) { return v.length; }
    };
    private static final class Frame {
        final String name,base;
        final int width,height;
        final byte[] color,prefix;
        Frame(JSONObject r) throws IOException,JSONException {
            name=path(r.getString("name")); base=path(r.getString("base"));
            width=r.getInt("width"); height=r.getInt("height"); DeltaCodec.size(width,height);
            String hex=r.getString("prefix");
            check(hex.isEmpty() || hex.matches("[a-fA-F0-9]{64}"),"prefix");
            prefix=new byte[hex.length()/2];
            for(int i=0;i<prefix.length;i++)prefix[i]=(byte)Integer.parseInt(hex.substring(i*2,i*2+2),16);
            String encoded=r.optString("color",""); check(encoded.length()<=131072,"color length");
            color=Base64.getDecoder().decode(encoded);
            ByteBuffer chunks=ByteBuffer.wrap(color);
            while(chunks.hasRemaining()) {
                check(chunks.remaining()>=12,"color chunk");
                int length=chunks.getInt(), tag=chunks.getInt();
                check(length>=0 && length<=chunks.remaining()-4 && (tag==0x69434350 || tag==0x67414d41 || tag==0x73524742 || tag==0x6348524d),"color metadata");
                chunks.position(chunks.position()+length+4);
            }
        }
        private static String path(String s) throws IOException {
            check(s.length()<4096 && s.regionMatches(true,0,"img/",0,4) && !s.contains("\\") && !s.contains(":") && !s.contains("\0"),"image path");
            for(String part:s.split("/",-1)) check(!part.isEmpty() && !part.endsWith(".") && !part.endsWith(" "),"segment");
            return s;
        }
    }
    DeltaImages(GameTree tree) throws IOException,JSONException {
        this(tree,MainActivity.DEFAULT_DELTA_WORKERS);
    }
    DeltaImages(GameTree tree,int workers) throws IOException,JSONException {
        this.tree=tree;
        work=new DeltaWork(workers);
        JSONObject index=new JSONObject(new String(read(tree,"js/cgt-index.json",8*1024*1024),StandardCharsets.UTF_8));
        check(index.getInt("version")==2,"index version");
        JSONArray items=index.getJSONArray("files"); check(items.length()<=40000,"index size");
        for(int i=0;i<items.length();i++) {
            Frame frame=new Frame(items.getJSONObject(i));
            check(frames.put(frame.name.toLowerCase(Locale.ROOT),frame)==null,"duplicate entry");
        }
        for(Frame frame:frames.values()) check(!frames.containsKey(frame.base.toLowerCase(Locale.ROOT)),"delta chain");
        Log.i("Diffcut","Delta index: "+frames.size());
    }
    static byte[] read(GameTree tree,String path,int max) throws IOException {
        long length=tree.size(path); check(length>=0 && length<=max,"resource length");
        byte[] bytes=new byte[(int)length];
        try(DataInputStream in=new DataInputStream(tree.open(path))) { in.readFully(bytes); check(in.read()==-1,"file changed"); }
        return bytes;
    }
    private DeltaCodec.Base base(Frame f) throws IOException {
        String key=f.width+"x"+f.height+":"+f.base;
        DeltaCodec.Base hit=bases.get(key); if(hit!=null) return hit;
        return work.base(key,()->{
            DeltaCodec.Base cached=bases.get(key);
            if(cached!=null) return cached;
            DeltaCodec.Base decoded=new DeltaCodec.Base(loadBase(f));
            bases.put(key,decoded);
            return decoded;
        });
    }
    private byte[] loadBase(Frame f) throws IOException {
        byte[] png=read(tree,f.base,DeltaCodec.MAX+1310720);
        check(png.length>=33,"short base");
        ByteBuffer b=ByteBuffer.wrap(png); int off=0;
        if(b.getLong(0)==0x5250474d56000000L && b.getLong(8)==0x0003010000000000L) {
            check(png.length>=49,"short wrapped base"); off=16;
            b.putLong(off,0x89504e470d0a1a0aL); b.putLong(off+8,0x0000000d49484452L);
        }
        check(b.getLong(off)==0x89504e470d0a1a0aL && b.getLong(off+8)==0x0000000d49484452L &&
            b.getInt(off+16)==f.width && b.getInt(off+20)==f.height,"base PNG");
        // Do not transform RGB via embedded display profiles. Keep palette/transparency and pixel chunks.
        int write=off+8;
        for(int pos=write;pos<=png.length-12;) {
            int len=b.getInt(pos),tag=b.getInt(pos+4); check(len>=0 && len<=png.length-pos-12,"PNG chunk");
            if((tag&0x20000000)==0 || tag==0x74524e53) {
                System.arraycopy(png,pos,png,write,len+12); write+=len+12;
            }
            pos+=len+12; if(tag==0x49454e44) break;
        }
        BitmapFactory.Options options=new BitmapFactory.Options(); options.inScaled=false; options.inPremultiplied=false;
        options.inPreferredConfig=Bitmap.Config.ARGB_8888;
        Bitmap image=BitmapFactory.decodeByteArray(png,off,write-off,options);
        check(image!=null,"base decode");
        try {
            check(image.getWidth()==f.width && image.getHeight()==f.height && image.getConfig()==Bitmap.Config.ARGB_8888 && image.getRowBytes()==4*f.width,"bitmap format");
            byte[] pixels=new byte[DeltaCodec.size(f.width,f.height)]; image.copyPixelsToBuffer(ByteBuffer.wrap(pixels));
            return pixels;
        } finally { image.recycle(); }
    }
    private byte[] pixels(Frame f) throws IOException {
        return DeltaCodec.decode(base(f),read(tree,f.name,DeltaCodec.MAX+1310832),f.width,f.height);
    }
    static final class Raw {
        final byte[] data;
        final String size;
        Raw(byte[] data,int w,int h) { this.data=data; size=w+"x"+h; }
    }
    private static boolean direct(Frame f) {
        return f.prefix.length==0 && f.color.length==0;
    }
    byte[] directNames() {
        JSONArray names=new JSONArray();
        for(Frame f:frames.values())if(direct(f))names.put(f.name);
        return names.toString().getBytes(StandardCharsets.UTF_8);
    }
    Raw raw(String path) throws IOException {
        Frame f=frames.get(path.toLowerCase(Locale.ROOT));
        if(f==null || !direct(f))return null;
        String key="rgba:"+f.name;
        byte[] data=cache.get(key);
        if(data==null)data=work.frame(key,16L*f.width*f.height,()->{
            byte[] hit=cache.get(key);if(hit!=null)return hit;
            byte[] rgba=pixels(f);
            if(rgba.length<=cache.maxSize())cache.put(key,rgba);
            if(reported.compareAndSet(false,true))Log.i("Diffcut","First delta frame verified (direct RGBA)");
            return rgba;
        });
        return new Raw(data,f.width,f.height);
    }
    byte[] resolve(String path) throws IOException {
        if(!path.regionMatches(true,0,"img/",0,4)) return null;
        Frame f=frames.get(path.toLowerCase(Locale.ROOT)); if(f==null) return null;
        byte[] hit=cache.get(f.name); if(hit!=null) return hit;
        return work.frame(f.name,24L*f.width*f.height,()->{
            byte[] cached=cache.get(f.name); if(cached!=null) return cached;
            byte[] rgba=cache.get("rgba:"+f.name);
            if(rgba==null)rgba=pixels(f);
            byte[] packed=nativePng?NativePng.deflate(rgba,f.width,f.height,responses.crowded()):null;
            byte[] data=packed==null?DeltaCodec.png(rgba,f.width,f.height,f.color,f.prefix):
                DeltaCodec.packPng(packed,f.width,f.height,f.color,f.prefix);
            if(data.length<=cache.maxSize()) cache.put(f.name,data);
            if(reported.compareAndSet(false,true)) Log.i("Diffcut","First delta frame verified ("+(packed==null?"Java PNG":"native PNG")+")");
            return data;
        });
    }
}
