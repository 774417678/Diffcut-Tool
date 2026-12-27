"""JVM/static checks for the in-app crop window, ETA and library size labels."""
import os
from pathlib import Path
import subprocess
import tempfile
import unittest


ROOT = Path(__file__).resolve().parents[1]
JAVA = ROOT / 'android/app/src/main/java/io/diffcut/mobile'


class TestAndroidCutWindow(unittest.TestCase):
    def test_progress_and_size_helpers(self):
        jdk = Path(os.environ.get('DIFFCUT_JDK', 'E:/application/Android_studio/jbr')) / 'bin'
        javac, java = (jdk / ('javac.exe' if os.name == 'nt' else 'javac'),
                       jdk / ('java.exe' if os.name == 'nt' else 'java'))
        if not javac.is_file():
            self.skipTest('Set DIFFCUT_JDK to the Android Studio JBR')
        with tempfile.TemporaryDirectory() as tmp:
            dest = Path(tmp)
            runner = dest / 'CutWindowProbe.java'
            runner.write_text('''package io.diffcut.mobile;
public class CutWindowProbe {
    static void check(boolean ok) { if (!ok) throw new AssertionError(); }
    public static void main(String[] args) {
        check(CutEta.remainingMillis(0, 10, 5000) == -1);
        check(CutEta.remainingMillis(5, 0, 5000) == -1);
        check(CutEta.remainingMillis(5, 10, 10000) == 10000);
        check(CutEta.remainingMillis(10, 10, 99999) == 0);
        check(CutEta.remainingMillis(20, 10, 99999) == 0);
        check(CutEta.clock(-1).equals("--:--"));
        check(CutEta.clock(0).equals("0:00"));
        check(CutEta.clock(61000).equals("1:01"));
        check(CutEta.clock(3661000).equals("1:01:01"));
        check(SizeFormat.bytes(0).equals("0 MB"));
        check(SizeFormat.bytes(1024).equals("<0.01 MB"));
        check(SizeFormat.bytes(1048576).equals("1.00 MB"));
        check(SizeFormat.bytes(1572864).equals("1.50 MB"));
        check(SizeFormat.bytes(1073741824L).equals("1.00 GB"));
        check(SizeFormat.files(1234).equals("1,234 个文件"));
    }
}''', encoding='utf8')
            subprocess.run([str(javac), '-encoding', 'UTF-8', '-d', str(dest),
                            str(JAVA / 'CutEta.java'), str(JAVA / 'SizeFormat.java'), str(runner)], check=True)
            subprocess.run([str(java), '-cp', str(dest), 'io.diffcut.mobile.CutWindowProbe'], check=True)

    def test_crop_runs_in_overlay_service_not_activity(self):
        manifest = (ROOT / 'android/app/src/main/AndroidManifest.xml').read_text('utf-8')
        self.assertIn('android:process=":cut"', manifest)
        self.assertIn('android:foregroundServiceType="dataSync"', manifest)
        self.assertIn('android.permission.FOREGROUND_SERVICE_DATA_SYNC', manifest)
        self.assertNotIn('CutActivity', manifest)
        self.assertFalse((JAVA / 'CutActivity.java').exists())

        window = (JAVA / 'CutWindow.java').read_text('utf-8')
        self.assertIn('final class CutWindow extends LinearLayout', window)
        self.assertIn('void attach(FrameLayout parent)', window)
        self.assertIn('CutEta.remainingMillis', window)
        self.assertIn('预计剩余', window)
        self.assertIn('已用', window)

        main = (JAVA / 'MainActivity.java').read_text('utf-8')
        self.assertIn('private FrameLayout root;', main)
        self.assertIn('window.attach(root);', main)
        self.assertIn('大小   ', main)
        self.assertIn('SizeFormat.bytes', main)
        self.assertIn('GameTree.SizeStats', main)

        service = (JAVA / 'CutService.java').read_text('utf-8')
        self.assertIn('host.startForegroundService', window)
        self.assertIn('startForeground(NOTIFICATION', service)
        self.assertIn('stopForeground(STOP_FOREGROUND_REMOVE)', service)
        self.assertIn('CutJob.cleanAbandoned', service)
        self.assertIn('cutWindow.reconnect(cutService)', main)
        self.assertIn('onBindingDied', main)

        tree = (JAVA / 'GameTree.java').read_text('utf-8')
        self.assertIn('SizeStats sizeStats()', tree)


if __name__ == '__main__':
    unittest.main()
