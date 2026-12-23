"""Cross-check the Android decoder against the desktop writer, using only generated data."""
import os
from pathlib import Path
import random
import subprocess
import sys
import tempfile
import struct
import zlib
import unittest

from PIL import Image

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / 'app/rpg'))
import codec


class MobileDelta(unittest.TestCase):
    def test_reconstruction_workers(self):
        jdk = Path(os.environ.get('DIFFCUT_JDK', 'E:/application/Android_studio/jbr')) / 'bin'
        if not (jdk / 'javac.exe').is_file():
            self.skipTest('Set DIFFCUT_JDK to the Android Studio JBR')
        source = ROOT / 'android/app/src/main/java/io/diffcut/mobile/DeltaWork.java'
        with tempfile.TemporaryDirectory() as tmp:
            subprocess.run([jdk/'javac.exe','-d',tmp,source,ROOT/'tests/DeltaWorkProbe.java'],check=True)
            subprocess.run([jdk/'java.exe','-cp',tmp,'io.diffcut.mobile.DeltaWorkProbe'],check=True,timeout=20)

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
import java.util.Arrays;
public class Check {
    public static void main(String[] args) throws Exception {
        DeltaCodec.Base base=new DeltaCodec.Base(Files.readAllBytes(Paths.get("base")));
        byte[] prefix=new byte[32]; Arrays.fill(prefix,(byte)0x61);
        byte[] color=Files.readAllBytes(Paths.get("color"));
        for(String name:args) {
            byte[] data=Files.readAllBytes(Paths.get(name));
            try {
                byte[] out=DeltaCodec.decode(base,data,65,67);
                if(name.startsWith("bad")) throw new AssertionError(name);
                Files.write(Paths.get(name+".png"),DeltaCodec.png(out,65,67,new byte[0],new byte[0]));
                Files.write(Paths.get(name+".wrapped"),DeltaCodec.packPng(Files.readAllBytes(Paths.get(name+".idat")),65,67,color,prefix));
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
            chunk = b'sRGB\x00'
            (d/'color').write_bytes(struct.pack('>I',1)+chunk+struct.pack('>I',zlib.crc32(chunk)))
            files = []
            for mode, pixels in enumerate(cases):
                data = codec.encode(base, pixels, 65, 67)
                self.assertEqual(data[9], mode)
                stride = 65 * 4
                (d/f'ok{mode}.idat').write_bytes(zlib.compress(b''.join(b'\x00'+pixels[i:i+stride] for i in range(0,len(pixels),stride)),1))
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
                wrapped = (d/f'ok{mode}.wrapped').read_bytes()
                self.assertEqual(wrapped[:32],b'a'*32)
                import io
                with Image.open(io.BytesIO(b'\x89PNG\r\n\x1a\n\x00\x00\x00\x0dIHDR'+wrapped[32:])) as png:
                    self.assertEqual(png.info['srgb'],0)
                    self.assertEqual(png.tobytes(),pixels)


if __name__ == '__main__':
    unittest.main()
