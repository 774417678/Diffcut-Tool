package io.diffcut.mobile;

import java.util.Locale;

/** Compact sizes shown in the game library details. */
final class SizeFormat {
    private SizeFormat() { }

    static String bytes(long bytes) {
        if(bytes<0) return "未知";
        final long mb=1024L*1024, gb=1024L*mb;
        if(bytes<mb/100) return bytes==0?"0 MB":"<0.01 MB";
        return String.format(Locale.ROOT,bytes<gb?"%.2f MB":"%.2f GB",
            bytes/(double)(bytes<gb?mb:gb));
    }

    static String files(long count) {
        return String.format(Locale.ROOT,"%,d 个文件",count);
    }
}
