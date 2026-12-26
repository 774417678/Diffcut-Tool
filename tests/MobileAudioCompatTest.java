package io.diffcut.mobile;

import java.nio.charset.StandardCharsets;

public final class MobileAudioCompatTest {
    static void check(boolean ok) { if(!ok) throw new AssertionError(); }
    public static void main(String[] args) throws Exception {
        String lookup="buffer._url.match(/([^/]+)\\.ogg$/)[1]";
        String js="// Hshan.ParallelBgs 音声\nAudioManager.findPlayingBgsIndex = function(buffer) { var bufferName="+lookup+"; if (!bufferName) return false; return bufferName; };";
        for(String s:new String[]{js.replace("Hshan.","Another."),js+lookup,js.replace("if (!bufferName) return false;",""),js.replace(lookup,"null")}) {
            byte[] input=s.getBytes(StandardCharsets.UTF_8);
            check(MobileAudioCompat.parallelBgs(input)==input);
        }
        byte[] patched=MobileAudioCompat.parallelBgs(js.getBytes(StandardCharsets.UTF_8));
        check(new String(patched,StandardCharsets.UTF_8).contains("音声"));
        System.out.println("const AudioManager={};");
        System.out.write(patched);
        System.out.println("\nconst match=url=>AudioManager.findPlayingBgsIndex({_url:url});");
        System.out.println("for(const url of ['a/music.ogg','a/music.m4a','a/music.M4A?t=123','a/music.OGG#loop']) if(match(url)!=='music') throw Error(url);");
        System.out.println("for(const url of ['','a/sound.wav','a/music.m4ax']) if(match(url)!==false) throw Error(url);");
    }
}
