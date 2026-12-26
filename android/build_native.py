"""Build the native libraries bundled in the app (same CMake targets as Gradle)."""
import os
from pathlib import Path
import shutil
import subprocess
import tempfile


def build(sdk, here, abis=('arm64-v8a', 'armeabi-v7a', 'x86_64', 'x86')):
    cmake = sdk / 'cmake/3.22.1/bin'
    configure = os.environ.get('DIFFCUT_CMAKE', cmake / ('cmake.exe' if os.name == 'nt' else 'cmake'))
    ndk = sdk / 'ndk/25.1.8937393'
    windows = os.name == 'nt'
    exe = '.exe' if windows else ''
    host = 'windows-x86_64' if windows else 'linux-x86_64'
    archive = os.environ.get('DIFFCUT_WEBP_ARCHIVE')
    deps = Path.home() / '.cache/diffcut-android/webp-1.6.0'
    with tempfile.TemporaryDirectory() as tmp:
        src = Path(tmp) / 'jni'
        shutil.copytree(here / 'app/src/main/cpp', src)
        for abi in abis:
            dest = deps / abi
            dest.mkdir(parents=True, exist_ok=True)
            flags = ['-DFETCHCONTENT_BASE_DIR=' + dest.as_posix()]
            if archive:
                flags.append('-DWEBP_ARCHIVE=' + Path(archive).resolve().as_posix())
            # Cache fetched archive and its unpacked source, not CMake's absolute temp paths.
            b = Path(tmp) / abi
            subprocess.run([configure, '-S', src, '-B', b, '-G', 'Ninja',
                            '-DCMAKE_MAKE_PROGRAM=' + (cmake / ('ninja' + exe)).as_posix(),
                            '-DCMAKE_TOOLCHAIN_FILE=' + (ndk / 'build/cmake/android.toolchain.cmake').as_posix(),
                            '-DCMAKE_BUILD_TYPE=Release', '-DANDROID_PLATFORM=android-26',
                            '-DANDROID_ABI=' + abi, '-DANDROID_STL=c++_static', *flags], check=True)
            subprocess.run([configure, '--build', b, '--target', 'cutwebp', 'diffcutpng', '-j', '7'], check=True)
            for target in ('cutwebp', 'diffcutpng'):
                lib = b / ('lib' + target + '.so')
                subprocess.run([ndk / 'toolchains/llvm/prebuilt' / host / 'bin' / ('llvm-strip' + exe), lib], check=True)
                yield 'lib/' + abi + '/lib' + target + '.so', lib.read_bytes()


if __name__ == '__main__':
    here = Path(__file__).resolve().parent
    sdk = Path(os.environ.get('ANDROID_HOME') or os.environ['ANDROID_SDK_ROOT'])
    for name, data in build(sdk, here, ('arm64-v8a',)):
        dest = here / 'app/build/local-libs' / Path(name).relative_to('lib')
        dest.parent.mkdir(parents=True, exist_ok=True)
        dest.write_bytes(data)
