"""Debug build on Linux using JDK 17+, SDK 34 and the NDK."""
import os
import re
import shutil
import subprocess
import tempfile
from pathlib import Path
from zipfile import ZipFile

HERE = Path(__file__).resolve().parent
SRC = HERE / 'app/src/main'
SDK = Path(os.environ.get('ANDROID_HOME') or os.environ.get('ANDROID_SDK_ROOT') or Path.home() / 'Android/Sdk')
JDK = Path(os.environ.get('DIFFCUT_JDK') or os.environ.get('JAVA_HOME') or '')
BIN = JDK / 'bin'
ANDROID = SDK / 'platforms/android-34/android.jar'
KEY = Path(os.environ.get('DIFFCUT_KEYSTORE') or Path.home() / '.android/debug.keystore')
KEY_ALIAS = os.environ.get('DIFFCUT_KEY_ALIAS', 'androiddebugkey')
STORE_PASSWORD = os.environ.get('DIFFCUT_KEYSTORE_PASSWORD', 'android')
KEY_PASSWORD = os.environ.get('DIFFCUT_KEY_PASSWORD', STORE_PASSWORD)
VERSION = re.search(r'android:versionName="([^"]+)"', (SRC / 'AndroidManifest.xml').read_text('utf-8')).group(1)
OUT = HERE / 'app/build' / ('Diffcut-Android-v%s-debug.apk' % VERSION)


def run(*args):
    subprocess.run([str(a) for a in args], check=True)


def find(name):
    for folder in (BIN, None):
        path = shutil.which(name) if folder is None else folder / name
        if path and Path(path).is_file():
            return Path(path)
    raise FileNotFoundError('缺少 %s；请安装 JDK 17+ 或 Android SDK build-tools' % name)


def build_tools():
    root = SDK / 'build-tools'
    if not root.is_dir():
        raise FileNotFoundError('缺少 build-tools：%s' % root)
    def key(path):
        return [int(part) if part.isdigit() else -1 for part in re.split(r'[.-]', path.name)]
    for version in sorted((p for p in root.iterdir() if p.is_dir()), key=key, reverse=True):
        if all((version / name).is_file() for name in ('aapt2', 'zipalign', 'apksigner')):
            return version
    raise FileNotFoundError('build-tools 中没有 aapt2/zipalign/apksigner：%s' % root)


def keystore():
    if KEY.is_file():
        return
    KEY.parent.mkdir(parents=True, exist_ok=True)
    run(find('keytool'), '-genkeypair', '-keystore', KEY, '-storetype', 'PKCS12',
        '-storepass', STORE_PASSWORD, '-keypass', KEY_PASSWORD, '-alias', KEY_ALIAS,
        '-keyalg', 'RSA', '-keysize', '2048', '-validity', '10000',
        '-dname', 'CN=Android Debug,O=Android,C=US')


def native_libraries():
    if os.environ.get('DIFFCUT_SKIP_NATIVE') == '1':
        print('警告：跳过原生库（WebP 编码器与 PNG 压缩）')
        return []
    from build_native import build as native
    return list(native(SDK, HERE))


def build():
    if not ANDROID.is_file():
        raise SystemExit('缺少 Android SDK 34：%s' % ANDROID)
    if not (BIN / 'javac').is_file():
        raise SystemExit('缺少 JDK 17+：设置 DIFFCUT_JDK 或 JAVA_HOME')
    os.environ['PATH'] = str(BIN) + os.pathsep + os.environ.get('PATH', '')
    tools = build_tools()
    aapt2, zipalign, apksigner = (tools / name for name in ('aapt2', 'zipalign', 'apksigner'))
    keystore()
    libs = native_libraries()
    out = OUT
    out.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory() as temp:
        d = Path(temp)
        classes = d / 'classes'
        classes.mkdir()
        classpath = str(ANDROID)
        shutil.copytree(SRC / 'res', d / 'res')
        shutil.copyfile(SRC / 'AndroidManifest.xml', d / 'AndroidManifest.xml')
        shutil.copytree(SRC / 'assets', d / 'assets')
        run(aapt2, 'compile', '--dir', d / 'res', '-o', d / 'res.zip')
        run(aapt2, 'link', '-I', ANDROID, '--manifest', d / 'AndroidManifest.xml',
            '-A', d / 'assets', '-o', d / 'raw.apk', d / 'res.zip')
        run(BIN / 'javac', '-encoding', 'UTF-8', '--release', '8', '-classpath', classpath,
            '-d', classes, *sorted((SRC / 'java').rglob('*.java')))
        run(BIN / 'jar', 'cf', d / 'classes.jar', '-C', classes, '.')
        d8 = tools / 'd8'
        if d8.is_file():
            run(d8, '--min-api', 26, '--lib', ANDROID, '--output', d, d / 'classes.jar')
        else:
            run(BIN / 'java', '-cp', tools / 'lib/d8.jar', 'com.android.tools.r8.D8',
                '--min-api', 26, '--lib', ANDROID, '--output', d, d / 'classes.jar')
        with ZipFile(d / 'raw.apk', 'a') as apk:
            for dex in sorted(d.glob('classes*.dex')):
                apk.write(dex, dex.name)
            for name, data in libs:
                apk.writestr(name, data, compress_type=8)
        run(zipalign, '-f', '-p', 4, d / 'raw.apk', d / 'aligned.apk')
        signer = (apksigner,) if apksigner.is_file() else (BIN / 'java', '-jar', tools / 'lib/apksigner.jar')
        run(*signer, 'sign', '--ks', KEY, '--ks-key-alias', KEY_ALIAS,
            '--ks-pass', 'pass:' + STORE_PASSWORD, '--key-pass', 'pass:' + KEY_PASSWORD,
            '--out', out, d / 'aligned.apk')
        run(*signer, 'verify', '--verbose', out)
    print(out, out.stat().st_size)


if __name__ == '__main__':
    build()
