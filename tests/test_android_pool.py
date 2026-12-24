"""Exercise the plugin's real admission, ordering, shutdown and cancellation on the desktop JVM."""
import os
from pathlib import Path
import subprocess
import tempfile
import unittest


class CutPoolTest(unittest.TestCase):
    def test_pool(self):
        jdk = Path(os.environ.get('DIFFCUT_JDK', 'E:/application/Android_studio/jbr')) / 'bin'
        javac, java = jdk / ('javac.exe' if os.name == 'nt' else 'javac'), jdk / ('java.exe' if os.name == 'nt' else 'java')
        if not javac.is_file():
            self.skipTest('Set DIFFCUT_JDK to the Android Studio JBR')
        src = Path(__file__).resolve().parents[1] / 'android/app/src/main/java/io/diffcut/mobile/CutPool.java'
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            test = root / 'Probe.java'
            test.write_text('''package io.diffcut.mobile;
import java.io.*;
import java.util.concurrent.*;
import java.util.concurrent.atomic.*;
public class Probe {
    static void check(boolean value) {if(!value)throw new AssertionError();}
    public static void main(String[] args) throws Exception {
        check(CutPool.DEFAULT==7);
        for(int size:new int[]{1,7,12}) {
            AtomicInteger expected=new AtomicInteger(),running=new AtomicInteger(),finished=new AtomicInteger();
            try(CutPool pool=new CutPool(size,32L<<20)) {
                pool.run(300,i->{
                    pool.admission.enter(i);
                    int n=pool.reserve((i%10==0?48:2)<<20);
                    pool.admission.leave();
                    try {
                        check(running.addAndGet(n)<=17);
                        pool.planning.enter(i);
                        check(i==expected.getAndIncrement());
                        pool.planning.leave();
                        running.addAndGet(-n);
                    } finally {pool.release(n);}
                });
                pool.run(200,i->finished.incrementAndGet());
            }
            check(expected.get()==300 && finished.get()==200 && running.get()==0);
        }
        CountDownLatch all=new CountDownLatch(7);
        AtomicInteger live=new AtomicInteger();
        try(CutPool pool=new CutPool(7,256L<<20)) {
            pool.run(500,i->{
                live.incrementAndGet();
                try {
                    all.countDown();check(all.await(3,TimeUnit.SECONDS));
                    if(i==0)throw new IOException("stop");
                    pool.planning.enter(i);
                } finally {live.decrementAndGet();}
            });
            throw new AssertionError();
        } catch(IOException e){check("stop".equals(e.getMessage()));}
        check(live.get()==0);
        Thread.currentThread().interrupt();
        try(CutPool pool=new CutPool(7,256L<<20)) {
            pool.run(4,i->{throw new AssertionError();});throw new AssertionError();
        } catch(InterruptedIOException ok){}
    }
}''', encoding='utf8')
            subprocess.run([javac,'-encoding','UTF-8','-d',root,src,test],check=True)
            subprocess.run([java,'-cp',root,'io.diffcut.mobile.Probe'],check=True,timeout=20)
