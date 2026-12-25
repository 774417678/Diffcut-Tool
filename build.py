import os
import argparse
import hashlib
import tarfile
import urllib.request
import shutil
import tempfile
import subprocess
import sys
from pathlib import Path
from PIL import Image, ImageDraw

root = Path(__file__).resolve().parent
parser = argparse.ArgumentParser()
parser.add_argument('--diff-only', action='store_true')
parser.add_argument('--png-addon-only', type=Path, metavar='OUTPUT', help='Build only the Windows x64 PNG addon')
opts = parser.parse_args()


def build_native(output, source, libraries=()):
    if os.name != 'nt':
        raise SystemExit('The Windows PNG addon must be built on Windows.')
    compiler = shutil.which(os.environ.get('DCTOOL_CXX', 'g++'))
    if not compiler:
        raise SystemExit('Install WinLibs x86_64 MinGW-w64 g++, or set DCTOOL_CXX to its path.')
    target = subprocess.check_output([compiler, '-dumpmachine'], text=True).strip()
    if target != 'x86_64-w64-mingw32':
        raise SystemExit(f'Expected x86_64-w64-mingw32 compiler, got {target!r}.')
    output = output.resolve()
    output.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix='dctool-png-') as tmp:
        # Use ASCII relative arguments so the MinGW linker also works when the
        # source tree or output directory has non-ASCII path components.
        stage = Path(tmp)
        if source == 'png-addon.cpp':
            # Source build only. No network operations or extra DLLs at runtime.
            archive = stage/'libdeflate.tar.gz'
            local = os.environ.get('DCTOOL_LIBDEFLATE_ARCHIVE')
            if local:
                shutil.copyfile(local, archive)
            else:
                urllib.request.urlretrieve('https://codeload.github.com/ebiggers/libdeflate/tar.gz/refs/tags/v1.22', archive)
            if hashlib.sha256(archive.read_bytes()).hexdigest() != '7f343c7bf2ba46e774d8a632bf073235e1fd27723ef0a12a90f8947b7fe851d6':
                raise ValueError('Unexpected libdeflate v1.22 archive')
            with tarfile.open(archive) as tar:
                tar.extractall(stage, filter='data')
            subprocess.run(['cmake', '-G', 'MinGW Makefiles', '-S', 'libdeflate-1.22', '-B', 'obj',
                            '-DCMAKE_BUILD_TYPE=Release', '-DLIBDEFLATE_BUILD_SHARED_LIB=OFF',
                            '-DLIBDEFLATE_BUILD_GZIP=OFF', '-DCMAKE_POLICY_VERSION_MINIMUM=3.5'], cwd=stage, check=True)
            subprocess.run(['cmake', '--build', 'obj', '--parallel', '4'], cwd=stage, check=True)
            libraries = ['-Ilibdeflate-1.22', 'obj/libdeflate.a', *libraries]
        shutil.copyfile(root/'native'/source, stage/source)
        subprocess.run([compiler, '-std=c++17', '-O3', '-shared', '-static', '-s',
                        source, *libraries, '-o', 'module.dll'], cwd=stage, check=True)
        shutil.copyfile(stage/'module.dll', output)

def build_png_addon(output):
    build_native(output, 'png-addon.cpp', ['-lbcrypt', '-lole32', '-lwindowscodecs', '-luuid'])


if opts.png_addon_only:
    build_png_addon(opts.png_addon_only)
    raise SystemExit(0)
library = Path(os.environ.get('DCTOOL_LIBDEFLATE',Path(sys.prefix)/'Library')).resolve()
runtime = library/'bin/deflate.dll'
flags = []
if runtime.is_file():
    flags = ['-DDCTOOL_DEFLATE', '-I'+str(library/'include'), str(library/'lib/deflate.lib')]
elif 'DCTOOL_LIBDEFLATE' in os.environ:
    raise FileNotFoundError(runtime)
else:
    print('libdeflate unavailable, building the XOR-only backend')
build_native(root/'app/rpg/diff-native.dll', 'diff.cpp', flags)
if flags:
    shutil.copyfile(runtime,root/'app/rpg/deflate.dll')
if opts.diff_only:
    raise SystemExit(0)
build_png_addon(root/'app/rpg/cgt-png/cgt-png-native.node')
os.chdir(root)
im = Image.new('RGBA', (256, 256))
d = ImageDraw.Draw(im)
d.rounded_rectangle((4, 4, 252, 252), 68, '#7956B7')
d.polygon([(40,128),(42,47),(94,80),(162,80),(214,47),(216,128)], '#FAF4FF')
d.rounded_rectangle((40,80,216,210), 66, '#FAF4FF')
for x in (83,173):
    d.rounded_rectangle((x-7,121,x+7,152),7,'#59406F')
d.polygon([(128,135),(134,152),(151,158),(134,165),(128,182),(122,165),(105,158),(122,152)], '#D69A49')
im.save('Game.ico', sizes=[(i,i) for i in (16,24,32,48,64,128,256)])
sources = ['Program.cs','StoragePaths.cs','UpdateCheck.cs','Patch.cs','GameArt.cs','CustomIcon.cs','GameNames.cs','Appearance.cs','LibraryView.cs','SettingsDialog.cs','Folders.cs','DirectoryLabels.cs','QueueWorker.cs','ExportGame.cs','QuickLaunch.cs','DeltaLoaderMaintenance.cs','CompressionRatio.cs']
subprocess.run(['C:/Windows/Microsoft.NET/Framework64/v4.0.30319/csc.exe','/nologo','/codepage:65001',
                '/target:winexe','/win32manifest:Launcher.manifest','/win32icon:Game.ico','/optimize+','/resource:Mascot.png,Mascot.png',
                '/r:System.Net.Http.dll','/r:System.Web.Extensions.dll',r'/out:app\Diffcut Tool.exe',*sources], check=True)
