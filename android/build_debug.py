"""Debug build using JDK 17+, SDK 34, NDK and pinned libwebp (Windows)."""
import os
from pathlib import Path
import subprocess
import tempfile
from zipfile import ZipFile

HERE = Path(__file__).resolve().parent
SRC = HERE / 'app/src/main'
SDK = Path(os.environ.get('ANDROID_HOME', 'E:/application/Android_SDK'))
JDK = Path(os.environ.get('DIFFCUT_JDK', 'E:/application/Android_studio/jbr')) / 'bin'
TOOLS = SDK / 'build-tools/34.0.0'
ANDROID = SDK / 'platforms/android-34/android.jar'
KEY = Path.home() / '.android/debug.keystore'
OUT = HERE / 'app/build/Diffcut-Android-v0.4.5-debug.apk'


def run(*args):
    subprocess.run([str(a) for a in args], check=True)


def build(cut=False):
    src = HERE / 'cut/src/main' if cut else SRC
    out = HERE / 'cut/build/Diffcut-RPG-Cut.apk' if cut else OUT
    out.parent.mkdir(parents=True,exist_ok=True)
    if not KEY.is_file():
        raise FileNotFoundError('Create a standard Android debug keystore via Android Studio first')
    with tempfile.TemporaryDirectory() as temp:
        d = Path(temp)
        classes = d / 'classes'
        classes.mkdir()
        # Windows aapt2 does not consistently accept Unicode checkout paths.
        import shutil
        shutil.copytree(SRC/'res', d/'res')
        shutil.copyfile(src/'AndroidManifest.xml',d/'AndroidManifest.xml')
        shutil.copytree(src/'assets',d/'assets')
        run(TOOLS/'aapt2.exe', 'compile', '--dir', d/'res', '-o', d/'res.zip')
        run(TOOLS/'aapt2.exe', 'link', '-I', ANDROID, '--manifest', d/'AndroidManifest.xml',
            '-A',d/'assets','-o', d/'raw.apk', d/'res.zip')
        run(JDK/'javac.exe', '-encoding','UTF-8', '--release','8','-classpath',ANDROID,
            '-d',classes,*sorted((src/'java').rglob('*.java')),
            *([SRC/'java/io/diffcut/mobile/DeltaCodec.java'] if cut else []))
        run(JDK/'jar.exe', 'cf', d/'classes.jar','-C',classes,'.')
        run(JDK/'java.exe','-cp',SDK/'build-tools/37.0.0/lib/d8.jar','com.android.tools.r8.D8','--min-api',26,
            '--lib',ANDROID,'--output',d,d/'classes.jar')
        with ZipFile(d/'raw.apk','a') as apk:
            apk.write(d/'classes.dex','classes.dex')
            if cut:
                from build_native import build as native
                for name, data in native(SDK,HERE):
                    apk.writestr(name,data,compress_type=8)
        run(TOOLS/'zipalign.exe','-f',4,d/'raw.apk',d/'aligned.apk')
        signer = (JDK/'java.exe','-jar',TOOLS/'lib/apksigner.jar')
        run(*signer,'sign','--ks',KEY,'--ks-key-alias','androiddebugkey','--ks-pass','pass:android',
            '--key-pass','pass:android','--out',out,d/'aligned.apk')
        run(*signer,'verify','--verbose',out)
    print(out, out.stat().st_size)


if __name__ == '__main__':
    build()
    build(True)
