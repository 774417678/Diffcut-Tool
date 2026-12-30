package io.diffcut.mobile;

import java.io.*;
import java.nio.charset.StandardCharsets;
import java.util.*;
import java.util.concurrent.*;
import java.util.zip.CRC32;

/** ZIP STORE, forward only. The PC reads the final directory with ZipFile.
 * Large files have a data descriptor; small files are read ahead exactly once.
 * No deflater, second content-provider pass or local upload spool. */
final class LanStore {
    interface Source { InputStream open(String name) throws IOException; }
    interface Meter { void tick(long done,long total); }
    private static final long U32=0xffffffffL;
    private static final int SMALL=1<<20, WINDOW=10;
    // At most ten 1 MiB slots, reused after the preceding write.
    private final byte[][] slots=new byte[WINDOW][];
    private final List<Entry> entries=new ArrayList<>();
    private final long central, length;
    private final boolean zip64;
    private final Source source;
    private static final class Entry {
        final String name;
        final byte[] utf;
        final long size,offset;
        final boolean large,wide;
        long crc;
        Future<byte[]> future;
        Entry(String path,long size,long offset)throws IOException{
            name=path;utf=name.getBytes(StandardCharsets.UTF_8);this.size=size;this.offset=offset;
            if(size<0||size>(32L<<30)||utf.length>=65536)throw new IOException("无效的文件长度或路径");
            wide=size>=U32;large=size>SMALL;
        }
        int extra(boolean index){
            int n=(wide?16:0)+(index&&offset>=U32?8:0);
            return n==0?0:n+4;
        }
        long body(){return 30+utf.length+extra(false)+size+(large?(wide?24:16):0);}
    }
    LanStore(List<String> folders,Map<String,Long> files,Source source)throws IOException{
        this.source=source;
        long off=0,table=0;
        for(String f:folders){Entry e=new Entry(f+"/",0,off);entries.add(e);off+=e.body();}
        for(Map.Entry<String,Long> f:files.entrySet()){
            Entry e=new Entry(f.getKey(),f.getValue(),off);entries.add(e);off+=e.body();
        }
        for(Entry e:entries)table+=46+e.utf.length+e.extra(true);
        central=off;
        zip64=entries.size()>=65535 || off>=U32 || table>=U32;
        length=off+table+22+(zip64?76:0);
    }
    long length(){return length;}
    private static void check()throws InterruptedIOException{
        if(Thread.currentThread().isInterrupted())throw new InterruptedIOException("已取消");
    }
    private byte[] readSmall(Entry e,int slot)throws IOException{
        check();
        byte[] b=slots[slot];
        int length=(int)e.size;
        if(b==null||b.length<length){
            int cap=16384;while(cap<length)cap*=2;
            slots[slot]=b=new byte[cap];
        }
        try(DataInputStream in=new DataInputStream(source.open(e.name))){
            in.readFully(b,0,length);if(in.read()!=-1)throw new IOException("文件在处理时发生变化");
        }
        CRC32 sum=new CRC32();sum.update(b,0,length);e.crc=sum.getValue();
        return b;
    }
    private void schedule(ExecutorService jobs,int i){
        if(i>=entries.size())return;
        Entry e=entries.get(i);
        if(!e.large&&!e.name.endsWith("/"))e.future=jobs.submit(()->readSmall(e,i%WINDOW));
    }
    private static final class LE {
        final OutputStream out;
        LE(OutputStream os){out=os;}
        void u16(long v)throws IOException{out.write((int)v);out.write((int)(v>>>8));}
        void u32(long v)throws IOException{u16(v);u16(v>>>16);}
        void u64(long v)throws IOException{u32(v);u32(v>>>32);}
        void header(Entry e,boolean index)throws IOException{
            u32(index?0x02014b50:0x04034b50);
            if(index)u16(45);
            u16(e.extra(index)!=0?45:20);u16(e.large?0x808:0x800);
            u16(0);u16(0);u16(33); // STORE, 1980-01-01
            u32(e.crc);long sz=e.wide?U32:e.size;u32(sz);u32(sz);
            u16(e.utf.length);u16(e.extra(index));
            if(index){u16(0);u16(0);u16(0);u32(e.name.endsWith("/")?16:0);u32(Math.min(e.offset,U32));}
            out.write(e.utf);
            if(e.extra(index)>0){
                u16(1);u16(e.extra(index)-4);
                if(e.wide){u64(e.size);u64(e.size);}
                if(index&&e.offset>=U32)u64(e.offset);
            }
        }
    }
    void write(OutputStream dest,Meter meter)throws Exception{
        // Bound queued data to WINDOW * SMALL, even when one provider is slow.
        ExecutorService jobs=Executors.newFixedThreadPool(6);
        byte[] block=new byte[256<<10];
        BufferedOutputStream out=new BufferedOutputStream(dest,256<<10);
        LE z=new LE(out);
        try{
            for(int i=0;i<WINDOW;i++)schedule(jobs,i);
            for(int i=0;i<entries.size();i++){
                check();Entry e=entries.get(i);
                byte[] bytes=null;
                if(e.future!=null){
                    try{bytes=e.future.get();}
                    catch(ExecutionException ex){throw new IOException("读取原文件失败："+ex.getCause().getMessage(),ex.getCause());}
                    e.future=null;
                }
                z.header(e,false);
                if(bytes!=null)out.write(bytes,0,(int)e.size);
                // Release only after the writer has copied the bytes into its own buffer.
                schedule(jobs,i+WINDOW);
                if(e.large){
                    CRC32 crc=new CRC32();
                    try(InputStream in=source.open(e.name)){
                        long left=e.size;
                        while(left>0){
                            check();int n=in.read(block,0,(int)Math.min(block.length,left));
                            if(n<=0)throw new EOFException("源文件不完整");
                            crc.update(block,0,n);out.write(block,0,n);left-=n;
                            meter.tick(e.offset+e.size-left,length);
                        }
                        if(in.read()!=-1)throw new IOException("源文件大小已变化");
                    }
                    e.crc=crc.getValue();z.u32(0x08074b50);z.u32(e.crc);
                    if(e.wide){z.u64(e.size);z.u64(e.size);}else{z.u32(e.size);z.u32(e.size);}
                }
                meter.tick(e.offset+e.body(),length);
            }
            for(Entry e:entries){check();z.header(e,true);}
            long count=entries.size(),table=length-central-22-(zip64?76:0);
            if(zip64){
                z.u32(0x06064b50);z.u64(44);z.u16(45);z.u16(45);z.u32(0);z.u32(0);
                z.u64(count);z.u64(count);z.u64(table);z.u64(central);
                z.u32(0x07064b50);z.u32(0);z.u64(central+table);z.u32(1);
            }
            z.u32(0x06054b50);z.u16(0);z.u16(0);z.u16(Math.min(65535,count));z.u16(Math.min(65535,count));
            z.u32(Math.min(U32,table));z.u32(Math.min(U32,central));z.u16(0);out.flush();
        }finally{jobs.shutdownNow();}
    }
}
