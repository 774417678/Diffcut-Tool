package io.diffcut.mobile;

import java.io.IOException;
import java.util.HashMap;
import java.util.Map;
import java.util.concurrent.ExecutionException;
import java.util.concurrent.FutureTask;
import java.util.concurrent.Semaphore;

/** Bounded reconstruction on WebView's background request threads. Same-key requests share a result. */
final class DeltaWork {
    interface Load<T> { T run() throws IOException; }
    private final Semaphore slots;
    private final int capacity=(int)Math.max(1,Runtime.getRuntime().maxMemory()/(3L<<20));
    private final Semaphore memory=new Semaphore(capacity,true);
    private final Map<String,FutureTask<?>> pending=new HashMap<>();

    DeltaWork(int workers) { slots=new Semaphore(Math.max(1,workers),true); }

    <T> T frame(String key,Load<T> load) throws IOException {
        return frame(key,0,load);
    }
    <T> T frame(String key,long bytes,Load<T> load) throws IOException {
        int permits=(int)Math.min(capacity,Math.max(1,(bytes+1048575)/1048576));
        return once("frame:"+key,()->{
            try { slots.acquire(); }
            catch(InterruptedException e) { Thread.currentThread().interrupt(); throw new IOException("CGT: interrupted",e); }
            try {
                try { memory.acquire(permits); }
                catch(InterruptedException e) { Thread.currentThread().interrupt(); throw new IOException("CGT: interrupted",e); }
                try { return load.run(); }
                finally { memory.release(permits); }
            } finally { slots.release(); }
        });
    }

    // Run dependencies inline, never wait for a free lane from inside a lane.
    <T> T base(String key,Load<T> load) throws IOException { return once("base:"+key,load); }

    @SuppressWarnings("unchecked")
    private <T> T once(String key,Load<T> load) throws IOException {
        FutureTask<T> task;
        boolean owner;
        synchronized(pending) {
            task=(FutureTask<T>)pending.get(key);
            owner=task==null;
            if(owner) { task=new FutureTask<>(load::run); pending.put(key,task); }
        }
        try {
            if(owner) task.run();
            return task.get();
        } catch(InterruptedException e) {
            Thread.currentThread().interrupt(); throw new IOException("CGT: interrupted",e);
        } catch(ExecutionException e) {
            Throwable cause=e.getCause();
            if(cause instanceof IOException) throw (IOException)cause;
            if(cause instanceof RuntimeException) throw (RuntimeException)cause;
            if(cause instanceof Error) throw (Error)cause;
            throw new IOException(cause);
        } finally {
            if(owner) synchronized(pending) { pending.remove(key); }
        }
    }
}
