package io.diffcut.mobile;

import java.util.*;
import java.util.regex.Pattern;

/** Omit the recognized Windows host from an Android-only copy, never the input. */
final class DesktopRuntime {
    private static final Set<String> REQUIRED=new HashSet<>(Arrays.asList(
        "nw.dll","nw_elf.dll","node.dll","ffmpeg.dll","icudtl.dat","resources.pak"));
    private static final Set<String> HOST=new HashSet<>(Arrays.asList(
        "game.exe","nw.exe","notification_helper.exe","d3dcompiler_47.dll","libegl.dll","libglesv2.dll",
        "v8_context_snapshot.bin","snapshot_blob.bin","natives_blob.bin","nw_100_percent.pak","nw_200_percent.pak"));
    private static final Pattern PART=Pattern.compile("locales/[a-z0-9_-]+\\.pak(?:\\.info)?|swiftshader/lib(?:egl|glesv2)\\.dll");
    static boolean standard(Set<String> names) {
        return names.containsAll(REQUIRED) && (names.contains("game.exe")^names.contains("nw.exe"))
            && !names.contains("package.nw") && !names.contains("game.exe.manifest") && !names.contains("nw.exe.manifest");
    }
    static boolean omit(String path) {
        String p=path.toLowerCase(Locale.ROOT);
        return REQUIRED.contains(p)||HOST.contains(p)||PART.matcher(p).matches();
    }
}
