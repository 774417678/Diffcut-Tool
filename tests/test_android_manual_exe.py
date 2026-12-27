"""Checks for Android manual startup EXE selection and EnigmaVB overlay support."""
import os
from pathlib import Path
import subprocess
import tempfile
import unittest


ROOT = Path(__file__).resolve().parents[1]
JAVA = ROOT / 'android/app/src/main/java/io/diffcut/mobile'


class TestAndroidManualExe(unittest.TestCase):
    def test_cache_invalidation_and_evb_helpers(self):
        jdk = Path(os.environ.get('DIFFCUT_JDK', 'E:/application/Android_studio/jbr')) / 'bin'
        javac, java = (jdk / ('javac.exe' if os.name == 'nt' else 'javac'),
                       jdk / ('java.exe' if os.name == 'nt' else 'java'))
        if not javac.is_file():
            self.skipTest('Set DIFFCUT_JDK to the Android Studio JBR')
        with tempfile.TemporaryDirectory() as tmp:
            dest = Path(tmp)
            runner = dest / 'ExeProbe.java'
            runner.write_text('''package io.diffcut.mobile;
import java.io.*;
public class ExeProbe {
    static void check(boolean ok) { if (!ok) throw new AssertionError(); }
    public static void main(String[] args) throws Exception {
        byte[] plain=Aplib.decompress(new byte[]{0x41,(byte)0xC0,0x01});
        check(plain.length==1 && plain[0]=='A');
        File plainFile=new File(args[0]);
        try(FileOutputStream out=new FileOutputStream(plainFile)) { out.write(new byte[]{1,2,3}); }
        check(EvbArchive.open(plainFile)==null);
        File first=new File(plainFile.getParentFile(),"first");
        File second=new File(plainFile.getParentFile(),"second");
        byte[] a={1,2,3}, b={1,2,4};
        String firstKey=ExeCache.copyDigest(new ByteArrayInputStream(a),first);
        String secondKey=ExeCache.copyDigest(new ByteArrayInputStream(b),second);
        check(first.length()==second.length());
        check(firstKey.length()==64 && !firstKey.equals(secondKey));
        check(secondKey.equals(ExeCache.copyDigest(new ByteArrayInputStream(b),first)));
        check(java.util.Arrays.equals(b,java.nio.file.Files.readAllBytes(first.toPath())));
        check(!ExeCache.resourceKey("Aa.png").equals(ExeCache.resourceKey("BB.png")));
    }
}''', encoding='utf8')
            subprocess.run([str(javac), '-encoding', 'UTF-8', '-d', str(dest),
                            str(JAVA / 'Aplib.java'), str(JAVA / 'EvbArchive.java'), str(JAVA / 'ExeCache.java'), str(runner)], check=True)
            subprocess.run([str(java), '-cp', str(dest), 'io.diffcut.mobile.ExeProbe', str(dest / 'plain.bin')], check=True)

    def test_manual_exe_ui_and_overlay_wiring(self):
        tree = (JAVA / 'GameTree.java').read_text('utf-8')
        self.assertIn('String mountExe(String name)', tree)
        self.assertIn('overlayNode(String path)', tree)
        self.assertIn('ExeCache.copyDigest(in,temp)', tree)
        self.assertIn('new File(cache,digest)', tree)
        self.assertIn('new FileInputStream(overlayFile(node))', tree)
        self.assertIn('findExeFiles(', tree)

        main = (JAVA / 'MainActivity.java').read_text('utf-8')
        self.assertIn('选择 EnigmaVB 资源覆盖', main)
        self.assertIn('EXE 资源覆盖', main)
        self.assertIn('.putExtra("exe",entry.optString("exe",""))', main)
        self.assertIn('GameTree.findExeFiles', main)

        player = (JAVA / 'PlayerActivity.java').read_text('utf-8')
        self.assertIn('tree.mountExe(getIntent().getStringExtra("exe"));', player)
        self.assertIn('所选 EXE 未生效', player)
        self.assertIn('按自动模式启动', player)

        evb = (JAVA / 'EvbArchive.java').read_text('utf-8')
        self.assertIn('Enigma Virtual Box', evb)
        self.assertIn('Aplib.decompress', evb)


if __name__ == '__main__':
    unittest.main()
