from pathlib import Path
import hashlib
import zipfile

project = Path(__file__).resolve().parent
app = project / 'app'
archive = project / 'Diffcut-Tool-v2.0.1-Windows-x64.zip'
with zipfile.ZipFile(archive, 'x', zipfile.ZIP_DEFLATED, compresslevel=5) as bundle:
    prefix = 'Diffcut Tool/'
    bundle.mkdir(prefix + 'game')
    for notice in ('LICENSE', 'THIRD_PARTY_NOTICES.md'):
        bundle.write(project / notice, prefix + notice)
    for name in ('Diffcut Tool.exe', 'engine', 'rpg', 'unity.py', 'README.md'):
        item = app / name
        for file in (item.rglob('*') if item.is_dir() else [item]):
            if not file.is_file():
                continue
            relative = file.relative_to(app)
            if '__pycache__' in relative.parts:
                continue
            if name == 'rpg' and relative.parts[1] not in ('delta.py', 'codec.py', 'pixels.py', 'delta-bridge.js', 'cgt-png'):
                continue
            assert file.suffix.lower() not in {'.rvf', '.cgtd', '.rgssad', '.rgss3a', '.rmmzsave'}
            bundle.write(file, prefix + relative.as_posix())
with zipfile.ZipFile(archive) as bundle:
    assert bundle.testzip() is None
    print(len(bundle.infolist()), archive.stat().st_size, hashlib.sha256(archive.read_bytes()).hexdigest())
