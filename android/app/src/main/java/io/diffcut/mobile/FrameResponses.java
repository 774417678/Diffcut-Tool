package io.diffcut.mobile;

import java.io.*;
import java.nio.ByteBuffer;
import java.nio.channels.Channels;
import java.nio.channels.FileChannel;
import java.nio.file.*;
import java.util.concurrent.atomic.AtomicLong;
import static java.nio.file.StandardOpenOption.*;

/** A decoded response can outlive its worker by many frames. Never block WebView
 * request threads waiting for other responses to drain: they may be the readers. */
final class FrameResponses {
    private final AtomicLong pending=new AtomicLong();
    private final long limit;
    FrameResponses(long limit) { this.limit=limit; }
    boolean crowded() { return pending.get()>=limit/2; }

    InputStream open(byte[] data) throws IOException {
        if(pending.addAndGet(data.length)<=limit) return new Body(data);
        pending.addAndGet(-data.length);
        // Only burst overflow. Android's java.io.tmpdir is the private app cache.
        // DELETE_ON_CLOSE unlinks on open on Android, before any bytes are written.
        Path tmp=Files.createTempFile("dt-frame-", ".tmp");
        FileChannel file=null;
        try {
            file=FileChannel.open(tmp,READ,WRITE,DELETE_ON_CLOSE);
            ByteBuffer src=ByteBuffer.wrap(data);
            while(src.hasRemaining()) file.write(src);
            file.position(0);
            return Channels.newInputStream(file);
        } catch(IOException | RuntimeException e) {
            if(file!=null) file.close();
            Files.deleteIfExists(tmp);
            throw e;
        }
    }

    // ByteArrayInputStream.close() keeps its backing array. Release ours even if
    // the browser retains the stream after the last read or cancels a request.
    private final class Body extends InputStream {
        private byte[] bytes;
        private int pos;
        Body(byte[] bytes) { this.bytes=bytes; }
        @Override public synchronized int available() { return bytes==null?0:bytes.length-pos; }
        private void advance(int n) {
            pos+=n;
            if(pos==bytes.length) close();
        }
        @Override public synchronized int read() {
            if(available()==0) return -1;
            int b=bytes[pos]&255; advance(1); return b;
        }
        @Override public synchronized int read(byte[] dst,int offset,int length) {
            if(offset<0 || length<0 || offset>dst.length-length) throw new IndexOutOfBoundsException();
            if(length==0) return 0;
            int n=Math.min(length,available());
            if(n==0) return -1;
            System.arraycopy(bytes,pos,dst,offset,n); advance(n); return n;
        }
        @Override public synchronized long skip(long count) {
            if(count<=0 || available()==0) return 0;
            int n=(int)Math.min(count,available()); advance(n); return n;
        }
        @Override public synchronized void close() {
            if(bytes!=null) { pending.addAndGet(-bytes.length); bytes=null; }
        }
    }
}
