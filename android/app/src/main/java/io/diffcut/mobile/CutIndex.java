package io.diffcut.mobile;

import java.util.*;

/** One size group. Stable nearest-16 lookup within Hamming radius six.
 * Seven disjoint bands ensure every qualifying hash hits at least one bucket. */
final class CutIndex<T> {
    private final Map<Integer,List<Integer>> bands=new HashMap<>();
    private final List<T> entries=new ArrayList<>();
    private final List<Long> hashes=new ArrayList<>();
    private static int key(long hash,int band) {
        return band==0?(int)(hash&1023):(band<<10)|(int)((hash>>>(1+band*9))&511);
    }
    void add(long hash,T entry) {
        for(int band=0;band<7;band++)
            bands.computeIfAbsent(key(hash,band),k->new ArrayList<>()).add(entries.size());
        entries.add(entry);hashes.add(hash);
    }
    List<T> near(long hash) {
        BitSet seen=new BitSet();
        for(int band=0;band<7;band++) {
            List<Integer> bucket=bands.get(key(hash,band));
            if(bucket!=null)for(int id:bucket)seen.set(id);
        }
        // A packed key ranks Hamming distance first, insertion order second.
        long[] best=new long[16];int count=0;
        for(int i=seen.nextSetBit(0);i>=0;i=seen.nextSetBit(i+1)) {
            int distance=Long.bitCount(hashes.get(i)^hash);
            if(distance>6)continue;
            long score=((long)distance<<32)|i;
            int pos=count;
            while(pos>0 && best[pos-1]>score)pos--;
            if(pos==best.length)continue;
            if(count<best.length)count++;
            System.arraycopy(best,pos,best,pos+1,count-pos-1);
            best[pos]=score;
        }
        List<T> result=new ArrayList<>(count);
        for(int i=0;i<count;i++)result.add(entries.get((int)best[i]));
        return result;
    }
}
