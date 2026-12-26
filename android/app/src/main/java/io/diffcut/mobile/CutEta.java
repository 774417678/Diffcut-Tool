package io.diffcut.mobile;

import java.util.Locale;

/** Pure progress/ETA math, kept free of Android types for JVM tests. */
final class CutEta {
    private CutEta() { }

    /** Estimated remaining time from completed steps and elapsed time; -1 when unknown. */
    static long remainingMillis(int completed,int total,long elapsedMillis) {
        if(completed<0 || total<=0) return -1;
        if(completed>=total) return 0;
        if(completed==0 || elapsedMillis<=0) return -1;
        double remaining=(double)elapsedMillis*(total-completed)/completed;
        if(remaining<=0) return 0;
        return remaining>=Long.MAX_VALUE/2?Long.MAX_VALUE/2:Math.round(remaining);
    }

    static String clock(long millis) {
        if(millis<0) return "--:--";
        long seconds=millis/1000;
        long hours=seconds/3600, minutes=(seconds%3600)/60, secs=seconds%60;
        return hours>0?String.format(Locale.ROOT,"%d:%02d:%02d",hours,minutes,secs)
            :String.format(Locale.ROOT,"%d:%02d",minutes,secs);
    }
}
