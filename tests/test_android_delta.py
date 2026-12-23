"""Cross-check the Android decoder against the desktop writer, using only generated data."""
import os
from pathlib import Path
import random
import subprocess
import sys
import tempfile
import unittest

from PIL import Image

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / 'app/rpg'))
import codec


class MobileDelta(unittest.TestCase):
    def test_desktop_to_mobile(self):
        jdk = Path(os.environ.get('DIFFCUT_JDK', 'E:/application/Android_studio/jbr')) / 'bin'
        javac, java = jdk / ('javac.exe' if os.name == 'nt' else 'javac'), jdk / ('java.exe' if os.name == 'nt' else 'java')
        if not javac.is_file():
            self.skipTest('Set DIFFCUT_JDK to the Android Studio JBR')
        source = ROOT / 'android/app/src/main/java/io/diffcut/mobile/DeltaCodec.java'
        with tempfile.TemporaryDirectory() as tmp:
            d = Path(tmp)
            runner = d / 'Check.java'
            runner.write_text('''package io.diffcut.mobile;
import java.io.*;
import java.nio.file.*;
public class Check {
    public static void main(String[] args) throws Exception {
        byte[] base=Files.readAllBytes(Paths.get("base"));
        for(String name:args) {
            byte[] data=Files.readAllBytes(Paths.get(name));
            try {
                byte[] out=DeltaCodec.decode(base,data,65,67);
                if(name.startsWith("bad")) throw new AssertionError(name);
                Files.write(Paths.get(name+".png"),DeltaCodec.png(out,65,67,new byte[0],new byte[0]));
            } catch(IOException e) { if(!name.startsWith("bad")) throw e; }
        }
    }
}''', encoding='utf8')
            subprocess.run([javac, '-encoding','UTF-8','-d',d,source,runner], check=True)
            rng = random.Random(7)
            base = rng.randbytes(65*67*4)
            (d/'base').write_bytes(base)
            edge = bytearray(base)
            edge[-4:] = b'RGB\x00'
            cases = [rng.randbytes(len(base)), bytes(edge), base]
            files = []
            for mode, pixels in enumerate(cases):
                data = codec.encode(base, pixels, 65, 67)
                self.assertEqual(data[9], mode)
                for kind, payload in [('ok', data), ('bad-short', data[:-1]), ('bad-long', data+b'x'),
                                      ('bad-target', data[:76]+bytes(32)+data[108:]),
                                      ('bad-base', data[:44]+bytes(32)+data[76:]),
                                      ('bad-length', data[:28]+b'\xff'*8+data[36:])]:
                    name = kind+str(mode)
                    files.append(name)
                    (d/name).write_bytes(payload)
            subprocess.run([java,'-cp',d,'io.diffcut.mobile.Check',*files], cwd=d, check=True)
            for mode, pixels in enumerate(cases):
                with Image.open(d/f'ok{mode}.png') as png:
                    self.assertEqual(png.size,(65,67))
                    self.assertEqual(png.tobytes(),pixels)


if __name__ == '__main__':
    unittest.main()
