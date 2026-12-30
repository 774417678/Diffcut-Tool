from pathlib import Path
import hashlib
import re
import subprocess
import sys
import zipfile
from app.update import ALLOWED, PORTABLE, full_inventory

project = Path(__file__).resolve().parent
app = project / 'app'
engine = app / 'engine' / 'unityfs-container-portable'
for required in ('python/python.exe', 'crunch/crunch_x64.exe', 'pack.py'):
    if not (engine / required).is_file():
        raise FileNotFoundError(engine / required)
# The extension's exact file bytes are also checked by the media worker.
import ast
worker = ast.parse((app / "rpg/godot_av1.py").read_text("utf-8"))
expected = next(ast.literal_eval(n.value) for n in worker.body if isinstance(n, ast.Assign)
                and getattr(n.targets[0], "id", "") == "expected")
for leaf, digest in expected.items():
    file = app / "rpg/dct-godot" / leaf
    if hashlib.sha256(file.read_bytes()).hexdigest() != digest:
        raise ValueError("Godot runtime digest mismatch: " + leaf)
version = re.search(r'AssemblyVersion\("(\d+\.\d+\.\d+)\.\d+"\)', (project / 'Program.cs').read_text('utf8'))[1]
info = re.search(r'AssemblyInformationalVersion\("([0-9.]+(?:demo)?)"\)', (project / 'Program.cs').read_text('utf8'))
display = info[1] if info else version
if display not in (version, version+'demo'):
    raise ValueError("Windows version mismatch")
archive = project / f'Diffcut-Tool-v{version}-Windows-x64.zip'
subprocess.run([sys.executable, project / 'build.py'], check=True)
subprocess.run(['dotnet', 'publish', str(project/'native/BlueBox.Imaging'), '-c', 'Release',
                '-o', str(app/'bluebox')], check=True)
# Keep the Unity extension with the portable Python runtime. Older installers
# already support adding files to that runtime during a full update.
unity_extension = ('unity_diff.py', 'unity_mount.py', 'unity_stream.py', 'UnityMount.cs',
                   'UnityMount.exe', 'unity-reader.dll', 'liblz4.dll', 'liblzma.dll')
for name in unity_extension:
    if not (engine / name).is_file():
        raise FileNotFoundError(engine / name)
with zipfile.ZipFile(archive, 'x', zipfile.ZIP_DEFLATED, compresslevel=5) as bundle:
    prefix = 'Diffcut Tool/'
    bundle.mkdir(prefix + 'game')
    for rel in sorted(PORTABLE):
        file = app / rel
        if not file.is_file() or file.is_symlink():
            raise ValueError("Portable file missing: " + rel)
        if rel == "tools/theora/ffmpeg.exe" and hashlib.sha256(file.read_bytes()).hexdigest() != "3256173f3f8bffd7df12227c68adf68025edb1832273a9530688a7bb1ed8edec":
            raise ValueError("Unexpected Theora binary")
        bundle.write(file, prefix + rel)
    for notice in ('LICENSE', 'THIRD_PARTY_NOTICES.md'):
        bundle.write(project / notice, prefix + notice)
    for name in ('Diffcut Tool.exe', 'engine', 'rpg', 'unity.py', 'update.py', 'README.md'):
        item = app / name
        for file in (item.rglob('*') if item.is_dir() else [item]):
            if not file.is_file():
                continue
            relative = file.relative_to(app)
            if '__pycache__' in relative.parts:
                continue
            if name == 'rpg' and relative.as_posix() not in ALLOWED and relative.parts[1] != 'cgt-png':
                continue
            assert file.suffix.lower() not in {'.rvf', '.cgtd', '.rgssad', '.rgss3a', '.rmmzsave'}
            if file.parent == engine and file.name in unity_extension:
                relative = relative.parent / 'python' / 'diffcut_unity' / relative.name
            bundle.write(file, prefix + relative.as_posix())
with zipfile.ZipFile(archive) as bundle:
    full_inventory(bundle)
    if archive.stat().st_size > 256 * 1024 * 1024:
        raise ValueError("Legacy updater size limit exceeded")
    if any(prefix + member not in bundle.namelist() for member in ('rpg/cgt-png/cgt-png-native.node', 'rpg/libwebpdecoder.dll', 'rpg/dct-godot/dctgodot.dll', 'rpg/dct-godot/dav1d.dll', 'rpg/dct-godot/deflate.dll', 'rpg/dct-godot/dct.gdextension', 'rpg/dct-godot/THIRD-PARTY.txt')) or bundle.testzip() or any(Path(n).name.lower() in {'nw.exe', 'nw.dll', 'node.dll', '.diffcut-nw.json', 'diffcut-paths.json'} for n in bundle.namelist()):
        raise ValueError('Invalid or non-portable release archive')
    sha = hashlib.sha256(archive.read_bytes()).hexdigest()
    with archive.with_suffix('.zip.sha256').open('x', encoding='ascii', newline='\n') as checksum:
        checksum.write(f'{sha}  {archive.name}\n')
    print(len(bundle.infolist()), archive.stat().st_size, sha)
