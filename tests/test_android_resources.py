"""JVM tests for Android-only runtime selection and exact ICC round-trip."""
from pathlib import Path
from PIL import Image, ImageCms
import os
import subprocess
import tempfile
import unittest
import zlib
import struct


class TestMobileResources(unittest.TestCase):
    def test_response_budget_and_mobile_audio(self):
        jdk = Path(os.environ.get('DIFFCUT_JDK','E:/application/Android_studio/jbr'))/'bin'
        javac, java = (jdk / (name+'.exe' if os.name=='nt' else name) for name in ('javac','java'))
        if not javac.is_file():
            self.skipTest('Set DIFFCUT_JDK to the Android Studio JBR')
        tests = Path(__file__).resolve().parent
        src = tests.parent / 'android/app/src/main/java/io/diffcut/mobile'
        with tempfile.TemporaryDirectory() as tmp:
            subprocess.run([javac, '-encoding', 'UTF-8', '-d', tmp, src/'FrameResponses.java',
                            src/'MobileAudioCompat.java', tests/'FrameResponsesTest.java',
                            tests/'MobileAudioCompatTest.java'], check=True)
            subprocess.run([java, '-Xmx16m', '-Djava.io.tmpdir='+tmp, '-cp', tmp,
                            'io.diffcut.mobile.FrameResponsesTest'], check=True, timeout=25)
            self.assertEqual(list(Path(tmp).glob('dt-frame-*')), [])
            js = subprocess.check_output([java, '-cp', tmp, 'io.diffcut.mobile.MobileAudioCompatTest'])
            subprocess.run(['node','-'],input=js,check=True,timeout=10)

    def test_runtime_and_color(self):
        jdk = Path(os.environ.get('DIFFCUT_JDK','E:/application/Android_studio/jbr'))/'bin'
        javac, java = jdk / ('javac.exe' if os.name == 'nt' else 'javac'), jdk / ('java.exe' if os.name == 'nt' else 'java')
        if not javac.is_file():
            self.skipTest('Set DIFFCUT_JDK to the Android Studio JBR')
        src = Path(__file__).resolve().parents[1]/'android/app/src/main/java/io/diffcut/mobile'
        with tempfile.TemporaryDirectory() as tmp:
            dest=Path(tmp)
            icc=ImageCms.ImageCmsProfile(ImageCms.createProfile('sRGB')).tobytes()
            chunk=b'profile\0\0'+zlib.compress(icc)
            (dest/'color').write_bytes(struct.pack('>I',len(chunk))+b'iCCP'+chunk+struct.pack('>I',zlib.crc32(b'iCCP'+chunk)))
            image=Image.new('RGBA',(125,59),(1,2,3,255))
            image.putpixel((3,5),(7,10,70,0))
            image.save(dest/'test.webp',lossless=True,exact=True)
            runner=dest/'Probe.java'
            runner.write_text('''package io.diffcut.mobile;
import java.nio.file.*;
import java.util.*;
public class Probe {
    static void check(boolean ok) {if(!ok)throw new AssertionError();}
    public static void main(String[] args)throws Exception {
        Set<String> names=new HashSet<>(Arrays.asList("nw.dll","nw_elf.dll","node.dll","ffmpeg.dll","icudtl.dat","resources.pak","game.exe"));
        check(DesktopRuntime.standard(names));names.add("package.nw");check(!DesktopRuntime.standard(names));
        for(String path:new String[]{"Game.exe","libEGL.dll","locales/zh-CN.pak.info","swiftshader/libGLESv2.dll"})check(DesktopRuntime.omit(path));
        for(String path:new String[]{"img/nw.dll","game.exe.bak","save/Game.exe","locales/custom.txt","swiftshader/plugin.dll","other.exe","music.pak"})check(!DesktopRuntime.omit(path));
        byte[] data=Files.readAllBytes(Paths.get("test.webp")),color=Files.readAllBytes(Paths.get("color"));
        byte[] icc=WebpColor.fromPng(color);check(icc!=null);
        Files.write(Paths.get("with.webp"),WebpColor.attach(data,icc,125,59));
        check(WebpColor.fromPng(new byte[0]).length==0);
        color[20]^=1;check(WebpColor.fromPng(color)==null);
        check(WebpColor.fromPng(new byte[12])==null);
    }
}''',encoding='utf8')
            subprocess.run([javac,'-encoding','UTF-8','-d',dest,src/'DesktopRuntime.java',src/'WebpColor.java',runner],check=True)
            subprocess.run([java,'-cp',dest,'io.diffcut.mobile.Probe'],cwd=dest,check=True,timeout=10)
            with Image.open(dest/'with.webp') as restored:
                self.assertEqual(icc,restored.info['icc_profile'])
                self.assertEqual(image.tobytes(),restored.convert('RGBA').tobytes())
