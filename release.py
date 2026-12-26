from pathlib import Path
import hashlib
import re
import subprocess
import sys
import zipfile

project = Path(__file__).resolve().parent
app = project / 'app'
engine = app / 'engine' / 'unityfs-container-portable'
for required in ('python/python.exe', 'crunch/crunch_x64.exe', 'pack.py'):
    if not (engine / required).is_file():
        raise FileNotFoundError(engine / required)
version = re.search(r'AssemblyVersion\("(\d+\.\d+\.\d+)\.0"\)', (project / 'Program.cs').read_text('utf8'))[1]
archive = project / f'Diffcut-Tool-v{version}-Windows-x64.zip'
subprocess.run([sys.executable, project / 'build.py'], check=True)
for required in ('UnityMount.exe', 'unity-reader.dll', 'liblz4.dll', 'liblzma.dll'):
    if not (engine / required).is_file():
        raise FileNotFoundError(engine / required)
with zipfile.ZipFile(archive, 'x', zipfile.ZIP_DEFLATED, compresslevel=5) as bundle:
    prefix = 'Diffcut Tool/'
    bundle.mkdir(prefix + 'game')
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
            if name == 'rpg' and relative.parts[1] not in ('delta.py', 'rgss.py', 'nw_runtime.py', 'nwjs.json', 'codec.py', 'pixels.py', 'image_pipeline.py', 'diff-native.dll', 'deflate.dll', 'libdeflate-LICENSE.txt', 'delta-bridge.js', 'translation-bridge.js', 'translation.py', 'cgt-png'):
                continue
            assert file.suffix.lower() not in {'.rvf', '.cgtd', '.rgssad', '.rgss3a', '.rmmzsave'}
            bundle.write(file, prefix + relative.as_posix())
with zipfile.ZipFile(archive) as bundle:
    if prefix + 'rpg/cgt-png/cgt-png-native.node' not in bundle.namelist() or bundle.testzip() or any(Path(n).name.lower() in {'nw.exe', 'nw.dll', 'node.dll', '.diffcut-nw.json', 'diffcut-paths.json'} for n in bundle.namelist()):
        raise ValueError('Invalid or non-portable release archive')
    sha = hashlib.sha256(archive.read_bytes()).hexdigest()
    with archive.with_suffix('.zip.sha256').open('x', encoding='ascii', newline='\n') as checksum:
        checksum.write(f'{sha}  {archive.name}\n')
    print(len(bundle.infolist()), archive.stat().st_size, sha)
