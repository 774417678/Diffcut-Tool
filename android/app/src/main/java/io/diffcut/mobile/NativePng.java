package io.diffcut.mobile;

/** Android system zlib, called once per PNG rather than once per row. */
final class NativePng {
    private static final boolean AVAILABLE;
    static {
        boolean loaded;
        try { System.loadLibrary("diffcutpng"); loaded=true; }
        catch(LinkageError | SecurityException e) { loaded=false; }
        AVAILABLE=loaded;
    }
    static boolean available() { return AVAILABLE; }
    static byte[] deflate(byte[] rgba,int w,int h) {
        return deflate(rgba,w,h,false);
    }
    static byte[] deflate(byte[] rgba,int w,int h,boolean crowded) {
        // Local-only transport. Stored DEFLATE avoids recompressing large frames
        // that the browser immediately inflates. Never used for files on disk.
        try { return encodeLocal(rgba,w,h,!crowded && rgba.length>=128*1024 && rgba.length<(8<<20)); }
        catch(LinkageError e) { return null; }
    }
    static native byte[] encodeLocal(byte[] rgba,int w,int h,boolean store);
}
