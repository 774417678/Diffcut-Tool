package io.diffcut.mobile;
import java.io.*;
import java.security.*;
import java.util.concurrent.*;

/** CUT2 stripes fixed blocks, never ZIP entries. Both versions hash the same ordered stream. */
final class LanPipe implements Closeable {
    private static final int BLOCK=256*1024;
    private volatile LanLink a,b;
    private final java.util.List<LanLink> opened=new CopyOnWriteArrayList<>();
    LanBond bond;
    private String route="";
    private final java.util.ArrayList<Boolean> usbLanes=new java.util.ArrayList<>();
    private LanLink open(String h)throws Exception{
        check();LanLink l=new LanLink(h,pin);opened.add(l);
        if(closed){l.close();throw new InterruptedIOException();}
        return l;
    }
    private volatile boolean closed;
    private final String host,pin;
    LanPipe(String host,String pin){this.host=host;this.pin=pin;}
    private void check()throws InterruptedIOException{
        if(closed||Thread.currentThread().isInterrupted())throw new InterruptedIOException("局域网任务取消");
    }
    private void drop(){
        for(LanLink l:opened)if(l!=null)try{l.close();}catch(IOException ignored){}
    }
    public void close(){closed=true;drop();}
    boolean pipelined;
    void control(String value)throws IOException{if(bond!=null)bond.broadcast(value);else a.send(value);}
    void connect(String token,long size)throws Exception{connect(token,size,false);}
    void connect(String token,long size,boolean negotiate)throws Exception{
        String args=token+" "+size;
        java.util.LinkedHashMap<String,LanLink> live=new java.util.LinkedHashMap<>();
        Exception last=null;
        for(String h:host.split(",")){
            if(live.size()>=2)break;
            if(live.containsKey(h))continue;
            try{live.put(h,open(h));}catch(Exception e){last=e;check();}
        }
        if(live.isEmpty())throw last==null?new IOException("无可用线路"):last;
        String first=live.keySet().iterator().next();
        route=first.equals("127.0.0.1")?"USB":"局域网";
        a=live.get(first);
        if(negotiate){
            try{a.send("PIPE");pipelined="PIPE1".equals(a.line());if(!pipelined)throw new IOException("电脑不支持流水线协商");}
            catch(EOFException | java.net.SocketException legacy){check();a.close();a=open(first);live.put(first,a);pipelined=false;}
        }
        if(live.size()==2){
            java.util.ArrayList<LanLink> all=new java.util.ArrayList<>(live.values());
            for(String h:live.keySet())usbLanes.add(h.equals("127.0.0.1"));
            if(size>=4<<20)for(String h:live.keySet())try{all.add(open(h));usbLanes.add(h.equals("127.0.0.1"));}catch(Exception ignored){check();}
            a.send("CUT4 "+args);
            String hello=a.line();
            if(!hello.matches("READY4 [0-9a-f]{32}"))throw new IOException("电脑不支持聚合传输");
            for(int i=1;i<all.size();i++){
                LanLink l=all.get(i);l.send("JOIN "+hello.substring(7)+" "+token);
                if(!l.line().equals("JOINED"))throw new IOException("线路加入失败");
            }
            a.send("RUN "+all.size());if(!a.line().equals("GO"))throw new IOException("聚合启动失败");
            bond=new LanBond(all.toArray(new LanLink[0]));
            route=live.containsKey("127.0.0.1")?"USB+局域网":"双地址";return;
        }
        if(size>=(4<<20)){
            try{
                check();
                a.send("CUT2 "+args);
                String hello=a.line();
                if(!hello.matches("READY2 [0-9a-f]{32}"))throw new IOException("双通道握手无效");
                b=open(first);check();b.send("LANE "+hello.substring(7));
                if(!b.line().equals("GO")||!a.line().equals("GO"))throw new IOException("双通道连接失败");
                return;
            }catch(EOFException old){
                // v1 closes on an unknown command. No payload has been sent.
                drop();a=null;b=null;
            }
        }
        check();if(a==null)a=open(first);check();a.send("CUT "+args);
        if(!a.line().equals("READY"))throw new IOException("电脑尚未准备好");
    }
    String mode(){
        if(bond==null)return route+(b==null?"单通道":"双通道")+(route.equals("USB")?"（局域网不可用）":"（USB 未连接）");
        boolean usb=false,wifi=false;
        synchronized(bond){for(int i=0;i<bond.live.length;i++)if(bond.live[i]){if(usbLanes.get(i))usb=true;else wifi=true;}}
        return usb&&wifi?"USB + Wi-Fi 聚合":usb?"USB 续传":wifi?"局域网续传":"线路中断";
    }
    String line()throws IOException{return bond==null?a.line():bond.line();}
    void upload(LanStore zip,LanStore.Meter progress)throws Exception{
        if(bond!=null){bond.upload(zip,progress);return;}
        MessageDigest hash=MessageDigest.getInstance("SHA-256");
        Stripe out=new Stripe(a.output,b==null?null:b.output);
        try{
            zip.write(new DigestOutputStream(out,hash),progress);
            out.finish();
            if(out.total!=zip.length())throw new IOException("归档长度校验失败");
            a.send(LanLink.hex(hash.digest()));
        }finally{out.shutdown();}
    }
    void download(OutputStream dest,long size,LanStore.Meter progress)throws Exception{
        if(bond!=null){bond.download(dest,size,progress);return;}
        MessageDigest hash=MessageDigest.getInstance("SHA-256");
        InputStream[] streams=b==null?new InputStream[]{a.input}:new InputStream[]{a.input,b.input};
        ExecutorService[] readers=new ExecutorService[streams.length];
        byte[][] blocks=new byte[4][BLOCK];
        Future<?>[] todo=new Future<?>[4];
        long count=(size+BLOCK-1)/BLOCK;
        try{
            for(int i=0;i<readers.length;i++)readers[i]=Executors.newSingleThreadExecutor();
            // Keep both lanes in flight; commit bytes and hash strictly in order.
            for(long i=0;i<count+4;i++){
                check();
                int slot=(int)(i%4);
                final byte[] block=blocks[slot];
                if(i>=4){
                    int n=(int)Math.min(size-(i-4)*BLOCK,BLOCK);
                    try{todo[slot].get();}
                    catch(ExecutionException ex){throw new IOException("回传中断："+ex.getCause().getMessage(),ex.getCause());}
                    hash.update(block,0,n);dest.write(block,0,n);progress.tick((i-4)*BLOCK+n,size);
                }
                if(i<count){
                    int lane=slot%streams.length;
                    final InputStream in=streams[lane];final int n=(int)Math.min(BLOCK,size-i*BLOCK);
                    todo[slot]=readers[lane].submit(()->{
                        for(int pos=0;pos<n;){
                            int r=in.read(block,pos,n-pos);
                            if(r<1)throw new EOFException("回传数据不完整");
                            pos+=r;
                        }
                        return null;
                    });
                }
            }
            dest.flush();
            if(!LanLink.hex(hash.digest()).equals(a.line()))throw new IOException("回传校验失败");
        }finally{for(ExecutorService reader:readers)if(reader!=null)reader.shutdownNow();}
    }
    // One bounded writer per TLS connection; block order within each lane is stable.
    static final class Stripe extends OutputStream {
        final OutputStream[] streams;
        final ExecutorService[] queue;
        final Future<?>[] pending=new Future<?>[4];
        final byte[][] ring=new byte[4][BLOCK];
        int slot,used;long total;
        Stripe(OutputStream a,OutputStream b){
            streams=b==null?new OutputStream[]{a}:new OutputStream[]{a,b};
            queue=new ExecutorService[streams.length];
            for(int i=0;i<queue.length;i++)queue[i]=Executors.newSingleThreadExecutor();
        }
        private void await(int i)throws IOException{
            if(pending[i]==null)return;
            try{pending[i].get();pending[i]=null;}
            catch(InterruptedException e){Thread.currentThread().interrupt();throw new InterruptedIOException();}
            catch(ExecutionException e){throw new IOException("上传失败："+e.getCause().getMessage(),e.getCause());}
        }
        public void write(int v)throws IOException{write(new byte[]{(byte)v},0,1);}
        public void write(byte[] src,int off,int len)throws IOException{
            while(len>0){
                if(used==0)await(slot);
                int n=Math.min(BLOCK-used,len);
                System.arraycopy(src,off,ring[slot],used,n);off+=n;used+=n;len-=n;total+=n;
                if(used==BLOCK)push();
            }
        }
        private void push(){
            final int index=slot%streams.length,n=used;final byte[] bytes=ring[slot];
            pending[slot]=queue[index].submit(()->{streams[index].write(bytes,0,n);return null;});
            slot=(slot+1)%4;used=0;
        }
        void finish()throws IOException{
            if(used!=0)push();
            for(int i=0;i<4;i++)await(i);
            for(OutputStream s:streams)s.flush();
        }
        void shutdown(){for(ExecutorService pool:queue)pool.shutdownNow();}
    }
}
