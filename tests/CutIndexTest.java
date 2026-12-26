package io.diffcut.mobile;
import java.util.*;

public class CutIndexTest {
    public static void main(String[] args) {
        Random r=new Random(517);
        CutIndex<Integer> index=new CutIndex<>();
        List<Long> values=new ArrayList<>();
        for(int i=0;i<5000;i++) {
            long value=i%2==0?r.nextLong():r.nextInt(4096);
            values.add(value);index.add(value,i);
        }
        for(int i=0;i<400;i++) {
            long value=values.get(i);
            for(int j=0;j<i%8;j++)value^=1L<<r.nextInt(64);
            final long query=value;
            List<Integer> expected=new ArrayList<>();
            for(int k=0;k<values.size();k++)if(Long.bitCount(values.get(k)^query)<=6)expected.add(k);
            expected.sort(Comparator.comparingInt(k->Long.bitCount(values.get(k)^query)));
            if(!expected.subList(0,Math.min(16,expected.size())).equals(index.near(query)))throw new AssertionError(i);
        }
        System.out.println("Candidate index matches stable brute force");
    }
}
