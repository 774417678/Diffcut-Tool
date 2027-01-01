import os
import hashlib
import tarfile
import urllib.request
import argparse
import shutil
import tempfile
import subprocess
import sys
from pathlib import Path
from PIL import Image, ImageDraw

root = Path(__file__).resolve().parent
parser = argparse.ArgumentParser()
parser.add_argument('--diff-only', action='store_true')
parser.add_argument('--unity-only', action='store_true')
parser.add_argument('--png-addon-only', type=Path, metavar='OUTPUT', help='Build only the Windows x64 PNG addon')
parser.add_argument('--png-ia32-only', type=Path, metavar='OUTPUT')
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


def build_png_ia32(output):
    # Early (Node 9) NW.js uses legacy Node-API registration and host-owned buffers.
    zig = shutil.which(os.environ.get('DCTOOL_ZIG', 'zig'))
    if not zig:
        raise SystemExit('Set DCTOOL_ZIG to Zig 0.13.0 for the Windows ia32 addon')
    output = output.resolve()
    output.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix='dct-ia32-') as tmp:
        for name in ('codec32.cpp', 'png-addon.cpp'):
            shutil.copyfile(root/'native'/'ia32'/name, Path(tmp)/name)
        subprocess.run([zig, 'c++', '-target', 'x86-windows-gnu', '-U_WIN32_WINNT', '-D_WIN32_WINNT=0x0A00',
                        '-std=c++17', '-O3', '-shared', '-s', 'codec32.cpp', '-lole32', '-lwindowscodecs',
                        '-luuid', '-lbcrypt', '-o', 'codec.dll'], cwd=tmp, check=True)
        shutil.copyfile(Path(tmp)/'codec.dll', output)


def build_unity():
    engine = root/'app/engine/unityfs-container-portable'
    library = Path(os.environ.get('DCTOOL_UNITY_LIB', Path(sys.prefix)/'Library')).resolve()
    fsp = Path(os.environ['ProgramFiles(x86)'])/'WinFsp/bin/winfsp-msil.dll'
    names = ('liblz4.dll', 'liblzma.dll')
    if not fsp.is_file() or not all((library/'bin'/name).is_file() for name in names):
        if opts.unity_only:
            raise SystemExit('Unity native build requires WinFsp and DCTOOL_UNITY_LIB with liblz4 and liblzma')
        print('Skipping optional Unity native build')
        return
    with tempfile.TemporaryDirectory(prefix='dct-unity-build-') as tmp:
        stage = Path(tmp)
        build_native(stage/'unity-reader.dll', 'unity-reader.cpp', ['-I'+str(library/'include'),
                     str(library/'lib/liblz4.lib'), str(library/'lib/lzma.lib')])
        shutil.copyfile(engine/'UnityMount.cs', stage/'UnityMount.cs')
        subprocess.run(['C:/Windows/Microsoft.NET/Framework64/v4.0.30319/csc.exe', '/nologo',
                        '/platform:x64', '/optimize+', '/reference:'+str(fsp), 'UnityMount.cs'], cwd=stage, check=True)
        for name in names:
            shutil.copyfile(library/'bin'/name, stage/name)
        for name in (*names, 'unity-reader.dll', 'UnityMount.exe'):
            shutil.copyfile(stage/name, engine/name)


if opts.png_ia32_only:
    build_png_ia32(opts.png_ia32_only)
    raise SystemExit(0)
if opts.png_addon_only:
    build_png_addon(opts.png_addon_only)
    raise SystemExit(0)
if os.environ.get('DCTOOL_VERIFIED_NATIVE') == '1' and not opts.diff_only and not opts.unity_only:
    # Release staging may reuse a vetted Windows x64 runtime from an earlier build.
    required = ('app/rpg/diff-native.dll', 'app/rpg/deflate.dll',
                'app/rpg/cgt-png/cgt-png-native.node', 'app/rpg/cgt-png/cgt-png-ia32.node',
                'app/engine/unityfs-container-portable/UnityMount.exe')
    for name in required:
        if not (root / name).is_file():
            raise FileNotFoundError(root / name)
else:
    if not opts.diff_only:
        build_unity()
    if opts.unity_only:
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
    build_png_ia32(root/'app/rpg/cgt-png/cgt-png-ia32.node')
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
# Keep the optional DLL outside the portable archive. Publish it alongside the matching Windows release.
def build_agent():
    with Image.open(root / "AgentPortrait.png") as portrait:
        # Resize in premultiplied alpha, then suppress the faint Lanczos fringe.
        portrait = portrait.convert("RGBA").convert("RGBa")
        portrait.thumbnail((308, 168), Image.Resampling.LANCZOS)
        portrait = portrait.convert("RGBA")
        portrait.putalpha(portrait.getchannel("A").point(lambda a: max(0, round((a - 6) * 255 / 249))))
        portrait.save(root / "AgentIcon.png", optimize=True)
    output = root / "Diffcut.Agent.dll"
    subprocess.run(["C:/Windows/Microsoft.NET/Framework64/v4.0.30319/csc.exe",
                    "/nologo", "/codepage:65001", "/target:library", "/optimize+", "/nowarn:0649",
                    "/resource:AgentPrompt.txt,AgentPrompt.txt", "/r:System.Security.dll",
                    "/r:System.Net.Http.dll", "/r:System.Web.Extensions.dll",
                    r"/out:..\Diffcut.Agent.dll", r"..\Appearance.cs", "Agent.cs", "AgentTranscript.cs", "AgentService.cs"],
                   cwd=root / "agent", check=True)
    digest = hashlib.sha256(output.read_bytes()).hexdigest().upper()
    (root / "Agent.sha256").write_text(digest, encoding="ascii")

build_agent()
sources = ['Agent.cs', 'AgentCli.cs', 'Announcements.cs', 'Appearance.cs', 'BlueBox.cs', 'Bond.cs', 'CompressionProfiles.cs', 'CompressionRatio.cs', 'CustomIcon.cs', 'DeltaLoaderMaintenance.cs', 'DeviceTransfer.cs', 'DirectoryLabels.cs', 'DiskLayer.cs', 'DiskPanel.cs', 'DiskSwitch.cs', 'ExportGame.cs', 'Folders.cs', 'GameArt.cs', 'GameNames.cs', 'GodotSpace.cs', 'LanDesktop.cs', 'LanHost.cs', 'LanProgress.cs', 'LanReceiver.cs', 'LanStages.cs', 'LibraryActions.cs', 'LibraryView.cs', 'NtfsCompression.cs', 'Patch.cs', 'PresetBar.cs', 'ProfileView.cs', 'Program.cs', 'QueueWorker.cs', 'QuickLaunch.cs', 'ReliableBond.cs', 'RpgSettings.cs', 'SettingsDialog.cs', 'SizeCache.cs', 'StoragePaths.cs', 'UpdateCheck.cs', 'Usb.cs']
subprocess.run(['C:/Windows/Microsoft.NET/Framework64/v4.0.30319/csc.exe','/nologo','/codepage:65001',
                '/target:winexe','/platform:x64','/main:Library','/r:System.Security.dll','/win32manifest:Launcher.manifest','/win32icon:Game.ico','/optimize+','/resource:Mascot.png,Mascot.png',
                '/resource:Agent.sha256,Agent.sha256','/resource:AgentIcon.png,AgentPortrait.png','/resource:app/update.py,UpdateBootstrap.py','/r:System.Net.Http.dll','/r:System.Web.Extensions.dll',r'/out:app\Diffcut Tool.exe',*sources], check=True)
