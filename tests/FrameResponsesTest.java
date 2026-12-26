package io.diffcut.mobile;

import java.io.*;
import java.util.*;

/** Run on the JVM or as an API 26+ ART probe with a private java.io.tmpdir. */
public final class FrameResponsesTest {
    static void check(boolean ok) { if(!ok) throw new AssertionError(); }
    public static void main(String[] args) throws Exception {
        int size=512*1024;
        FrameResponses responses=new FrameResponses(2*size);
        Random rand=new Random(23);
        List<InputStream> queued=new ArrayList<>();
        try {
            for(int i=0;i<40;i++) {
                byte[] data=new byte[size]; rand.nextBytes(data);
                queued.add(responses.open(data));
            }
            check(responses.crowded());
            rand.setSeed(23);
            for(int i=0;i<queued.size();i++) {
                byte[] expected=new byte[size];rand.nextBytes(expected);
                InputStream in=queued.get(i);
                if(i==1 || i==3) { in.close();in.close(); }
                else {
                    check(in.read()==(expected[0]&255));
                    check(in.skip(4095)==4095);
                    byte[] actual=new byte[size];
                    new DataInputStream(in).readFully(actual,4096,size-4096);
                    Arrays.fill(expected,0,4096,(byte)0);
                    check(Arrays.equals(actual,expected) && in.read()==-1);
                }
                if(i==0) check(responses.crowded());
                if(i>=1) check(!responses.crowded());
            }
        } finally { for(InputStream stream:queued) stream.close(); }
        try(InputStream in=responses.open(new byte[2*size])) {
            check(responses.crowded() && in.skip(Long.MAX_VALUE)==2*size && !responses.crowded());
        }
        System.out.println("response burst, overflow, cancellation, ranges OK");
    }
}
