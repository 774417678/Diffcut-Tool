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
        try { return encode(rgba,w,h); }
        catch(LinkageError e) { return null; }
    }
    private static native byte[] encode(byte[] rgba,int w,int h);
}
