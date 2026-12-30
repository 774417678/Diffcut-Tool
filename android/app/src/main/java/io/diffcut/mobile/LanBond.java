package io.diffcut.mobile;
import java.io.*;
import java.security.*;
import java.util.*;
import java.util.concurrent.*;

/** CUT4: big endian ids, -2 batch barrier, -1 end, -3-id presence probe.
 * A window slot is retained until every earlier block is acknowledged. */
final class LanBond {
    static final int B=256*1024, WINDOW=32, BATCH=4;
    final LanLink[] links;
    final boolean[] live;
    final long[] sent,received;
    interface Observer { void event(String kind,int lane,int id); }
    Observer observer;
    void trace(String kind,int lane,int id){if(observer!=null)observer.event(kind,lane,id);}
    LanBond(LanLink[] links){
        this.links=links; live=new boolean[links.length]; Arrays.fill(live,true);
        sent=new long[links.length];received=new long[links.length];
    }
    static final class Block {
        final byte[] data=new byte[B]; int id,n; boolean uncertain;
    }
    static final class Protocol extends IOException {Protocol(String msg){super(msg);}}
    void retire(int j){synchronized(this){live[j]=false;}try{links[j].close();}catch(IOException ignored){}}
    void requireLive()throws IOException{
        for(boolean x:live)if(x)return;
        throw new IOException("聚合线路全部断开");
    }
    // Control frames are replicated. Drain every surviving copy before reading binary data.
    String line()throws IOException{
        String common=null; IOException last=null;
        for(int j=0;j<links.length;j++)if(live[j]){
            String value;
            try{value=links[j].line();}catch(IOException e){last=e;retire(j);continue;}
            if(common!=null&&!common.equals(value))throw new Protocol("控制消息不一致");
            common=value;
        }
        if(common==null)throw last==null?new EOFException():last;
        return common;
    }
    void broadcast(String value)throws IOException{
        for(int j=0;j<links.length;j++)if(live[j])try{links[j].send(value);}catch(IOException e){retire(j);}
        requireLive();
    }
    interface Worker {void run(int j)throws Exception;}
    final class Group {
        final ExecutorService pool=Executors.newFixedThreadPool(links.length);
        final List<Future<?>> jobs=new ArrayList<>();
        final ArrayDeque<Block> ready=new ArrayDeque<>(),free=new ArrayDeque<>();
        final BitSet ack=new BitSet(); int first,active; boolean eof; Exception failure;
        synchronized void check()throws IOException{
            if(failure!=null)throw new IOException("聚合传输失败",failure);
            if(active==0)throw new IOException("聚合线路全部断开");
        }
        synchronized void pause()throws IOException{
            check();try{wait(500);}catch(InterruptedException e){Thread.currentThread().interrupt();throw new InterruptedIOException();}
        }
        synchronized void start(Worker w){
            for(int i=0;i<links.length;i++)if(live[i]){
                final int j=i;active++;
                jobs.add(pool.submit(()->{
                    try{w.run(j);}
                    catch(Exception e){synchronized(this){if(failure==null)failure=e;notifyAll();}abort();}
                    finally{synchronized(this){active--;notifyAll();}}
                }));
            }
        }
        void abort(){for(LanLink l:links)try{l.close();}catch(IOException ignored){}}
        void join()throws Exception{
            for(Future<?> job:jobs)job.get();
            if(failure!=null)throw failure;
            requireLive();
        }
        synchronized Block reserve(int id)throws IOException{
            while(id>=first+WINDOW||free.isEmpty())pause();
            check();Block b=free.remove();b.id=id;b.n=0;b.uncertain=false;return b;
        }
        synchronized void put(Block b){ready.addLast(b);notifyAll();}
        synchronized List<Block> take(int count)throws IOException{
            while(ready.isEmpty()&&!(eof&&first==count))pause();
            List<Block> list=new ArrayList<>(BATCH);
            while(!ready.isEmpty()&&list.size()<BATCH)list.add(ready.removeFirst());
            return list;
        }
        synchronized void confirm(int j,Block b)throws IOException{
            if(ack.get(b.id))throw new Protocol("重复确认");
            ack.set(b.id);sent[j]+=b.n;trace("ack",j,b.id);
            while(ack.get(first))first++;
            free.add(b);notifyAll();
        }
        synchronized void retry(List<Block> batch){
            for(Block b:batch){b.uncertain=true;ready.addFirst(b);}notifyAll();
        }
    }
    void sendBlocks(Group g,int j,int count)throws Exception{
        DataOutputStream out=new DataOutputStream(links[j].output);
        DataInputStream in=new DataInputStream(links[j].input);
        for(;;){
            List<Block> batch=g.take(count);
            try{
                if(batch.isEmpty()){out.writeInt(-1);out.flush();return;}
                for(Iterator<Block> it=batch.iterator();it.hasNext();){
                    Block b=it.next();if(!b.uncertain)continue;
                    out.writeInt(-3-b.id);out.flush();int present=in.readInt();
                    if(present==1){it.remove();g.confirm(j,b);}
                    else if(present!=0)throw new Protocol("无效的分片查询回复");
                }
                if(batch.isEmpty())continue;
                for(Block b:batch){
                    trace("send",j,b.id);out.writeInt(b.id);
                    out.write(b.data,0,b.n);
                }
                out.writeInt(-2);out.flush();
                if(in.readInt()!=batch.get(batch.size()-1).id)throw new Protocol("分片确认不匹配");
            }catch(Protocol e){throw e;}
            catch(IOException e){g.retry(batch);retire(j);return;}
            for(Block b:batch)g.confirm(j,b);
        }
    }
    void upload(LanStore z,LanStore.Meter meter)throws Exception{
        Group g=new Group();int count=(int)((z.length()+B-1)/B);
        for(int i=0;i<WINDOW;i++)g.free.add(new Block());
        MessageDigest hash=MessageDigest.getInstance("SHA-256");
        class Producer extends OutputStream {
            int id;Block current;
            void push(){if(current!=null){g.put(current);current=null;}}
            public void write(int v)throws IOException{write(new byte[]{(byte)v},0,1);}
            public void write(byte[] bytes,int off,int len)throws IOException{
                while(len>0){
                    if(current==null)current=g.reserve(id++);
                    int n=Math.min(B-current.n,len);
                    System.arraycopy(bytes,off,current.data,current.n,n);current.n+=n;len-=n;off+=n;
                    if(current.n==B)push();
                }
            }
        }
        boolean ok=false;
        try{
            g.start(j->sendBlocks(g,j,count));Producer p=new Producer();
            z.write(new DigestOutputStream(p,hash),meter);p.push();
            if(p.id!=count)throw new Protocol("归档分片数错误");
            synchronized(g){g.eof=true;g.notifyAll();}
            g.join();if(g.first!=count)throw new IOException("上传确认不全");
            String digest=LanLink.hex(hash.digest());broadcast(digest);ok=true;
        }finally{if(!ok)g.abort();g.pool.shutdownNow();}
    }
    void download(OutputStream dest,long size,LanStore.Meter meter)throws Exception{
        Group g=new Group();int count=(int)((size+B-1)/B);
        MessageDigest hash=MessageDigest.getInstance("SHA-256");
        Map<Integer,Block> pending=new HashMap<>();
        for(int i=0;i<WINDOW+links.length;i++)g.free.add(new Block());
        boolean ok=false;
        try{
            g.start(j->{
                DataInputStream in=new DataInputStream(links[j].input);
                DataOutputStream out=new DataOutputStream(links[j].output);
                int last=-1;
                for(;;){
                    Block b;
                    try{
                        int id=in.readInt();if(id==-1)return;
                        if(id==-2){if(last<0)throw new Protocol("空确认");out.writeInt(last);out.flush();last=-1;continue;}
                        if(id<0){
                            int ix=-3-id;if(ix<0||ix>=count)throw new Protocol("无效查询");
                            boolean have;synchronized(g){have=ix<g.first||pending.containsKey(ix);}
                            out.writeInt(have?1:0);out.flush();continue;
                        }
                        if(id>=count)throw new Protocol("无效分片序号");
                        synchronized(g){b=g.free.remove();}
                        b.id=last=id;b.n=(int)Math.min(B,size-(long)id*B);in.readFully(b.data,0,b.n);
                    }catch(Protocol e){throw e;}catch(IOException e){retire(j);return;}
                    // File and digest failures must never be mistaken for a lane loss.
                    synchronized(g){
                        trace("recv",j,b.id);
                        if(b.id>=g.first+WINDOW)throw new Protocol("超出接收窗口");
                        if(b.id<g.first||pending.containsKey(b.id)){g.free.add(b);continue;}
                        received[j]+=b.n;pending.put(b.id,b);
                        while((b=pending.remove(g.first))!=null){
                            dest.write(b.data,0,b.n);hash.update(b.data,0,b.n);trace("commit",j,g.first++);
                            g.free.add(b);meter.tick(Math.min(size,(long)g.first*B),size);
                        }
                    }
                }
            });
            g.join();dest.flush();String digest=LanLink.hex(hash.digest());
            if(g.first!=count||!digest.equals(line()))throw new IOException("回传校验失败");
            ok=true;
        }finally{if(!ok)g.abort();g.pool.shutdownNow();}
    }
}
