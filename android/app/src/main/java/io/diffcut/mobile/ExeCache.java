package io.diffcut.mobile;

import java.io.*;
import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.security.NoSuchAlgorithmException;

/** Treat SAF metadata as advisory: equal length and timestamps do not prove equal bytes. */
final class ExeCache {
    private ExeCache() { }

    static String copyDigest(InputStream in, File destination) throws IOException {
        MessageDigest digest=sha256();
        try(OutputStream out=new FileOutputStream(destination)) {
            byte[] buffer=new byte[65536];
            for(int n;(n=in.read(buffer))!=-1;) {
                out.write(buffer,0,n);
                digest.update(buffer,0,n);
            }
        }
        return hex(digest.digest());
    }

    static String resourceKey(String path) {
        return hex(sha256().digest(path.getBytes(StandardCharsets.UTF_8)));
    }

    private static MessageDigest sha256() {
        try { return MessageDigest.getInstance("SHA-256"); }
        catch(NoSuchAlgorithmException e) { throw new AssertionError(e); }
    }

    private static String hex(byte[] bytes) {
        final char[] alphabet="0123456789abcdef".toCharArray();
        char[] key=new char[bytes.length*2];
        for(int i=0;i<bytes.length;i++) {
            int value=bytes[i]&255;
            key[i*2]=alphabet[value>>>4];
            key[i*2+1]=alphabet[value&15];
        }
        return new String(key);
    }
}
