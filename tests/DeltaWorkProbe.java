package io.diffcut.mobile;

import java.io.IOException;
import java.util.concurrent.*;
import java.util.concurrent.atomic.AtomicInteger;

public final class DeltaWorkProbe {
    static void await(CountDownLatch latch) throws IOException {
        try { if(!latch.await(5,TimeUnit.SECONDS)) throw new IOException("timeout"); }
        catch(InterruptedException e) { Thread.currentThread().interrupt(); throw new IOException(e); }
    }
    public static void main(String[] args) throws Exception {
        DeltaWork work=new DeltaWork(2);
        ExecutorService requests=Executors.newFixedThreadPool(4);
        CountDownLatch both=new CountDownLatch(2), release=new CountDownLatch(1);
        try {
            Future<Integer> a=requests.submit(()->work.frame("a",()->{both.countDown(); await(release); return 1;}));
            Future<Integer> b=requests.submit(()->work.frame("b",()->{both.countDown(); await(release); return 2;}));
            await(both);
            CountDownLatch thirdRequest=new CountDownLatch(1), thirdLoad=new CountDownLatch(1);
            Future<Integer> c=requests.submit(()->{thirdRequest.countDown();return work.frame("c",()->{thirdLoad.countDown();return 3;});});
            await(thirdRequest);
            if(thirdLoad.await(100,TimeUnit.MILLISECONDS)) throw new AssertionError("lane limit");
            release.countDown();
            if(a.get(5,TimeUnit.SECONDS)+b.get(5,TimeUnit.SECONDS)+c.get(5,TimeUnit.SECONDS)!=6) throw new AssertionError();
            if(!thirdLoad.await(5,TimeUnit.SECONDS)) throw new AssertionError("third request lost");

            CountDownLatch firstBase=new CountDownLatch(1), releaseBase=new CountDownLatch(1);
            AtomicInteger loads=new AtomicInteger();
            Object pixels=new Object();
            DeltaWork.Load<Object> decode=()->{loads.incrementAndGet();firstBase.countDown();await(releaseBase);return pixels;};
            Future<Object> first=requests.submit(()->work.frame("d",()->work.base("same",decode)));
            await(firstBase);
            FutureTask<Object> second=new FutureTask<>(()->work.frame("e",()->work.base("same",decode)));
            Thread duplicate=new Thread(second);
            duplicate.setDaemon(true); duplicate.start();
            long limit=System.nanoTime()+TimeUnit.SECONDS.toNanos(5);
            while(duplicate.getState()!=Thread.State.WAITING && !second.isDone() && System.nanoTime()<limit) Thread.sleep(1);
            if(duplicate.getState()!=Thread.State.WAITING) throw new AssertionError("base request did not wait");
            releaseBase.countDown();
            if(first.get(5,TimeUnit.SECONDS)!=pixels || second.get(5,TimeUnit.SECONDS)!=pixels || loads.get()!=1) throw new AssertionError("base must be shared");

            try { work.frame("bad",()->{throw new IOException("damaged");}); throw new AssertionError("swallowed decode error"); }
            catch(IOException expected) { if(!"damaged".equals(expected.getMessage())) throw expected; }
            if(work.frame("bad",()->7)!=7) throw new AssertionError("failed job was not removed");
        } finally { release.countDown(); requests.shutdownNow(); }
    }
}
