"""Android writer -> desktop decoder, plus bounded plugin download transport tests."""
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
    def test_mobile_to_desktop_and_downloader(self):
        jdk = Path(os.environ.get('DIFFCUT_JDK', 'E:/application/Android_studio/jbr')) / 'bin'
        if not (jdk / 'javac.exe').is_file():
            self.skipTest('Set DIFFCUT_JDK to the Android Studio JBR')
        app = ROOT / 'android/app/src/main/java/io/diffcut/mobile'
        plugin = ROOT / 'android/cut/src/main/java/io/diffcut/mobile'
        with tempfile.TemporaryDirectory() as tmp:
            d = Path(tmp)
            runner = d / 'Writer.java'
            runner.write_text('''package io.diffcut.mobile;
import java.io.*;
import java.nio.file.*;
import java.util.*;
import java.net.URL;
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
        check(PluginDownload.URLS.length==2);
        for(int i=0;i<2;i++)check(PluginDownload.allowed(new URL(PluginDownload.URLS[i]),i));
        check(!PluginDownload.allowed(new URL(PluginDownload.URLS[1]),0));
        for(String u:new String[]{"http://github.com/x","https://github.com.other.test/", "https://evil@github.com/", "https://github.com:8443/"})
            check(!PluginDownload.allowed(new URL(u),1));
        for(int n:new int[]{-1,0,1,base.length,base.length+1,PluginDownload.MAX+1}) {
            ByteArrayOutputStream out=new ByteArrayOutputStream();
            try {
                PluginDownload.copy(new ByteArrayInputStream(base),out,n,0,(route,pos,size)->{});
                check((n==-1||n==base.length) && Arrays.equals(base,out.toByteArray()));
            } catch(IOException e) {check(n!=-1 && n!=base.length);}
        }
    }
}''', encoding='utf8')
            subprocess.run([jdk/'javac.exe', '-encoding','UTF-8','-d',d,app/'DeltaCodec.java',app/'PluginDownload.java',plugin/'CutEncoder.java',runner],check=True)
            rng = random.Random(24)
            base = rng.randbytes(65*67*4)
            (d/'base').write_bytes(base)
            edge = bytearray(base)
            edge[-4:] = b'RGB\x00'
            cases = [rng.randbytes(len(base)),bytes(edge),base]
            for i, target in enumerate(cases):
                (d/str(i)).write_bytes(target)
            subprocess.run([jdk/'java.exe','-cp',d,'io.diffcut.mobile.Writer','0','1','2'],cwd=d,check=True)
            for i,target in enumerate(cases):
                for level in (1,3,6,9):
                    data = (d/f'{i}-{level}').read_bytes()
                    self.assertEqual(data[9],i)
                    self.assertEqual(codec.decode(base,data,65,67),target)
