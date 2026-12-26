package io.diffcut.mobile;

import java.nio.charset.StandardCharsets;

/** Only the Hshan implementation assumes every buffer ends in a literal .ogg. */
final class MobileAudioCompat {
    private static final String LOOKUP="buffer._url.match(/([^/]+)\\.ogg$/)[1]";
    private static final String MOBILE="(buffer._url.match(/([^/?#]+)\\.(?:ogg|m4a)(?:[?#].*)?$/i)||[])[1]";
    static byte[] parallelBgs(byte[] source) {
        String js=new String(source,StandardCharsets.ISO_8859_1);
        int at=js.indexOf(LOOKUP);
        if(at<0 || at!=js.lastIndexOf(LOOKUP) || !js.contains("Hshan.ParallelBgs") ||
           !js.contains("AudioManager.findPlayingBgsIndex") || !js.contains("if (!bufferName) return false;"))return source;
        return js.replace(LOOKUP,MOBILE).getBytes(StandardCharsets.ISO_8859_1);
    }
}
