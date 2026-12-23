"""Build the exact lossless WebP encoder (same CMake target as Gradle)."""
import os
from pathlib import Path
import shutil
import subprocess
import tempfile


def build(sdk, here, cut=True):
    cmake = sdk / 'cmake/3.22.1/bin'
    ndk = sdk / 'ndk/25.1.8937393'
    archive = os.environ.get('DIFFCUT_WEBP_ARCHIVE')
    deps = Path.home() / '.cache/diffcut-android/webp-1.6.0'
    with tempfile.TemporaryDirectory() as tmp:
        src = Path(tmp) / 'jni'
        module, target = ('cut', 'cutwebp') if cut else ('app', 'diffcutpng')
        shutil.copytree(here/module/'src/main/cpp',src)
        abis = ('arm64-v8a', 'armeabi-v7a', 'x86_64')
        for abi in abis if cut else (*abis, 'x86'):
            flags = []
            if cut:
                dest = deps / abi
                dest.mkdir(parents=True,exist_ok=True)
                flags.append('-DFETCHCONTENT_BASE_DIR='+dest.as_posix())
                if archive:
                    flags.append('-DWEBP_ARCHIVE='+Path(archive).resolve().as_posix())
            # Cache fetched archive and its unpacked source, not CMake's absolute temp paths.
            b = Path(tmp) / abi
            subprocess.run([cmake/'cmake.exe','-S',src,'-B',b,'-G','Ninja',
                            '-DCMAKE_MAKE_PROGRAM='+(cmake/'ninja.exe').as_posix(),
                            '-DCMAKE_TOOLCHAIN_FILE='+(ndk/'build/cmake/android.toolchain.cmake').as_posix(),
                            '-DCMAKE_BUILD_TYPE=Release','-DANDROID_PLATFORM=android-26',
                            '-DANDROID_ABI='+abi,'-DANDROID_STL=c++_static',*flags],check=True)
            subprocess.run([cmake/'cmake.exe','--build',b,'--target',target,'-j','7'],check=True)
            lib=b/f'lib{target}.so'
            subprocess.run([ndk/'toolchains/llvm/prebuilt/windows-x86_64/bin/llvm-strip.exe',lib],check=True)
            yield 'lib/'+abi+'/'+lib.name,lib.read_bytes()
