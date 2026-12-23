"""Android writer -> desktop decoder."""
import os
from pathlib import Path
import random
import subprocess
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / 'app/rpg'))
import codec


class MobileEncoder(unittest.TestCase):
    def test_mobile_to_desktop(self):
        jdk = Path(os.environ.get('DIFFCUT_JDK', 'E:/application/Android_studio/jbr')) / 'bin'
        javac, java = jdk / ('javac.exe' if os.name == 'nt' else 'javac'), jdk / ('java.exe' if os.name == 'nt' else 'java')
        if not javac.is_file():
            self.skipTest('Set DIFFCUT_JDK to the Android Studio JBR')
        app = ROOT / 'android/app/src/main/java/io/diffcut/mobile'
        with tempfile.TemporaryDirectory() as tmp:
            d = Path(tmp)
            runner = d / 'Writer.java'
            runner.write_text('''package io.diffcut.mobile;
import java.io.*;
import java.nio.file.*;
import java.util.*;
public class Writer {
    static void check(boolean ok) { if(!ok)throw new AssertionError(); }
    public static void main(String[] args) throws Exception {
        byte[] base=Files.readAllBytes(Paths.get("base"));
        for(String name:args) {
            byte[] data=Files.readAllBytes(Paths.get(name));
            for(int level:new int[]{1,3,6,9}) {
                byte[] coded=CutEncoder.encode(base,data,65,67,level);
                check(Arrays.equals(data,DeltaCodec.decode(base,coded,65,67)));
                Files.write(Paths.get(name+"-"+level),coded);
            }
        }
        check(CutEncoder.hash(new byte[4],1,1)==0);
    }
}''', encoding='utf8')
            subprocess.run([javac, '-encoding','UTF-8','-d',d,app/'DeltaCodec.java',app/'CutEncoder.java',runner],check=True)
            rng = random.Random(24)
            base = rng.randbytes(65*67*4)
            (d/'base').write_bytes(base)
            edge = bytearray(base)
            edge[-4:] = b'RGB\x00'
            cases = [rng.randbytes(len(base)),bytes(edge),base]
            for i, target in enumerate(cases):
                (d/str(i)).write_bytes(target)
            subprocess.run([java,'-cp',d,'io.diffcut.mobile.Writer','0','1','2'],cwd=d,check=True)
            for i,target in enumerate(cases):
                for level in (1,3,6,9):
                    data = (d/f'{i}-{level}').read_bytes()
                    self.assertEqual(data[9],i)
                    self.assertEqual(codec.decode(base,data,65,67),target)
