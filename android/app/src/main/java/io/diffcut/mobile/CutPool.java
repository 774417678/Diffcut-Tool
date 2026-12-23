package io.diffcut.mobile;

import java.io.InterruptedIOException;
import java.util.concurrent.*;
import java.util.concurrent.atomic.AtomicInteger;

/** Bounded submission; input admission and reference selection each keep path order.
 * Workers never hold a later image reservation while an earlier path waits for it. */
final class CutPool implements AutoCloseable {
    interface Task { void run(int index) throws Exception; }
    static final int DEFAULT=7, MAX=12;
    static final class Order {
        private int next;
        synchronized void enter(int index) throws InterruptedException {
            while(next!=index)wait();
        }
        synchronized void leave() {next++;notifyAll();}
    }
    private final ExecutorService executor;
    private final int threads;
    private final int capacity;
    private final Semaphore free;
    final Order admission=new Order(), planning=new Order();
    CutPool(int threads,long heap) {
        if(threads<1||threads>MAX)throw new IllegalArgumentException("线程数超限");
        this.threads=threads;
        capacity=(int)Math.max(1,Math.min(1024,heap/1048576*55/100));
        free=new Semaphore(capacity,true);
        AtomicInteger id=new AtomicInteger();
        executor=Executors.newFixedThreadPool(threads,r->new Thread(r,"Cut-"+id.incrementAndGet()));
    }
    int reserve(long bytes) throws InterruptedException {
        int permits=(int)Math.min(capacity,Math.max(1,(bytes+1048575)/1048576));
        free.acquire(permits);return permits;
    }
    void release(int permits) {free.release(permits);}
    void run(int count,Task task) throws Exception {
        CompletionService<Void> queue=new ExecutorCompletionService<>(executor);
        int sent=0;
        try {
            for(int finished=0;finished<count;finished++) {
                while(sent<count && sent-finished<threads*2) {
                    if(Thread.interrupted())throw new InterruptedException();
                    final int i=sent++;
                    queue.submit(()->{task.run(i);return null;});
                }
                queue.take().get();
            }
        } catch(InterruptedException e) {
            throw new InterruptedIOException("裁剪已取消");
        } catch(ExecutionException e) {
            Throwable cause=e.getCause();
            if(cause instanceof Error)throw (Error)cause;
            if(cause instanceof Exception)throw (Exception)cause;
            throw new IllegalStateException(cause);
        }
    }
    @Override public void close() {
        executor.shutdownNow();
        boolean interrupted=false;
        while(!executor.isTerminated()) {
            try {executor.awaitTermination(1,TimeUnit.SECONDS);}
            catch(InterruptedException e) {interrupted=true;}
        }
        if(interrupted)Thread.currentThread().interrupt();
    }
}
